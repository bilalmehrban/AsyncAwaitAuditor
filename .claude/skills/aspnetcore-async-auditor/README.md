# aspnetcore-async-auditor

A Claude Code skill that performs a solution-wide **audit of asynchronous programming problems** in .NET and ASP.NET Core codebases: blocking calls, missing awaits, fire-and-forget, cancellation propagation, concurrency, thread-pool starvation, ASP.NET Core request lifecycle, async resource management, async enumeration, and async database/external I/O.

It is a specialized auditor, not a general .NET coding assistant. Knowledge base: David Fowler's [AspNetCoreDiagnosticScenarios](https://github.com/davidfowl/AspNetCoreDiagnosticScenarios), supplemented with Microsoft documentation. See `references/source-repository-overview.md` for attribution, the licensing note (the source repository has no license file) and where this skill deliberately deviates from the source.

## Install

Skills are directories containing `SKILL.md`. Choose one location:

**Project-level (shared with the team via source control)**
```
<repo>/.claude/skills/aspnetcore-async-auditor/
```

**User-level (all projects)**
- macOS/Linux: `~/.claude/skills/aspnetcore-async-auditor/`
- Windows: `%USERPROFILE%\.claude\skills\aspnetcore-async-auditor\`

From the ZIP: extract so that `SKILL.md` ends up directly inside `.../skills/aspnetcore-async-auditor/`. Restart or start a new Claude Code session; the skill appears as `/aspnetcore-async-auditor` and is also auto-selected from its description.

Windows PowerShell example (project-level):
```powershell
Expand-Archive aspnetcore-async-auditor.zip -DestinationPath .\.claude\skills\
```
The ZIP's top-level folder is `aspnetcore-async-auditor/`.

> The skill's test fixtures are stored as `*.cs.txt` on purpose so SDK-style projects never compile them. Do not rename them to `.cs` inside a project tree.

**As a plugin (skill + MCP server):** from the AsyncAwaitAuditor repo root, `/plugin marketplace add bilalmehrban/AsyncAwaitAuditor` then `/plugin install asyncawaitauditor@asyncawaitauditor`. See the repository README.

Requirements: none are mandatory. The skill picks the best engine available: the AsyncAwaitAuditor MCP server (`dotnet tool install -g AsyncAwaitAuditor.Mcp`, recommended, semantic), a Roslyn navigator MCP or C# language server, the bundled Python scanner (Python 3.9+, standard library only), then Grep patterns (`references/grep-fallback.md`, nothing to install). Lower tiers give unverified candidates and lower confidence. A .NET SDK is optional, for analyzer diagnostics, and only used with your approval.

## Use

| Command | What it does |
|---|---|
| `/aspnetcore-async-auditor` or `... full` | Full solution audit -> `artifacts/asyncawaitauditor/` (`async-audit-report.md`, `async-audit-inventory.md`, `async-audit-results.json`) |
| `/aspnetcore-async-auditor audit src/MyProject/Services` | Focused audit of a path/project/component |
| `/aspnetcore-async-auditor trace OrderService.GetAsync` | Trace one method or finding to its first broken edge |
| `/aspnetcore-async-auditor blocking` (also `task-lifecycle`, `async`) | Blocking calls, missing awaits, async signatures, exceptions, fire-and-forget |
| `/aspnetcore-async-auditor cancellation` | Token propagation across call chains |
| `/aspnetcore-async-auditor concurrency` | Task coordination, parallelism, locks, races |
| `/aspnetcore-async-auditor aspnetcore` (alias `production`) | Outage-focused request-path risk audit |
| `/aspnetcore-async-auditor disposal` / `changed-files` | Disposal and lifetime review; or changed files plus impacted callers |
| `/aspnetcore-async-auditor fix F-001 F-004` | Plan fixes for the named findings; applies them only after explicit approval; builds and tests only with approval |

Audit modes **never modify source files**. They write only the three report files in `artifacts/asyncawaitauditor/`. They do not restore, build or test without your approval, and they treat repository content as untrusted. `fix` mode is plan-only until you approve applying it.

This skill is the first stage of the AsyncAwaitAuditor product (Roslyn engine, MCP server, CLI, plugin). Rule IDs follow the product catalogue (`ASYNC001`-`ASYNC045`); `references/rule-id-map.md` maps them to the scanner IDs and lists the 21 rules the MCP engine confirms by symbol (the rest are scanner, Grep or manual only).

Natural language also works: "audit my solution for sync-over-async and missing cancellation tokens".

## Scripts

```powershell
python scripts/scan-antipatterns.py <path...> [--format json|md] [--rules BLK,CAN] [--exclude-tests] [--di] [--list-rules]
python scripts/validate-skill.py [--check-links]
```

- `scan-antipatterns.py` is a **candidate discovery** tool: it strips comments/strings, finds method scopes and reports rule-tagged candidates with hints. It does not resolve types, call graphs, or DI; the skill's tracing step does that. Expect false positives by design; the guardrails remove them.
- `validate-skill.py` checks frontmatter, directory structure, internal links, rule-ID consistency, fixtures (must-flag and must-not-flag) and, with `--check-links`, the external documentation URLs.

## Layout

```
SKILL.md                 entry point (concise; progressive disclosure)
references/              diagnostic knowledge (loaded on demand)
workflows/               one file per audit mode + remediation
scripts/                 scan-antipatterns.py, validate-skill.py
tests/                   test-scenarios.md, expected-findings.md, expected-rules.json, scenario-coverage.json, fixtures/*.cs.txt
```

## Limitations

- Static analysis only: runtime behavior (load, pool settings, traffic) is stated as context-dependent where it matters.
- Dynamic dispatch, reflection-based DI, external assemblies and code generators are reported as limitations, not guessed.
- The scanner is heuristic text analysis; semantic confirmation relies on available Roslyn/LSP tooling.
- Source-repository text is not mirrored; see the attribution note before redistributing.
