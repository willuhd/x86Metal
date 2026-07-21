# Do **NOT** access external folders like `/tmp` or `~/.nuget`.
- Instead of `/tmp` or `/dev`, use `./test/tmp`. 
- Instead of `~/.nuget`, use `./.nuget` which is symlinked.

# AGENTS.md
- This file is prepended at the beginning of all conversations.
## `.agents` folder
Designed for agents to read/write to.
- `previous-project`: Contains full user-agent sessions of a previous project that also tried to port Metal on x86 (but failed), with full tool calls (some sessions are millions of tokens large, only use subagents to read this). It was a Metal port attempt which partially worked well in the middle but ultimately broken again by agents (the source code for that was deliberately removed as a reference so you won't make the same final mistakes). The base branch this worked on was slightly different compared to current/Ryujinx ref, so it needed a CPU memory allocation patch to work properly (so you can ignore that as the fix has already streamed down).
- `changelogs`: Place for agent session changelogs and summaries. You can create a file or append/refine previous files there, but make sure real progress isn't erased. Be modest when writing logs based on ground-truth data - findings remain hypotheses until actually proven.
- `workflows`: User-agent workflows to streamline debugging and building process. Mainly for reference unless user wants to create a new workflow. 
## `refs` folder
A reference folder with source code that may be helpful as reference for the current project.
- `dolphin`: Source for Dolphin, a Wii/Gamecube emulator. Has a fully functioning Metal backend for ARM and x86 with perfect rendering (refer to this when unsure as the architectural/shader implementations don't cause issues).
- `metal-backend`: Source for a community attempt at bringing Metal to M1, progress/stability unsure. 
- `metal-isaac`: Snapshot of the Ryujinx master branch back when Metal was initially implemented (now gone due to heavy issues regarding incompatible shader cache and glitches), high chance of breaking.
- `Ryubing`: Source of current Ryujinx emulator. Contains all git history of that project.
## `test` folder
- ALL tests and builds go here. 
- Build the `.app` bundle to `./test/build`, where there is also a `portable` folder specifically to run the app in portable mode.
