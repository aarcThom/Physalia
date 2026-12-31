---
name: model-generation-update-2026-12
description: "2026-12-30 update of the model-defaults tables for Claude 5.5/5.6/Haiku 5.5 and GPT-6/5.6; GPT-6 Astra cannot call tools on Chat Completions (Responses API needed, not built)"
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

**Why:** OPEN — the flagship GPT-6 models still cannot drive a Router over the HTTP path
until a Responses API provider exists. Asked the user whether to build it.
**How to apply:** before claiming "GPT-6 works", check that this is resolved.
