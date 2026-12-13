# Workflow: concurrency audit

Mode: `concurrency [paths...]`. Focus: task coordination, parallelism, synchronization, shared state, races. Read-only for source files. Load: `references/task-coordination.md`, `references/concurrency-and-synchronization.md`, `references/aspnetcore-lifecycle.md`.

## Steps
1. **Shared-state inventory.** Use `get_di_registrations`/`--di` to list singletons and hosted services. For each, list mutable instance/static fields and who writes them (request flows? timers? parallel loops?). Scoped/transient state touched by one flow is not shared.
2. **Scanner:** `python scripts/scan-antipatterns.py <root> --rules CON,ASY005,ASY007,ASY009,POOL --format json`.
3. **Coordination patterns (CON001/002/006/009):**
   - Sequential independent awaits: apply the independence checklist in `references/task-coordination.md` (dependency, shared `DbContext`, rate limits, pool limits, latency relevance). Report as optimization, never as a defect; write "do not parallelize" when the checklist fails.
   - `Task.WhenAll`: unbounded fan-out? lazy `Select` enumerated twice? exception semantics?
   - `Task.WhenAny`: losing tasks observed/cancelled? timers leaked?
   - `Parallel.ForEach` with async/blocking bodies; bounded `Parallel.ForEachAsync` as fix on .NET 6+.
   - `Task.Run` fan-out and request-handler `Task.Run` (`POOL001`).
4. **Synchronization (CON003/004/005/008):** `SemaphoreSlim` (release in `finally`, wait outside `try`, shared instance, token on wait), `lock` containing async/blocking calls, `Monitor`/`Mutex` across `await`, `ConcurrentDictionary` check-then-act and async `GetOrAdd`, `Lazy<Task<T>>` caching of faulted tasks, TCS without `RunContinuationsAsynchronously`.
5. **Races (CON007):** unsynchronized static/singleton collections, lazy init races, non-atomic read-modify-write, `AsyncLocal` holding disposable/non-thread-safe values, `HttpContext`/`DbContext` shared across tasks.
6. **Deadlock search:** lock ordering, re-entrant `SemaphoreSlim(1)`, blocking waits under locks, startup-order deadlocks between hosted services, inline TCS continuations under locks. Claim "deadlock" only with the mechanism shown.
7. **Trace and rate:** each Critical/High finding needs the concrete interleaving ("T1 holds A, T2 ...") or the concrete resource exhaustion path.
8. **Fixes:** smallest sufficient (`Interlocked`, concurrent collection, `Lazy<T>`, `Channel<T>` serialization, `SemaphoreSlim` with correct template, bound with `Parallel.ForEachAsync`). Explain trade-offs (ordering, back-pressure, memory).
9. **Artifacts:** report + inventory; include a "shared state map" table in report section 7.
