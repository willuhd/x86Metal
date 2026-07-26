# Do **NOT** access external folders like `/tmp` or `~/.nuget`.
- Instead of `/tmp` or `/dev`, use `./test/tmp`. 
- Instead of `~/.nuget`, use `./.nuget` which is symlinked.

# AGENTS.md
- This file is prepended at the beginning of all conversations.

## `.agents` folder
Designed for agents to read/write to.
- `changelogs`: Place for agent session changelogs and summaries.
- `workflows`: Build and debug scripts.
  - **Build the .app**: Run `.agents/workflows/build.sh` from project root. Note: `libspirv-cross.dylib` from Silk.NET.SPIRV.Cross.Native lacks headerpad for `install_name_tool` — the script handles this by moving it out pre-bundle and copying it back post-bundle (the rpath `@executable_path/../Frameworks/` resolves it at runtime).
- `previous-project`: Full agent session logs of a prior Metal port attempt (source archived in `refs/previous-project/`). Only use subagents to read — sessions can be millions of tokens.

## `refs` folder
**Read-only reference source code. Do NOT modify anything in `refs/`.** May be helpful as reference for the current project.
- `previous-project`: Full source tree of the prior Metal port attempt (same codebase, partially integrated Metal backend that builds).
- `dolphin`: Source for Dolphin, a fully working Wii/Gamecube emulator — golden reference for Metal backend on ARM and x86. Its rendering architecture and shader implementation are known-correct.
- `metal-backend`: Source for a community Metal backend for M1 Macs.
- `metal-isaac`: Snapshot of the Ryujinx master branch when Metal was initially implemented.
- `Ryubing`: Source of current Ryujinx emulator with full git history.

## `test` folder
- ALL tests and builds go here.
- Build the `.app` bundle to `./test/build`, where there is also a `portable` folder specifically to run the app in portable mode.
- Place `.nsp` game files in `test/games/`, not in `test/build/portable/games/` (portable/games is for save data, not game installs).
- When running/debugging, do NOT use the `Debug` binaries themselves. Always use the compiled `Ryujinx` binary in the .app bundle, including for headless.
