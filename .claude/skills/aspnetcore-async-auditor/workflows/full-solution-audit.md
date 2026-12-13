# Workflow: full solution audit

Mode: `full` (default). Scope: every production project in the solution. Read-only for source files.

## Phase 0 - Preconditions
1. Confirm the working directory contains a solution or projects (`*.sln`, `*.slnx`, `*.csproj`). If not, ask for the path.
2. Do not modify source. The only writes are `async-audit-report.md`, `async-audit-inventory.md` and `async-audit-results.json` in `artifacts/asyncawaitauditor/` under the solution root, or the directory the user named (mention if prior versions exist and will be replaced).
3. Create a scratch list of "Not analyzed" items as you go (feeds report section 8).

## Phase 1 - Orient (cheap, exact)
1. Enumerate projects and TFMs: read `*.csproj`, `Directory.Build.props`, `global.json`. Record SDK type (`Microsoft.NET.Sdk.Web`/`Worker`/`BlazorWebAssembly`, WPF, library).
2. Determine hosting model(s) -> deadlock vs starvation language (`references/modern-dotnet-guidance.md`).
3. Entry points: `get_endpoint_map` or grep `[Http*]`, `Map*(`, `UseMiddleware`, `IMiddleware`, `IHostedService|BackgroundService`, `Hub`, `IAuthorizationHandler`, filters.
4. DI registrations: `get_di_registrations` or `python scripts/scan-antipatterns.py <root> --di`. Note lifetimes of services involved in async flows, `AddHttpClient`, `AddDbContext`, `AddHostedService`.
5. Exclusions: `bin`, `obj`, generated (`*.g.cs`, `*.Designer.cs`, `*.generated.cs`), migrations, test projects (audit separately only if requested; rate Informational).

## Phase 2 - Deterministic signals
1. Only if the user approved building (SKILL.md rule 1b), run it (it writes `bin/obj`): `dotnet build <sln> -p:AnalysisMode=All -p:TreatWarningsAsErrors=false -v:q`. Collect `CS4014`, `CS1998`, `CS8425`, `CA2016`, `CA1849`, `CA2012`, `CA2247`, `VSTHRD*` if present. These are authoritative; map each to a candidate.
2. If the build fails, record the cause under limitations and continue with semantic navigation.

## Phase 3 - Candidate discovery
1. `python scripts/scan-antipatterns.py <root> --format json --exclude-tests > <scratch>/candidates.json` (use the skill's absolute path to the script).
2. Review the per-rule counts. A very high count for one rule signals a systemic convention (candidate for report section 7).
3. Supplement with semantic discovery for what the scanner cannot see: interface implementations of `Task`-returning members, delegates stored as `Action`, `Task`-returning calls whose result is dropped (use diagnostics `CS4014`/`VSTHRD110` when available), middleware ordering, queue/handler frameworks (MediatR, MassTransit, Hangfire).

## Phase 4 - Triage and trace
For every candidate (and compiler/analyzer hit):
1. Apply `references/false-positive-guardrails.md`. Dismiss with a reason, or continue.
2. Run the ten-step trace in `references/call-chain-tracing.md`; write the one-line `Trace:`.
3. Merge candidates sharing a chain; keep the finding at the first failing hop.
4. Group repeated instances of one pattern.
Work by risk: request-path roots first, then hosted services, then startup/library code. Spend depth where severity can be High or Critical.

## Phase 5 - Classify
Category, nature, severity (with modifiers), confidence. Cross-check Critical/High: complete trace, hosting model stated, not Low confidence (else downgrade or label as needing runtime context).

## Phase 6 - Write fixes
Per `references/finding-format-and-severity.md`: verbatim original, corrected compilable code, trade-offs, compatibility. Check the fix against TFM, callers, interface implementations and DI lifetimes. Prefer the smallest change; list prerequisite fixes (bottom-up token threading).

## Phase 7 - Artifacts
1. `async-audit-report.md`: sections 1-9 per the skeleton (solution overview; scope and methodology; executive summary incl. overall risk assessment; findings by severity and by category; detailed findings; recommended fixes; systemic problems; unanalyzed areas and limitations; suggested remediation order).
2. `async-audit-inventory.md`: one row per scanner candidate or compiler hit: file, line, method, pattern (rule ID + short name), finding ID, status. No description duplication.
3. Verify consistency: every `F-NNN` in the report appears in the inventory, every inventory row has a final status, file/line references open to the right code (spot check five).

## Phase 8 - Chat summary
Verdict, severity counts, top three risks, artifact paths, key limitations, and: "Run `/aspnetcore-async-auditor fix F-001 F-004 ...` to remediate approved findings."

## Exit criteria
- No candidate left `Unreviewed`.
- Executive summary states overall risk (Low/Moderate/High/Severe) with justification.
- Limitations section lists unanalyzed projects/areas and tool gaps.
- No source file was modified.
