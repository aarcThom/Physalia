---
name: claudecode-warm-process
description: Claude Code provider reworked from per-call cold-start CLI to a warm persistent process pool
metadata: 
  node_type: memory
  type: project
  originSessionId: d9c06c92-5565-4ad3-8f01-c7266304ffa8
  modified: 2026-08-17T06:23:49.354Z
---

ClaudeCodeProvider was VERY SLOW because every inference cold-started a fresh `claude -p` subprocess (Node harness + settings + CLAUDE.md + hooks + every global MCP server). Reworked 2026-06-18 to a **warm persistent process** pool. **Why:** the "SDK" is a dead end — no .NET Agent SDK; the Python/TS SDKs just spawn the same `claude` binary and require ANTHROPIC_API_KEY (forbid subscription/OAuth auth), so they can't replace this provider's `claude auth login` value. Old 0.1.0-alpha code wasn't faster — same cold `claude -p` per call; the CLI itself got heavier.

**How it works now:**
- `ClaudeCodeSession` (Core, `Providers/ClaudeCode/`) holds ONE long-lived `claude` process in streaming-input mode: `--input-format stream-json --output-format stream-json --include-partial-messages --verbose --system-prompt-file <tmp> --model <id> --strict-mcp-config --disallowed-tools "..." -p`. `--strict-mcp-config` zeroes MCP servers (biggest startup win); tools denied so it never goes agentic.
- Per turn: write one NDJSON `{"type":"user","message":{"role":"user","content":...}}` line to stdin; read stdout until `{"type":"result",...}`. Text deltas = `stream_event` → `event.type==content_block_delta` → `delta.type==text_delta` (skip thinking/signature). The per-turn `system/init` line is NOT a process-start marker (it appears every turn) — the turn delimiter is the `result` line. Context is retained across turns IN the process (verified: turn 2 recalled turn 1's value; cache_read reused turn 1's cached system prompt).
- `ClaudeCodeProvider` = static `ConcurrentDictionary<Guid, ClaudeCodeSession>` pool keyed on `ModelConfig.SessionKey` (new optional base prop; LLM Call stamps `config with { SessionKey = InstanceGuid }` in PushSolve). First call SEEDS full history as one user message; later calls send only the new user turn (DELTA). **Counting gotcha:** the CLI generates the assistant turn internally, so after a turn the session accounts for `conversation.Count + 1` messages (the +1 = the assistant turn Conversation Log appends after the call). Delta condition: `conversation.Count == ConsumedMessageCount + 1 && last.Role==User`; else reseed (kill+restart, since a running process can't be rewound). Model/system-prompt change or shrink ⇒ reseed.
- Teardown: `LLM Call.RemovedFromDocument` → `ClaudeCodeProvider.EndSession(InstanceGuid)`; idle reaper (15 min) + `ProcessExit` kill-all so no `node`/`claude` leaks. Cancel mid-turn ⇒ session killed + dropped (desynced), next call cold-reseeds.
- Null SessionKey ⇒ ephemeral one-shot session (old cold behaviour). Tools param still ignored (CLI can't surface Physalia tool calls back).

**CORRECTION (2026-08-16):** the reason recorded above for ignoring the tools param — "the CLI can't surface Physalia tool calls back" — is FALSE as a general claim. The Codex CLI does exactly that through client-declared `dynamicTools`, with no change to how a canvas is wired ([[codex-dynamic-tools]]). Claude Code still ignores it because nobody has built the equivalent, not because it is impossible; the likely route is exposing Physalia's tools as an MCP server, which is untested and would need `--strict-mcp-config`/`--safe-mode` to make an exception. Consequence today: `ToolsGrounding` writes "the only tools available to you are…" into the system prompt even here, where no definitions are sent — a warning on LLM Call when `Instructions.Tools` is non-empty and the provider cannot carry them is the open follow-up.

**A SEED MUST CARRY ITS IMAGES (2026-08-22, found in Rhino: "the LLM does not see the annotations").**
Both CLI providers built their multi-turn seed with `ConversationHelpers.ToDisplayString`, so every
picture in the history became `[Image: image/png, N bytes]` — the model was told an image existed and
shown nothing. **The delta path was always fine** (it sends the newest turn's real blocks), which is
what made this so quiet: it only bit on turns that RESEED, and a reseed is the common case, not the
rare one — a tool round, a feedback turn, a compaction and a cold process all grow the conversation by
more than one user message. So a marked-up snapshot arrived as pixels sometimes and as a byte count
the rest of the time. New shared `ConversationHelpers.ToSeedContent(conversation, instruction)`
returns interleaved blocks: the transcript text is flushed and split around each image so the picture
stays in the turn that carried it, inline/URL images pass through as real blocks, a `ManagedImage`
keeps its text label (a CLI cannot resolve another provider's file handle), and a history with no
images still produces exactly one text block. `ClaudeCodeSession.BuildUserLine` already handled a
multi-block array (nulls filtered, empty guarded), so nothing downstream needed touching.

**Lesson for diagnosing this class of bug:** the chat window renders a sent turn from the SAME
`ConversationMessage` the provider serialises, so "the marks show in the sent bubble" proves the UI,
the host and the conversation are all correct and puts the fault downstream of them. Asking which
provider answered was what narrowed it in one step — an HTTP provider would have shown the image fine.
Confirmed against the live CLI with a console harness ([[core-console-harness]]): a three-message
conversation on a fresh session, one image with red mark-up, and the model quoted the red text back.

Files: `Providers/ClaudeCode/ClaudeCodeSession.cs` (new), `Providers/ClaudeCode/ClaudeCodeProvider.cs` (rewritten), `Models/ModelConfig.cs` (+SessionKey), `Components/Core/LlmCall.cs`. Note: net7.0 — `StreamWriter.FlushAsync(ct)` is .NET 8+, use `FlushAsync()`. Builds clean. Still UNVERIFIED in live Rhino (warm-vs-cold timing, teardown leak check) — see plan `radiant-dreaming-micali.md`. Relates to [[v2-core-architecture]] and the signal lifecycle [[signal-lifecycle-summary]].

**UPDATE (2026-12-31):** three changes to this design — see [[claude-code-reasoning-extraction-refusal]].
(1) The seed (`ConversationHelpers.ToSeedContent`) now STRIPS `<think>` from assistant turns; leaving
it in made Opus 5.6 refuse seeds as reasoning extraction. (2) The `result` line's `subtype:"success"`
is not success: check `is_error` and `stop_reason` (`"refusal"` → refusal chunk + session dropped).
(3) On CLI ≥ 2.1.358 the process gets `--tools ""` (zero built-in tools); the deny list is now only
the fallback for older CLIs.
