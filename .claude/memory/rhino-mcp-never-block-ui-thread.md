---
name: rhino-mcp-never-block-ui-thread
description: "Never sync-wait (GetResult/.Result) on async Physalia provider calls inside a Rhino MCP run_csharp/run_python script — it deadlocked and crashed the user's Rhino"
metadata:
  node_type: memory
  type: feedback
  originSessionId: 45f86735-cabe-4414-b1e1-bf3f70767ecd
  modified: 2026-12-31T06:57:52.147Z
---

2026-12-30: a `run_csharp` script in the USER'S Rhino drove Physalia providers via
`Task.Run(...).GetAwaiter().GetResult()`. The script runs on Rhino's UI thread; the call
deadlocked before any CLI child process started (0 CPU, Not Responding), hit the MCP's 600s
timeout, and Rhino died — the user lost that session.

**Why:** a blocking wait on the UI thread for work that needs the UI thread back can never
finish, and the only exit is killing Rhino.
**How to apply:**
- Provider/network/LLM calls belong in the console harness ([[core-console-harness]]), not
  in a Rhino script. Use Rhino scripts only for quick, synchronous, in-process checks
  (assembly loaded, a type present).
- If something truly must run inside Rhino, use a `spawn_slot` Rhino, never the user's
  adopted one, and fire-and-forget to a file instead of blocking the script.
- Related: [[driving-rhino-from-wsl]], [[run-rhino-script-tool]].
