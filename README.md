# AsyncAwaitAuditor

<!-- mcp-name: io.github.bilalmehrban/AsyncAwaitAuditor -->

Evidence-based async/await auditing for .NET and ASP.NET Core. Read-only: it never edits the analyzed repository.

| Part | What it is | Status |
|---|---|---|
| **Roslyn MCP server** (`AsyncAwaitAuditor.Mcp`, the main engine) | STDIO MCP server; semantic analysis through Roslyn | 17 tools, 26 rules (blocking, task consumption, cancellation, lifetime, I/O, concurrency) |
| **Claude Code skill** (`aspnetcore-async-auditor`) | Audit workflow, rubric and references; drives the engine | Complete; see [its README](.claude/skills/aspnetcore-async-auditor/README.md) |
| **Claude Code plugin** (`asyncawaitauditor`) | Bundles the skill and registers the MCP server | Installable from this repo |

The skill uses the best engine available and degrades without stopping: **1.** the AsyncAwaitAuditor MCP server (semantic), **2.** a Roslyn navigator MCP / C# language server, **3.** the bundled Python scanner (needs Python 3.9+), **4.** Grep patterns (nothing to install). Lower tiers only produce unverified candidates, and the report names the engine that was used.

## Tools

> **Security:** `load_solution` evaluates the solution with MSBuild and loads its analyzers, which can execute code from the project files. Only load solutions you trust. Analysis never edits them.

| Tool | Purpose |
|---|---|
| `load_solution` | Load a `.sln`/`.slnx`; returns `sessionId`, project/TFM coverage, load diagnostics (not needed when the server was started with `--solution`) |
| `get_solution_status` | Coverage and diagnostics for a session |
| `find_blocking_calls` | Semantically confirmed `.Result`, `.Wait()`/`WaitAll`/`WaitAny`, `GetAwaiter().GetResult()` (ASYNC001-003) |
| `find_task_disposition_issues` | Async void, dropped tasks, fire-and-forget, async lambdas over void delegates, `TaskCompletionSource` without `RunContinuationsAsynchronously` (ASYNC004/005/016/020/021/025) |
| `trace_cancellation_flow` | Token not forwarded, request cancellation dropped (one finding per controller), `None`/`default` token, undisposed `CancellationTokenSource`, un-cancelled `WhenAny` delay timer (ASYNC006/007/015/026) |
| `run_async_audit` | Any mix of profiles (`Blocking`, `TaskConsumption`, `Cancellation`, `Lifetime`, `Io`, `Concurrency`); adds `HttpClient` per call, sync body/stream reads, detached `HttpContext`/`DbContext` capture, task outliving `using`, `SemaphoreSlim` without `finally`, undisposed disposables, `Task.Run` misuse, `ContinueWith`, lock across `await` (ASYNC008/009/022/023/024/032/034/036/037/038/041/043/045) |
| `get_solution_overview` | Per-project frameworks and async inventory (async methods, async void, awaits, controllers) |
| `find_async_methods` | Async or Task-returning methods, filtered by name, kind, token parameter, path |
| `trace_async_call_chain` | Callers/callees of a method with call style (awaited, returned, blocking, discarded) and token flow per edge |
| `analyze_method_async_flow` | Ordered async steps of one method plus the findings inside it |
| `analyze_async_disposal` | Task outliving `using`, undisposed disposables, `CancellationTokenSource`/timer leaks, `SemaphoreSlim` without `finally` (ASYNC009/026/037/041) |
| `analyze_task_concurrency` | `Task.Run` misuse, `ContinueWith`, lock across `await`, unobserved aggregates, inline `TaskCompletionSource` continuations (ASYNC020/022/023/024/025/038/045) |
| `get_findings` | Filter and page findings by rule, severity or path |
| `get_finding_details` | One finding with surrounding source lines; ids come from `run_async_audit`/`get_findings` and are stable within a session |
| `refresh_solution` | Reload after source changes, keeping the `sessionId`; drops cached findings |
| `get_engine_diagnostics` | Server version, runtime, per-session load and analysis diagnostics |
| `generate_audit_report` | Write a new Markdown or JSON report. The only tool that writes, and only inside the directory approved with `--report-dir` (disabled without it); never overwrites, never follows symlinks or junctions |

Start the server with `--report-dir <dir>` to enable report writing there (`outputPath` resolves against it and must stay inside).

## Install

### Option 1: Claude Code plugin (skill + MCP server)

Install the engine first:

```powershell
dotnet tool install --global AsyncAwaitAuditor.Mcp
```

Then, inside Claude Code:

```
/plugin marketplace add bilalmehrban/AsyncAwaitAuditor
/plugin install asyncawaitauditor@asyncawaitauditor
```

The plugin starts `asyncawaitauditor-mcp` from `PATH`. Without the tool installed the skill still works, on the scanner or Grep tier.

From a local checkout: `/plugin marketplace add <path to this repo>`, or `claude --plugin-dir <path to this repo>` for one session.

### Option 2: MCP server only

