# Finding format, severity and report templates

## Severity rubric (do not exaggerate)

| Severity | Definition | Typical examples (context decides) |
|---|---|---|
| **Critical** | Confirmed or strongly evidenced risk of deadlock, severe resource exhaustion, data corruption, or major production failure. | `async void` on a request/background path whose body can throw (process crash); `.Result`/`.Wait()` under a held lock or in a context-bound host (real deadlock); fire-and-forget capturing a scoped `DbContext` with writes that silently never happen; shared mutable state corrupting data under concurrency; unbounded fan-out over unbounded input on a request path. |
| **High** | Significant scalability, reliability or concurrency risk. | Sync-over-async on a hot request path (starvation); `Task` returned from inside `using` (disposed early); `SemaphoreSlim.Release` missing from `finally`; `BackgroundService` loop ignoring `stoppingToken`; background task using `HttpContext`; token dropped on the long-running call in a request path. |
| **Medium** | Incorrect async behavior or meaningful performance/resource inefficiency. | Missing `CancellationToken` through a layer; `Task.Run` in a request handler; `catch (Exception)` swallowing cancellation; unawaited task with no capture risk; sequential independent awaits on a user-facing path; non-disposed timeout CTS per request; sync DB call on a moderate path. |
| **Low** | Minor inefficiency or unnecessary complexity. | `async` method with no await; `ContinueWith` where `await` is clearer; `Task.Run(() => trivial)`; missing `await using` where disposal is cheap. |
| **Informational** | Valid implementation with an optional improvement. | Elidable state machine; `PeriodicTimer` instead of `Timer`; `WaitAsync` instead of hand-rolled timeout; analyzer suggestions. |

Severity modifiers: raise one level for proven hot path, public/internal-facing endpoint with no throttling, or evidence of prior incident; lower one level for admin/low-traffic paths, startup-only, dev tooling, bounded small inputs, or when a mitigating control exists (rate limit, queue, circuit breaker). Say which modifier you applied.

## Nature of the finding (required label, distinct from severity)
- **Confirmed defect** - wrong under language/runtime rules regardless of load.
- **Potential defect requiring runtime context** - correct only if some unverifiable fact holds (traffic, config, external implementation, deployment model). State the fact.
- **Performance optimization opportunity** - behavior correct, throughput/latency improvable.
- **Best-practice recommendation** - style/maintainability/robustness.

## Confidence
Confirmed / High / Medium / Low - see `false-positive-guardrails.md`.

## Finding template (use exactly this structure)

````markdown
### [High] Sync-over-async in OrderController.Get (F-007)

**Rule:** ASYNC001 (scanner BLK001)   <!-- engine rule ID first; see rule-id-map.md -->
**Location:** `src/Shop.Api/Controllers/OrderController.cs:42`
**Category:** Thread Pool   <!-- Async/Await | Cancellation | Concurrency | Thread Pool | Resource Management -->
**Nature:** Confirmed defect   <!-- or: Potential defect requiring runtime context | Performance optimization opportunity | Best-practice recommendation -->
**Exposure:** ASP.NET Core request path   <!-- request path | background worker | startup only | offline tool | test | unknown -->
**Trace:** `GET /orders/{id} (OrderController.Get) -> OrderService.Get -> OrderRepository.GetAsync(...).Result`

**Problematic implementation:**
```csharp
public IActionResult Get(int id) {
    var order = _service.GetAsync(id).Result;
    return Ok(order);
}
```

**Why this is a problem:**
Explain the technical mechanism in 2-4 sentences; name deadlock vs. starvation explicitly and why it applies (or does not) to this hosting model.

**Runtime impact:**
- Concrete consequences (starvation under concurrent load, latency, lost exceptions, resource exhaustion, incorrect cancellation...).
- State dependency on load/config if any.

**Recommended implementation:**
```csharp
public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) {
    var order = await _service.GetAsync(id, cancellationToken);
    return Ok(order);
}
```

**Why this solution is better:**
Why it fixes the mechanism, plus trade-offs and compatibility notes (API contract, binary compatibility, behavior change in exceptions, ordering, DI lifetime, TFM requirements). Mention the smallest-change principle and anything deliberately not changed.

**Validation:** tests to add or run that would prove the fix (for example a pre-cancelled token reaches the repository).

