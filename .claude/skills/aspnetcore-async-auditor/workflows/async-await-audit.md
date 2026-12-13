# Workflow: async/await audit

Mode: `async [paths...]`. Focus: blocking calls, missing awaits, unawaited tasks, incorrect async signatures, async exception handling, fire-and-forget. Read-only for source files. Load: `references/async-await-antipatterns.md`, `references/blocking-and-thread-pool-starvation.md`, `references/fire-and-forget.md`.

## Steps
1. **Orient:** hosting model (deadlock vs starvation wording), TFM, roots (controllers, handlers, hosted services).
2. **Compiler signals first, if building was approved (SKILL.md rule 1b):** `dotnet build` diagnostics `CS4014`, `CS1998`, `CS8425`, plus `CA1849`, `VSTHRD002/100/101/103/110` when analyzers exist.
3. **Scanner, restricted rules:** `python scripts/scan-antipatterns.py <root> --rules BLK,ASY,FF,IO,POOL --format json`.
4. **Blocking calls (BLK/IO):** for each, resolve the receiver type (is it a `Task`?), skip completed-task reads, trace to a root, determine whether the root is a request path/hosted loop/startup. Check callers for the chain to make async. Rate by load profile.
5. **Missing/unawaited tasks (ASY004, FF):** follow the returned task to every hop; one discard anywhere is the defect. Check what the discarded task captures and where exceptions go.
6. **Signatures (ASY001/002/003/005/007/008):** `async void` (legit event handler?), async lambdas bound to `Action`, async without await (async-over-sync?), trivial pass-through vs returned-task-in-scope defect, `Task<Task>`.
7. **Exception handling around async:** try/catch around un-awaited returns, swallowed `OperationCanceledException`, `throw ex;`, `AggregateException` shape changes between `.Result` and `GetAwaiter().GetResult()`, `WhenAll` first-exception behavior.
8. **Classification and fixes:** per `references/finding-format-and-severity.md`. Fixes must walk the chain: "make this async" is only valid once callers up to the first async-capable frame are accounted for (interface contracts, overrides of sync framework members, constructors, property getters).
9. **Artifacts:** `async-audit-report.md` (mark mode "Async/Await audit"; other categories are out of scope - say so) and `async-audit-inventory.md`.

## Mode-specific traps
- `.Result` after `await Task.WhenAll(...)` is not blocking.
- `async` that implements an async interface and returns a completed task is fine.
- `Task.Run(async () => ...)` is not `Task<Task>`; `Task.Factory.StartNew(async () => ...)` is.
- `_ = Task.Run(...)` in `Program.cs` with its own try/catch is deliberate.
