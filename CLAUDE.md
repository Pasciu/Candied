# Claude Code Instructions for Candied

Determine the user's intent first and follow the corresponding repository guide:

- **Modifying Candied itself (C# / Win32 / architecture / tests / docs):** Follow [`AGENTS.md`](./AGENTS.md) and run `./check.ps1` (or `./check.sh` on Linux/macOS) before declaring work complete.
- **Inspecting or modding a game / ROM with Candied:** Do NOT edit Candied source files; follow [`MODDING.md`](./MODDING.md) and use the Candied MCP tools (`inspect`, `extract-code`, `query`, `search-code`, `type`, `scaffold`, `build`, `game-launch`, `screenshot`, `send-input`, `request-human-action`, `logs`, `game-close`).

## Critical Rules
- **NEVER launch `Candied.Studio.exe`, `Candied.Agent.exe game-launch`, or target games via a shell/terminal command.** Sandboxed AI shells run on hidden Windows desktops (`exebox-*`) invisible to the user, and `InteractiveDesktopGuard` blocks Studio outside `WinSta0\Default`.
- **If the Candied MCP server is disconnected** (for example right after running `setup.ps1`), STOP and ask the user to reload/reconnect it instead of falling back to CLI.
- **Always call `game-close` before `build`**, and confirm with the user before modifying multiplayer or anti-cheat-protected games.
