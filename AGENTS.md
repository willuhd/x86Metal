# Do **NOT** access external folders like `/tmp` or `~/.nuget`.
- Instead of `/tmp` or `/dev`, use `./test/tmp`. 
- This project uses a custom portable dotnet installation in the `dotnet` folder. When unsure, look inside and reference `.agents/workflows/dotnet-env.sh`. Don't run commands that create files outside of this folder.

# AGENTS.md
- This file is prepended at the beginning of all conversations.

## `.agents` folder
Designed for agents to read/write to.
- `changelogs`: Place for agent session changelogs and summaries.
- `workflows`: For building and debugging.
  - Build the .app bundle: `.agents/workflows/build.sh` (run from project root). Note: `libspirv-cross.dylib` from Silk.NET.SPIRV.Cross.Native lacks headerpad for `install_name_tool` — the script handles this by moving it out pre-bundle and copying it back post-bundle (the rpath `@executable_path/../Frameworks/` resolves it at runtime).
  - Run the app with Metal validation: `.agents/workflows/run.sh` (usage: `--game acnh.nsp` to load a game, `--flags MTL_SHADER_VALIDATION ...` to disable flags; all flags are on by default) — afterwards, diagnose the crash, ground with web search, fix, rebuild, and verify.

## `refs` folder
**Read-only reference source code. Do NOT modify anything in `refs/`.** May be helpful as reference for the current project.
- `dolphin`: Source for Dolphin, a fully working Wii/Gamecube emulator — golden reference for Metal backend on ARM and x86. Its rendering architecture and shader implementation are known-correct.
- `metal-backend`: Source for a community Metal backend for M1 Macs.
- `metal-isaac`: Snapshot of the Ryujinx master branch when Metal was initially implemented.
- `Ryubing`: Source of current Ryujinx emulator with full git history.

## `test` folder
- ALL tests and builds go here.
- Build the `.app` bundle to `./test/build`, where there is also a `portable` folder specifically to run the app in portable mode.
- Place `.nsp` game files in `test/games/`, not in `test/build/portable/games/` (portable/games is for save data, not game installs).
- When running/debugging, do NOT use the `Debug` binaries themselves. Always use the compiled `Ryujinx` binary in the .app bundle, including for headless.

## Code comments
Use these prefix markers in source comments so other agents can quickly understand intent:
- `// FIX:` — A fix for a bug or crash. Always include the **crash cause / error message** and the **reasoning** for the approach taken, so future agents can understand why the fix exists and what it addresses.
- `// DIAG:` — Temporary diagnostic logging added to investigate a bug. Should be removed once root cause is found.
- `// TODO:` — Known incomplete work, optimization opportunity, or future improvement. Include what remains to be done.
- `// TEMP:` — Temporary/workaround code that should be replaced with a proper solution later. Include what the proper solution should be.
- `// HACK:` — An ugly but necessary workaround for an external limitation (driver bug, API quirk, etc.). Explain the external limitation. 
- `// ALT:` — An alternative approach that was considered but **not** taken. Always explain what the alternative was, why it was rejected, and what would need to change to adopt it later.
- `// OPT:` — Performance optimization with reasoning about why it's faster.

When implementing fixes, always explain **what caused the crash/error** and **why this approach works** in the `// FIX` comment. This helps future agents understand the context without re-debugging from scratch.
