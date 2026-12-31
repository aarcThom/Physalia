# Changelog

What changed in each release of Physalia.

The chat window reads this file. When Rhino's Package Manager updates the plug-in — which it
does silently, at startup, with no prompt — the window shows the section matching the new
version, so the update is not the first thing you learn about from your pipeline behaving
differently. So the format is load-bearing: **one `## <version>` heading per release**, newest
first, and nothing but the release's own notes underneath it. A date or a name after the number
is fine (`## 1.1.0 — 2026-10-01`); a missing section costs the notice its detail and nothing
else.

## 1.1.0

- Support for the newest Anthropic and OpenAI models. Claude Opus, Sonnet 5.5 and 5.6 and Haiku 5.5,
  and the GPT-6 family, now get the thinking, effort and sampling settings each one accepts, instead of
  falling back to defaults they reject. The GPT-6 Astra and Sol models that only accept tools on
  OpenAI's newer Responses API are now sent there automatically.
- When a model refuses a request, LLM Call now reports it as a failure instead of passing on an empty
  answer.
- Claude Code: earlier reasoning is no longer pasted back into the conversation when the session
  restarts, which newer Claude models flagged and refused. A refusal from the Claude Code CLI is now
  treated as a refusal, not shown as the reply, and the session starts fresh afterwards. Claude Code's
  own tools are switched off more reliably on recent CLI versions.
- Security: updated System.Text.Json in the MCP bridge (CVE-2026-128145, CVE-2026-136570) and in the
  plug-in's shipped libraries (CVE-2024-30105, CVE-2024-43485).

## 1.0.2

- Preset fixes across five of the shipped harnesses. The wireless Feedback → Collector return paths
  — the ones that carry a failure back into the conversation instead of leaving the pipeline stalled
  — were incomplete in **Claude Code - Node Based**, **Codex - C# Script**, **Codex - Drive Rhino**,
  **Codex - Node Based** and **Local LLM - Python Script**. The two Node Based presets also gained a
  Merge Signal join.
- Those same presets were carrying a leftover transcript and run log from the machine that built
  them, which would have been restored into your own project folder on first load. They are stripped,
  including the one that had been travelling in **Codex - Drive Rhino** since 1.0.0.

## 1.0.1

- The **Claude Code - Node Based** preset shipped with a Codex model node wired in, pinned to a
  model id that no longer exists. It now carries a Claude Code model, as its name always promised,
  and says on the canvas that Claude Code cannot make tool calls inside Physalia.

## 1.0.0

- Your own work — project folders and their downloads, autosaved transcripts, run logs, the model's
  memories, and any harness you saved as a preset — now lives in `%LOCALAPPDATA%\Physalia`, where a
  plug-in update cannot reach it. Anything an older build left behind is moved across on first run.
- System prompts, clusters and the shipped presets still come from the plug-in, so they keep
  arriving with updates. A file of your own with the same name wins.
- The entry screen shows which build you are running, and says so when an update changes it.
