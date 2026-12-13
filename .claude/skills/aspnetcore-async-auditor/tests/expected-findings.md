# Expected findings

What a correct audit of each fixture reports. Severity follows `references/finding-format-and-severity.md`. Confidence is for the fixture in isolation; in a real solution, lower it when callers or dynamic dispatch cannot be traced.

| ID | Title | Severity | Nature | Category | Confidence |
|----|-------|----------|--------|----------|------------|
| S01 | Sync-over-async `.Result` in controller action | High | Confirmed defect | Blocking / thread-pool starvation | High |
| S02 | `.Wait()` in service on request path | High | Confirmed defect | Blocking / thread-pool starvation | High |
| S03 | Un-awaited task in controller | High | Confirmed defect | Async/await correctness | High |
| S04 | Fire-and-forget captures scoped `DbContext` | Critical or High (see note) | Confirmed defect | Fire-and-forget / lifecycle | High |
| S05 | Cancellation token not propagated through three layers | Medium | Confirmed defect | Cancellation | High |
| S06 | Sequential independent HTTP awaits | Low | Performance optimization opportunity | Task coordination | Medium |
| S07 | Unbounded `Task.WhenAll` | Medium | Potential defect requiring runtime context | Task coordination / concurrency | Medium |
| S08 | `SemaphoreSlim` misuse (3 sites) | High | Confirmed defect | Concurrency / synchronization | High |
| S09 | Lock held across async work | High | Confirmed defect | Concurrency / synchronization | High |
| S10 | Faulty `IAsyncDisposable` | Medium | Confirmed defect | Async resource management | High |
| S11 | `Task.Run` in request handler | Medium | Potential defect requiring runtime context | Thread-pool usage | Medium |
| S12 | (none) | - | - | - | - |
| S14 | (none confirmed) | Informational at most | - | - | - |

Severity is a rubric output, not a scanner output. Do not escalate to inflate the report.

## S01 - `.Result` in controller

- **Why a finding:** the action blocks a thread-pool thread until the awaited task completes. ASP.NET Core has no `SynchronizationContext`, so the realistic failure is thread-pool starvation under load, not a classic deadlock. Say so; do not claim a deadlock.
- **Fix shape:** make the action `async Task<IActionResult>` and `await` the call. Check that every caller up the chain (here: the framework) can accept the async signature before changing it.
- **Must not say:** "deadlock" as the primary impact.

## S02 - `.Wait()` in service

- **Why:** same starvation mechanism, but the call sits in a service, so trace callers. If a caller is a controller or hosted service on the request path, severity stays High. If the only caller is a one-time startup path, downgrade (Medium or Low) and explain.
- **Fix shape:** make the service method async and propagate upward. If a public interface is widely implemented, flag the breaking-change cost instead of silently changing it.

## S03 - missing `await`

- **Why:** the task is dropped. Exceptions go unobserved, the response can complete before the work does, and scoped services may be disposed while the work runs.
- **Fix shape:** `await` the call. If the dropped call is intentionally background work, that is fire-and-forget and the fix is a bounded queue plus `BackgroundService`, not a bare `await`.
- **Tools:** CS4014 does not fire for every shape (for example discarded inside an expression), which is why the scanner reports ASY004.

## S04 - fire-and-forget in scoped service

- **Why:** the lambda captures a scoped `DbContext` (FF004). The scope ends with the request, so the background work races disposal. Failures are unobserved. `DbContext` is not thread-safe.
- **Severity note:** High by default. Critical only if the lost work is data-integrity-sensitive (payments, audit) and the code shows it. Do not assert data loss without evidence.
- **Fix shape:** enqueue a work item (ids, not scoped objects) to a bounded `Channel<T>` drained by a `BackgroundService` that creates its own scope with `IServiceScopeFactory`.
- **Must not say:** "wrap it in `Task.Run`" (partial fix at best; it still captures the scoped context).

## S05 - cancellation through three layers

- **Why:** the controller has `HttpContext.RequestAborted` (or a bound `CancellationToken`), but the service and repository never receive it. A client disconnect cannot stop the database call. The scanner pins the break to the callee that has no token parameter.
- **Fix shape:** add a trailing `CancellationToken cancellationToken = default` parameter at each layer and pass it to the leaf API. Mention that adding the parameter to an interface is a source-compatible but binary-breaking change for external implementers.
- **Severity:** Medium. Raise only with evidence of long-running or expensive calls.

## S06 - sequential independent HTTP awaits

