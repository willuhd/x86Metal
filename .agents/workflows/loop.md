# Smoke Test Cycle

A structured loop for diagnosing and fixing game-crashing bugs in the Metal backend.

## Phases

### Phase 1 — Smoke Test (Plan Mode)

Run the game binary with a 90s timeout, piping stderr/stdout:

```
timeout 90 ./test/build/Ryujinx.app/Contents/MacOS/Ryujinx "./test/games/<game>.nsp" 2>&1
```

- **Crash (managed exception)**: The `.NET` stack trace appears in stdout. Capture it.
- **Crash (native/Swift backtrace)**: The `💣 Program crashed: Aborted at …` output appears. Capture it.
- **No crash within 90s**: Game may be playable or hung. Proceed to Phase 5.

### Phase 2 — Diagnose the Issue (Plan Mode)

Read the crash output and trace the root cause:

1. **If managed exception**: follow the stack trace to the exact file+line. Read the surrounding code.
2. **If native crash**: look for Metal validation errors (`MTLReportFailure`, `MTLDebug*`) in the backtrace. Identify whether it's a render or compute pipeline issue.
3. Trace the data flow: how does the offending value get from GPU state / shader translation to the Metal backend?

### Phase 3 — Ground with Web Search (Plan Mode)

Launch a subagent task with `"use websearch to ground"` to:

- Verify API usage (e.g., "does SPIRV-Cross expose `CompilerGetExecutionModeArgumentByIndex`")
- Check Apple docs for expected Metal behavior (e.g., "is `maxTotalThreadsPerThreadgroup = 0` valid")
- Find reference implementations or known issues (Dolphin, wgpu, etc.)

Return all findings with source URLs so the user can read them.

### Phase 4 — Build Implementation (Build Mode)

1. Apply the fix to the source files (3 files or fewer if possible; prefer changes confined to the Metal backend).
2. Run `.agents/workflows/build.sh` to compile and bundle the `.app`.
3. Run Phase 1 again to smoke test.

### Phase 5 — Report & Verify (Build Mode)

**If the game still crashes**: loop back to Phase 2.

**If the game does not crash within 90s**: run without timeout, piping output to a log file:

```
./test/build/Ryujinx.app/Contents/MacOS/Ryujinx "./test/games/<game>.nsp" > test/tmp/smoke-test.log 2>&1
```

Then use the `question` tool to ask:

```
"Crash fixed, render issues, or black frame?"
```

This blocks the conversation. The user runs the game in the GUI and reports back. If they report a new issue, start the cycle again at Phase 2.
