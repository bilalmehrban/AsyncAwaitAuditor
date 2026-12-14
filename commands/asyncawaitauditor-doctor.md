---
description: Check the AsyncAwaitAuditor engine setup and say which tier an audit will use
allowed-tools: Bash(dotnet --list-sdks), Bash(dotnet --list-runtimes), Bash(dotnet tool list:*), Bash(python --version), Bash(python3 --version), Bash(where asyncawaitauditor-mcp), Bash(command -v asyncawaitauditor-mcp), Read
---

Diagnose the environment for the async/await auditor. Read-only: install nothing, change no settings, and never start `asyncawaitauditor-mcp` yourself (it is a stdio server and has no version flag).

Check and report each line as OK, MISSING or WARN:

1. `asyncawaitauditor-mcp` on PATH (`where asyncawaitauditor-mcp` on Windows, `command -v asyncawaitauditor-mcp` elsewhere).
2. Installed version: `dotnet tool list --global`, row `asyncawaitauditor.mcp`. Compare with `version` in `${CLAUDE_PLUGIN_ROOT}/.claude-plugin/plugin.json`; WARN on mismatch.
3. .NET: `dotnet --list-sdks` and `dotnet --list-runtimes`. The engine needs a .NET 10 runtime; loading a solution also needs an SDK that can build it.
4. Python: `python --version`, else `python3 --version` (needed by the scanner tier).
5. Engine reachable in this session: is an AsyncAwaitAuditor MCP tool such as `get_engine_diagnostics` or `load_solution` available? If yes, call `get_engine_diagnostics` and report its server version and runtime.

Then state the tier an audit would use, in this order: (1) AsyncAwaitAuditor MCP engine, (2) another Roslyn MCP server such as cwm-roslyn-navigator, (3) the Python scanner in `${CLAUDE_PLUGIN_ROOT}/.claude/skills/aspnetcore-async-auditor/scripts`, (4) Grep fallback. Findings from tiers 3 and 4 are unverified candidates.

For anything MISSING, print the fix as a command for the user to run, for example `dotnet tool install --global AsyncAwaitAuditor.Mcp`. Do not run it.
