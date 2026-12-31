---
name: claude-code-reasoning-extraction-refusal
description: 2026-12-31 — Opus 5.6 refused Claude Code seeds as "reasoning_extraction" because ToSeedContent kept <think> blocks; the CLI reports a refusal as subtype success + is_error, which Physalia showed as the answer
metadata:
  type: project
---

User saw "API Error: Opus 5.6's safeguards flagged this message … looked like a request for
Claude's internal reasoning" in the chat window. Measured with the subscription (console harness):

- **Cause:** `ConversationHelpers.ToSeedContent` (the one-user-message transcript a fresh CLI
  process is seeded with, on every reseed) did NOT strip `<think>` from assistant turns. Opus 5.6
  then saw its own reasoning summaries pasted into a USER message + "respond as the assistant".
  Refused 2/12 with Physalia's exact CLI args; **0/12 after stripping**. Shared by Codex.
- **Shape of a refusal in stream-json:** result line `subtype:"success"`, `is_error:true`,
  `stop_reason:"refusal"`, `result:` = the CLI's "API Error: …" notice. message_delta carries
  `stop_details.category: "reasoning_extraction"`. The CLI also appends a synthetic user turn
  ("do not produce that content again"), so the warm process is POISONED afterwards.
- **Fixed:** session maps it to `LineKind.Refusal` → final chunk `StopReason "refusal"`, no text;
  provider drops the session (`keepWarm=false`); LLM Call's IsRefusal branch fails the round.
  Any other `is_error` result → an error, not an answer. stop_reason now passes through.
- **Deny list is a losing game:** 2.1.358 exposed ListAgents, RemoteTrigger, then McpTaskCheck,
  PublishPlugin, SavePlugin, ShareOnboardingGuide. **`--tools ""` exposes none** — now sent on
  ≥ 2.1.358 (`MinNoToolsFlagVersion`), deny list kept for older CLIs.

**How to apply:** any new path that resends history to a model must strip thinking; never treat
a CLI `subtype:"success"` as success without checking `is_error` / `stop_reason`.
Related: [[claudecode-warm-process]], [[model-generation-update-2026-12]].