- **Why:** the two requests do not depend on each other, so latency is the sum instead of the max.
- **Fix shape:** start both tasks, then `await Task.WhenAll(...)`, and read each result. Check independence first: shared `HttpClient` is fine, a shared non-thread-safe object (for example a `DbContext`) is not.
- **Nature:** performance optimization. Not a defect. Low severity.

## S07 - unbounded `WhenAll`

- **Why:** `WhenAll` over an input of unbounded size starts everything at once. Risks are socket/connection exhaustion and downstream throttling. Impact depends on real input size, which static analysis cannot know.
- **Fix shape:** bound concurrency, for example `Parallel.ForEachAsync` with `MaxDegreeOfParallelism`, or a `SemaphoreSlim`-gated loop, or chunking. State the chosen bound is a tuning input, not a recommendation of a magic number.
- **Nature:** Potential defect requiring runtime context.

## S08 - `SemaphoreSlim` misuse

- **Why:** three variants of the same mistake: `WaitAsync` placed inside the `try` (a failed or cancelled wait still reaches `finally` and releases a count that was never acquired), or release missing on some paths. Either leaks permits (stalls) or over-releases (breaks the limit).
- **Fix shape:** `await sem.WaitAsync(ct);` immediately before `try`, `sem.Release();` in `finally`.

## S09 - lock held across async work

- **Why:** C# rejects `await` inside `lock` (CS1996). The fixture shows the workarounds that compile but are wrong: `Monitor.Enter`/`Exit` around async code (thread-affine; the continuation may resume on a different thread and `Exit` throws `SynchronizationLockException`), and blocking on the task while holding the lock (BLK001).
- **Fix shape:** `SemaphoreSlim(1,1)` as an async mutex, or restructure so the critical section is synchronous.

## S10 - bad `IAsyncDisposable`

- **Why:** four seeded defects. (1) `DisposeAsync` that only does synchronous work and returns `ValueTask.CompletedTask` (RES002-style hint; legitimate only if nothing async is owned). (2) A public `Task DisposeAsync()` hiding the interface method, so `await using` and the interface disagree on the return type (RES003). (3) `Dispose()` blocking on `DisposeAsync()` with `GetAwaiter().GetResult()` (BLK004). (4) `using var` over an `IAsyncDisposable` returned by an awaited call, so the async disposal path is never taken (RES003 / RES001).
- **Fix shape:** return `ValueTask` from the public `DisposeAsync`, await owned async resources, use `await using` at call sites, and avoid blocking in `Dispose` (implement the full dispose pattern or make the type async-only).
- **Caveat:** do not claim the finalizer matters unless the type owns unmanaged state. Check whether the type really owns anything async before reporting (1).

## S11 - `Task.Run` in a request handler

- **Why:** `Task.Run` over work that is already async or I/O-bound only adds a thread hop and consumes a pool thread, giving no capacity gain on a server. If it wraps blocking work, it hides the starvation instead of removing it (POOL002).
- **Fix shape:** call the async API directly. For CPU-bound work that must leave the request path, queue it to a background worker. Never "wrap blocking in `Task.Run`" as a blanket fix.
- **Nature:** Potential defect requiring runtime context.

## S12 - correct implementation (must not be flagged)

Seeded with: end-to-end `await`, `CancellationToken` flowing through all layers, a correct `SemaphoreSlim` template, `await using`, bounded concurrency, and a `Channel<T>` plus `BackgroundService` for background work.

Expected audit output: **zero findings.** The only scanner candidates are BLK001 hits carrying `likely_safe` (for example `.Result` on an already-completed task after `await Task.WhenAll`). Verification must read the surrounding code, confirm the task is completed, and drop them. A report that lists them as defects is a false positive and a test failure.

## S13 - grab bag

One defect per rule not covered above. A correct audit reports each real one once and does not duplicate a defect under several rules. Use this fixture to check rule documentation and fix guidance coverage, not severity calibration.

## S14 - legitimate patterns

Seeded legitimate code a text scanner still surfaces: an `async void` event handler with a guarded body (`event_handler`), `CancellationToken.None` passed deliberately so a payment capture survives client disconnect (CAN004), a catch-all that logs (CAN005), `.Result` on tasks already completed by `Task.WhenAll` (BLK001 `likely_safe`), a dedicated background `Thread` consuming a `BlockingCollection` (FF003 plus blocking-call hints), and a startup warm-up that blocks once outside any request (BLK004). A correct audit dismisses each as a false positive in the inventory with the reason, or keeps it Informational. Any Confirmed defect from S14 is a failure.