**Confidence:** Confirmed | High | Medium | Low
**Caveats:** analysis limits for this finding (unresolved edge, token overload missing in the resolved package version, runtime fact not verified). Omit when none.
**References:** [Source scenario - Avoid using Task.Result and Task.Wait](https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/AsyncGuidance.md#avoid-using-taskresult-and-taskwait); [ASP.NET Core best practices](https://learn.microsoft.com/aspnet/core/fundamentals/best-practices)
````

Rules for fields:
- Heading: `[Severity] Title (F-NNN)`. IDs are sequential and shared with the inventory (`F-001`...).
- Location: repo-relative path with 1-based line of the *root cause*, not the caller. Extra locations go under "Also affects".
- Show the **original** C# verbatim from the file (trim to the relevant lines, keep identifiers), then corrected code that compiles in context (check usings, signature changes, callers that must change).
- References: at least one authoritative link: the source scenario (permalink from the references files) and/or Microsoft docs. Do not cite a source for a claim it does not make.
- Group repeated instances of one pattern into a single finding with a table of locations; keep the full write-up for the representative one.

## `async-audit-report.md` skeleton
0. **Header** - mode/profile, solution path, commit and branch if known, tools used, date.
1. **Solution overview** - projects, TFMs, hosting model(s), entry points, notable libraries (EF Core, Azure SDK, Redis, SignalR), DI registrations of interest.
2. **Audit scope and methodology** - mode, paths, tools used (Roslyn/LSP/build analyzers/scanner), what was traced; limitations of each tool.
3. **Executive summary** - counts by severity and category, top 3 risks in plain language, overall risk assessment (Low/Moderate/High/Severe with one-paragraph justification).
4. **Findings by severity** - table: ID, severity, title, location, nature, confidence.
5. **Detailed findings** - grouped by severity, then category; use the finding template.
6. **Recommended fixes** - consolidated, ordered; what a single systemic fix resolves.
7. **Potential systemic problems** - e.g. "no CancellationToken convention in repository layer", "ad-hoc Task.Run in 14 services", "all hosted services lack per-iteration try/catch"; with counts and the root convention to change.
8. **Rules executed and skipped** - each engine rule ID with the tool that evaluated it (MCP tool, compiler diagnostic, scanner plus tracing, or manual) and the reason for any skip. Then **unanalyzed areas and limitations** - files skipped (generated, tests, vendor), external assemblies, unresolved dynamic dispatch, missing tool coverage, build failures, config not available.
9. **Suggested remediation order** - by risk reduction per effort; dependencies between fixes (bottom-up token threading); quick wins vs. design changes.

Also include `Findings by category` (Async/Await, Cancellation, Concurrency, Thread Pool, Resource Management) as a cross-reference table in section 4.

## `async-audit-inventory.md` skeleton
A single table of **all** suspicious patterns detected (including those judged not-a-defect), without repeating descriptions:

| File | Line | Method | Pattern | Finding ID | Status |
|---|---|---|---|---|---|
| `src/Api/OrderController.cs` | 42 | `Get` | BLK001 `.Result` | F-007 | Confirmed |

Status values: `Confirmed`, `Potential (needs runtime context)`, `Optimization`, `Recommendation`, `Dismissed (false positive: <reason>)`, `Not analyzed (<reason>)`. Every scanner candidate must end in exactly one status; none may remain `Unreviewed`.

## `async-audit-results.json`
Machine-readable copy of the same data: `schemaVersion` (`1`), `tool` (name and version), `source` (solution path, commit if known, per-file content hashes for stale detection), `coverage` (projects, TFMs, files by kind: production/test/generated, load problems), `rulesExecuted` (rule ID, tool, status), `findings[]` (`id`, `ruleId`, `scannerRuleId`, `severity`, `nature`, `confidence`, `exposure`, `category`, `location{path,startLine,endLine}`, `trace`, `recommendation`, `validation`, `caveats`), and `inventory[]` (file, line, method, pattern, findingId, status). Same finding IDs as the Markdown report. Write it after the report so counts match.

## Executive-summary wording rules
- Lead with the verdict and the 2-3 findings that matter most; quantify (counts, number of affected endpoints).
- Distinguish "defects that fail in production today" from "latent risks that surface under load".
- Do not pad with Informational items.