Requires the .NET 10 SDK or runtime (`RollForward=Major`, so newer runtimes work). Analyzed solutions are loaded through an out-of-process
MSBuild host that uses the SDK found for the solution, so the solution's own SDK must be installed.

Install, update or remove the global tool:

```powershell
dotnet tool install --global AsyncAwaitAuditor.Mcp
dotnet tool update --global AsyncAwaitAuditor.Mcp
dotnet tool uninstall --global AsyncAwaitAuditor.Mcp
```

Run without installing (needs the .NET 10 SDK):

```powershell
dnx AsyncAwaitAuditor.Mcp@0.3.0 --yes
```

Install from a local package folder (for example one produced by `dotnet pack ... -o artifacts`):

```powershell
dotnet tool install --global AsyncAwaitAuditor.Mcp --add-source <folder>
```

`.mcp.json` (global tool installed as above):

```json
{
  "mcpServers": {
    "asyncawaitauditor": {
      "command": "asyncawaitauditor-mcp"
    }
  }
}
```

`.mcp.json` (no install, pinned version via `dnx`, ships with the .NET 10 SDK):

```json
{
  "mcpServers": {
    "asyncawaitauditor": {
      "command": "dnx",
      "args": ["AsyncAwaitAuditor.Mcp@0.3.0", "--yes"]
    }
  }
}
```

Use `"command": "dotnet", "args": ["dnx", "AsyncAwaitAuditor.Mcp@0.3.0", "--yes"]` if `dnx` is not on `PATH`.
For a local, unpublished package add `"--add-source", "<folder>"` to `args`.

### Optional: load a solution at startup

Pass `--solution <path>` to load a solution when the server starts. Tools then accept calls without `sessionId` and use that default session; an explicit `sessionId` still wins and `load_solution` works as before.

```json
{
  "mcpServers": {
    "asyncawaitauditor": {
      "command": "asyncawaitauditor-mcp",
      "args": ["--solution", "D:/src/MyApp/MyApp.sln"]
    }
  }
}
```

Without the flag nothing is loaded and there is no working-directory fallback: calls without `sessionId` fail with `InvalidArgument`. A missing or unloadable path is reported on stderr and as a tool error (`FileNotFound`, `WorkspaceIncomplete`); the server keeps running. The load runs in the background, so early calls wait for it.

> **Security:** `--solution` is explicit trust of that path. Loading runs the solution's MSBuild logic and analyzers, exactly like `load_solution`.

### Command-line audit (no MCP)

```powershell
dotnet tool install --global AsyncAwaitAuditor.Cli
asyncawaitauditor audit D:/src/MyApp/MyApp.sln --profile Blocking --profile Cancellation --format json --out D:/reports/audit.json
```

`audit <solution> [--profile <name>]... [--format json|md] [--out <file>] [--include-tests]`: all profiles by default, Markdown to stdout without `--out`; `--out` never overwrites. Same safety rules as the server: read-only, and loading runs the solution's MSBuild logic and analyzers, so only audit code you trust. The tool is a separate package (`AsyncAwaitAuditor.Cli`, command `asyncawaitauditor`) from the MCP server.

### Option 3: Skill only

Copy `.claude/skills/aspnetcore-async-auditor/` into `~/.claude/skills/` (or extract `aspnetcore-async-auditor.zip` there). No engine: the skill runs on the scanner or Grep tier.

## Repository layout

| Project | Role |
|---|---|
| `Contracts` | Public DTOs, enums, rule ids, error codes, JSON options |
| `Core` | Rule catalogue and finding queries (filter, order, page); no Roslyn or MCP dependency |
| `Roslyn` | Workspace loading, semantic helpers, symbol resolution, call-chain tracing, session store |
| `Rules` | The rule packs, one per profile, reporting through the catalogue |
| `Infrastructure` | Report rendering and the policed report-file writer |
| `Application` | Use cases: audit engine and service, trace and method flow, report generation |
| `Mcp`, `Cli` | Thin hosts over `Application` |

Tests: `Unit` (Core, Infrastructure), `Roslyn` (rules on in-memory compilations), `Workspace` (MSBuild loading), `Mcp` (server over stdio), `E2E` (packs and installs both tools).

## Build and test

```powershell
dotnet test AsyncAwaitAuditor.slnx
dotnet pack src/AsyncAwaitAuditor.Mcp -c Release -o artifacts
```

`dotnet test` includes `InstalledToolSmokeTests`: it packs the tool, installs it into a temp `--tool-path`, runs it from an unrelated working
directory over stdio and analyzes the sample solution.

## Acknowledgements

- [David Fowler's ASP.NET Core Diagnostic Scenarios](https://github.com/davidfowl/AspNetCoreDiagnosticScenarios) is the primary source for the async/await scenarios and guidance this project's rules are based on. The rules paraphrase the ideas; no text or sample code from that repository is included.
- [CWM.RoslynNavigator](https://github.com/codewithmukesh/dotnet-agent-kit) (MIT) inspired the MCP conventions used here (error codes, paging fields, response encoding). No code was copied.

## Licence

MIT, Copyright (c) 2026 Bilal Mehrban. See [LICENSE](LICENSE).
