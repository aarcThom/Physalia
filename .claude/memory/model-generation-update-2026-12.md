---
name: model-generation-update-2026-12
description: "2026-12-30/31 model-defaults rows for Claude 5.5/5.6/Haiku 5.5 and GPT-6/5.6, plus the OpenAI Responses API provider for the GPT-6 Astra line; HTTP paths unit-tested only (user has no API keys)"
metadata:
  node_type: memory
  type: project
  originSessionId: 45f86735-cabe-4414-b1e1-bf3f70767ecd
  modified: 2026-12-31T06:08:20.208Z
---

2026-12-30: "Physalia no longer works with the new OpenAI and Anthropic models." Measured first:
**both CLI providers were fine** (Claude Code: opus/sonnet/haiku/fable + full 5.x ids; Codex
0.172: gpt-6.3-astra, 6.2-sol, 6.1-terra, 6-luna, all PONG via the console harness
[[core-console-harness]]). The breakage was the HTTP paths, which this machine has NO key for
(only deepseek + tavily stored), so those fixes are unit-tested, not run live.

Fixed in the tables ([[model-defaults]] rules):
- Claude Opus 5.5/5.6 + Sonnet 5.5/5.6: `thinking: disabled` is a 400 at every effort; the
  old "opus-5"/"sonnet-5" rows matched them and sent it. New rows precede them. Explicit
  "off" now = no thinking config + `effort: "low"` (also applies to Fable/Mythos).
- Haiku 5.5 fell to the Fallback (manual budget, sampling) — new "haiku-5" row.
- gpt-6.x fell to the plain-chat Fallback (max_tokens + temperature). Now reasoning rows,
  plus a `ChatTools` axis: GPT-6/5.6 tie function tools on Chat Completions to reasoning
  effort. sol/luna/6.1-terra → effort forced "none" when tools are sent; 5.6 → explicit
  effort dropped; **Astra line + 6.1-sol/6.2-sol accept tools ONLY on /v1/responses**.
- `StopReasons.IsRefusal` + LLM Call fails a refusal round instead of passing empty text.

**Responses API provider BUILT 2026-12-30 (unit-tested only, never run against OpenAI):**
`Providers/OpenAiResponses/OpenAIResponsesProtocolProvider.cs` + `Named/OpenAIResponsesProvider`.
`LlmProviderFactory` routes an `OpenAICompatibleConfig` there only when
`OpenAIModelDefaults.RequiresResponsesApi` (ResponsesOnly model AND host api.openai.com).
Stateless (`store:false`), so reasoning items are NOT replayed after a tool round — OpenAI
docs say they "must" be; whether omitting them 400s or just re-reasons was NOT confirmed.
Stream event field names partly from memory (subagent could not reach the event reference).

**Why:** no OpenAI key on this machine; Rhino held the .gha so GH was compiled, not deployed.
**How to apply:** first live run — check a two-round tool exchange on gpt-6.3-astra; if it
400s on missing reasoning items, carry `encrypted_content` reasoning items (needs a carrier
decision — see [[signal-carrier-discipline]]).

**2026-12-31: the user has NO Anthropic/OpenAI API keys — they use the Claude Code and Codex
SUBSCRIPTIONS only.** So the HTTP-path changes (and the Responses provider) cannot be run live on
this machine; they ship unit-tested only. Don't ask for keys again; if a live run is ever needed it
takes someone else's keys. "Both providers configured" from this user = the two CLIs.

**Commit status (2026-12-31):** round 1 (tables, refusal stop reason, LLM Call refusal branch)
is committed as `51f0a68` by the user. UNCOMMITTED: the Responses provider + routing, and the
Claude Code refusal/seed/`--tools ""` fixes ([[claude-code-reasoning-extraction-refusal]]).
Suggested commit messages were printed in chat. Rhino held the .gha at the end of the session,
so the last GH build compiled but was NOT copied to bin — rebuild after closing Rhino.
