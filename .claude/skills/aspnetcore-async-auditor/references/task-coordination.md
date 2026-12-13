# Task coordination (WhenAll, WhenAny, sequencing, parallelism)

Scanner rules: `CON001`, `CON002`, `CON006`, `CON009`. Do **not** recommend parallelism by reflex; decide from the checklist below.

## Sequential awaits of independent operations (`CON002`)
```csharp
var user = await users.GetAsync(id, ct);        // independent of the next two
var orders = await orders.ForUserAsync(id, ct);
var prefs = await prefs.GetAsync(id, ct);
```
Latency is the **sum** of the three. Running them concurrently makes it the **max**:
```csharp
var userTask = users.GetAsync(id, ct);
var ordersTask = orders.ForUserAsync(id, ct);
var prefsTask = prefs.GetAsync(id, ct);
await Task.WhenAll(userTask, ordersTask, prefsTask);
var (user, orders, prefs) = (await userTask, await ordersTask, await prefsTask);
```

### Decide before recommending (all must hold)
1. **True independence:** no call consumes another's result or side effect; no required ordering (write-then-read, idempotency keys, saga steps).
2. **Different resources, or a resource that tolerates concurrency.** `DbContext` instances are **not** thread-safe and reject concurrent operations on one instance ("a second operation was started on this context instance"). Two EF queries on the same injected `DbContext` must stay sequential, or use separate contexts (`IDbContextFactory<T>`), or a single combined query. `HttpClient`, `Stream` copy operations to different targets, Redis multiplexer: concurrent is fine.
3. **Downstream limits:** rate limits, DB connection-pool size (default pool max 100 per connection string for SqlClient), vendor concurrency caps, per-request fan-out multiplied by concurrent requests.
4. **Latency matters:** user-facing path vs. nightly job. If the callee is a 2 ms cache lookup, skip.
5. **Error semantics acceptable:** `WhenAll` starts all, waits for all, and an `await` surfaces only the first exception; other tasks keep running unless cancelled.
6. **Request-state safety:** concurrent tasks must not touch `HttpContext`/`Request`/`Response` (not thread-safe - see `aspnetcore-lifecycle.md`).
Report as **Performance optimization opportunity** (Low/Medium), never as a defect, unless the code is in a latency-critical path with measurable fan-out. If rule 2 fails, say "do not parallelize" and downgrade to Informational.

## `Task.WhenAll`
- Correct: tasks are **started first**, then awaited together. `await Task.WhenAll(items.Select(Process))` starts everything immediately (the `Select` is lazy but `WhenAll` enumerates it once).
- Defects: (a) enumerating a lazy `Select` twice (`WhenAll` then `.Select(t => t.Result)` re-invokes the factory - duplicates the work); materialize with `ToArray()`/`ToList()`; (b) `foreach` + `await` inside the loop when the intent was concurrency; (c) `WhenAll` with 10k+ elements and no bound (`CON001`); (d) `Task.WaitAll` (blocking, see `blocking-and-thread-pool-starvation.md`); (e) ignoring that only the first exception propagates (inspect `whenAllTask.Exception` for all); (f) passing `async` lambdas that capture a loop variable by closure incorrectly (rare since C# 5 `foreach` semantics, still true for `for`).
- Reading `.Result` after `await WhenAll` is safe (completed) - not a blocking defect.

## Unbounded concurrency (`CON001`)
Signals: `Task.WhenAll(source.Select(x => CallAsync(x)))` where `source` is request-sized/DB-sized/unbounded; `Parallel.ForEach` over I/O; `Task.Run` per item.
Bounding options (smallest sufficient first):

| Option | Use when | Notes |
|---|---|---|
| `Parallel.ForEachAsync(source, new ParallelOptions { MaxDegreeOfParallelism = n, CancellationToken = ct }, async (x, ct) => ...)` | .NET 6+, item-level work | Stops starting new items after the first exception and cancels; built-in bound. |
| `SemaphoreSlim` gate around each call | any version, bounded by external limit | `await gate.WaitAsync(ct); try { ... } finally { gate.Release(); }` |
| `source.Chunk(n)` + `WhenAll` per chunk | simple batching | Slower than a sliding window (a slow item stalls its chunk). |
| `Channel<T>` with N consumers | pipeline / back-pressure / long-lived | Best for sustained load. |
| `System.Threading.RateLimiting` | rate (per-second) limits | Concurrency limiter and token bucket variants. |
| `HttpClient` handler limit (`SocketsHttpHandler.MaxConnectionsPerServer`) | HTTP only | A limit, not a plan; queued requests still time out. |

## `Parallel.For/ForEach` with async or I/O
- `Parallel.ForEach(items, async x => await Do(x))` binds to `Action<T>` -> **async void**: the loop finishes before the work; exceptions crash the process (`ASY007`/`CON006`). Use `Parallel.ForEachAsync` or `WhenAll` with a bound.
- `Parallel.ForEach(items, x => Do(x).Wait())` blocks pool threads (sync-over-async x N). Starvation risk: High.
- `Parallel.For` is right for CPU-bound partitionable loops, not for I/O.

## `Task.WhenAny`
- Typical correct uses: first-response races, timeouts (prefer `WaitAsync(timeout)` on .NET 6+), consuming completions in order of finish (.NET 9 adds `Task.WhenEach`).
- Defects: (a) losers never observed (their faults are lost) - attach `ContinueWith`/await them in a `finally`, or cancel them via a linked CTS and await; (b) loop `while (pending.Count > 0) { var t = await Task.WhenAny(pending); pending.Remove(t); ... }` is O(n^2) and slow for large n; (c) `WhenAny(task, Task.Delay(timeout))` without cancelling the delay leaks a timer (source: *Cancelling uncancellable operations*, `cancellation-propagation.md`); (d) result ignored: `await Task.WhenAny(a, b);` then using `a.Result` as if `a` won; (e) timeout wrapper that "cancels" by abandoning: the work continues.
- `CON009` is discovery only; always inspect what happens to the losing tasks.

## `Task.Run` fan-out (uncontrolled)
`items.Select(i => Task.Run(() => Work(i)))` creates N pool work items. For CPU-bound work bound it to `Environment.ProcessorCount` (`Parallel.ForEach`); for I/O do not use `Task.Run` at all (call the async API directly).

## Fire-and-wait ordering traps
- Starting a task, then doing an unrelated `await`, then `await`ing the first: fine, but the first task's exception is unobserved until awaited; if the second await throws, the first is lost.
- `var t = Foo(); ... return;` without awaiting `t` on some branch: unobserved task (`fire-and-forget.md`).
- Awaiting in a `finally`/`catch` can mask the original exception.

## References
- `Parallel.ForEachAsync`: <https://learn.microsoft.com/dotnet/api/system.threading.tasks.parallel.foreachasync>
- Task-based asynchronous pattern (combinators): <https://learn.microsoft.com/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap>
- EF Core DbContext threading: <https://learn.microsoft.com/ef/core/dbcontext-configuration/#avoiding-dbcontext-threading-issues>
- `Task.WaitAsync`: <https://learn.microsoft.com/dotnet/api/system.threading.tasks.task.waitasync>
- ASP.NET Core rate limiting middleware (inbound limits; not a substitute for bounding outbound concurrency): <https://learn.microsoft.com/aspnet/core/performance/rate-limit>
- Channels: <https://learn.microsoft.com/dotnet/core/extensions/channels>
