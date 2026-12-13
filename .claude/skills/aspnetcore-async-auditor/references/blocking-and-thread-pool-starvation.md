# Blocking calls and thread-pool starvation

Scanner rules: `BLK001`-`BLK004`, `IO001`-`IO004`, `POOL001`-`POOL005`. `SRC/` = `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`.

## Deadlock vs. starvation (state which one, every time)

| | Deadlock | Thread-pool starvation |
|---|---|---|
| Mechanism | Blocked thread owns a resource (a `SynchronizationContext`, a lock) the awaited continuation needs. | Every pool thread is blocked waiting for work that needs a pool thread. Pool injects new threads slowly, so latency climbs and requests time out. |
| Needs a `SynchronizationContext`? | Yes (or a held lock). | No. |
| ASP.NET Core (Kestrel, Minimal APIs, MVC) | Not by the classic mechanism: ASP.NET Core installs no `SynchronizationContext`. Still possible via locks held across a blocking wait. | **Yes - the realistic failure mode.** |
| Legacy ASP.NET (`System.Web`), WPF, WinForms, Blazor Server circuits, Xamarin/MAUI, xUnit v2 default context | Yes: `.Result`/`.Wait()` on the context thread deadlocks. | Also possible. |
| Symptom | Request hangs forever, single request. | Whole service degrades under load, then recovers or stays degraded; low CPU, high latency, growing queue. |

Rules for the report:
1. Determine the hosting model first (`Program.cs`, TFM, `Microsoft.NET.Sdk.Web` vs. `System.Web`, WPF, Blazor Server). Do not say "deadlock" for ASP.NET Core `.Result` unless a lock or custom context is demonstrated. Say "sync-over-async: thread-pool starvation risk".
2. Severity follows traffic: a `.Result` on a hot request path under concurrency is High (Critical only with evidence such as repeated starvation symptoms, a loop of blocking calls, or a deadlock-capable context). A `.Result` in `Main`, a one-time startup initializer, or a CLI tool is Low/Informational.

## Avoid using `Task.Result` and `Task.Wait` (sync over async)
Source: `SRC/AsyncGuidance.md#avoid-using-taskresult-and-taskwait`
- Sync-over-async costs **two** threads where one would do: the blocked caller plus the thread that completes the operation. Under load this starves the pool.
- Variants the source enumerates (all still blocking): `Task.Run(() => X()).Result`, `.GetAwaiter().GetResult()`, `Task.Run(() => X().Result).Result`, `X().Result`, `task.Wait()` then `GetResult()`. `Task.Run` wrapping only avoids the context deadlock; it adds a pool thread and keeps the blocking.
- Exception shape differs: `.Result`/`.Wait()` throw `AggregateException`; `GetAwaiter().GetResult()` throws the original. Callers that catch one will break when you swap to the other. When fixing by making the chain async, exceptions become the original type.
- Fix: make the call chain async up to the framework entry point (controller action, Minimal API handler, middleware `InvokeAsync`, `ExecuteAsync`). The smallest correct change is the *first* async-capable frame, not necessarily the whole solution - but follow callers until the blocking stops (see `call-chain-tracing.md`).
- Legitimate blocking: `Main` of a console app on versions without `async Main`; dedicated threads you own; test code where the framework requires it; a task that is already known complete (`await Task.WhenAll(a, b); var x = a.Result;`) - this does not block. Do not flag the completed-task read.
- Detect (scanner discovery only, then verify by tracing): `BLK001` `.Result`, `BLK002` `.Wait(`, `BLK003` `Task.WaitAll/WaitAny`, `BLK004` `GetAwaiter().GetResult()`.
- `.Wait()` on `SemaphoreSlim`, `ManualResetEventSlim`, `WaitHandle.WaitOne()`, `Monitor.Enter`, `lock` around slow I/O inside a request path are the same blocking class; report under `BLK002`/`CON003` after identifying the receiver type.

### ASP.NET Core entry points where blocking is most damaging
Controller actions and Minimal API handlers, middleware `InvokeAsync`, endpoint/action filters, `IHostedService.StartAsync`/`BackgroundService.ExecuteAsync` before the first yielding `await` (blocks host startup), DI factory delegates and constructors (blocks the first resolving request), `IOptions` post-configure callbacks, `Timer` callbacks, SignalR hub methods, `IAsyncDisposable.DisposeAsync` implementations.

## `ConcurrentDictionary.GetOrAdd` with `.Result` (and `Lazy`)
Source: `SRC/AsyncGuidance.md#concurrentdictionarygetoradd`
- `_cache.GetOrAdd(id, k => _db.People.FindAsync(k).Result)` blocks the request thread on every miss. Storing `Task<T>` fixes the block but may run the factory more than once under contention, **caches faulted/cancelled tasks forever** and has no expiry.
- Preferred: `AsyncLazy<T>`/`Lazy<Task<T>>` values with eviction of faulted entries, or `IMemoryCache.GetOrCreateAsync`/`HybridCache` (.NET 9+) which coalesce concurrent loads. Details in `concurrency-and-synchronization.md`.

## Prefer `Task.FromResult` over `Task.Run` for pre-computed or trivially computed data
Source: `SRC/AsyncGuidance.md#prefer-taskfromresult-over-taskrun-for-pre-computed-or-trivially-computed-data`
- `Task.Run(() => a + b)` queues a pool work item for a trivial computation: latency, context switch, allocation. Use `Task.FromResult(a + b)` or `ValueTask<T>` (no allocation when completed synchronously). Scanner `POOL002`.
- Caveat: a `ValueTask` must be awaited once and not be blocked on twice (CA2012).

## `Task.Run` in request handlers (offloading) - usually pointless
- `await Task.Run(() => SyncWork())` inside a controller action moves the work to another pool thread. Throughput does not improve because the pool is shared with request processing; it adds a context switch and still consumes a pool thread for the duration. (Microsoft best-practices guidance: do not use `Task.Run` to make a synchronous API asynchronous in a web server.)
- Legitimate: a UI app keeping the UI thread free; moving CPU-bound work off a thread that must stay responsive (e.g., a message loop); parallelizing CPU work with bounded concurrency in a worker.
- For genuinely long CPU work triggered by a request: queue it (`Channel<T>`) to a bounded worker pool in a `BackgroundService`, or run it out of process.
- Scanner `POOL001` (`await Task.Run(` in controller/endpoint/middleware/service called from requests). Severity Medium; do not escalate without evidence of load. `HighCpuController` in the source is the extreme: a 5 s CPU spin on a request thread (High - one request pins a core and a pool thread).

## Avoid using `Task.Run` for long-running work that blocks the thread
Source: `SRC/AsyncGuidance.md#avoid-using-taskrun-for-long-running-work-that-blocks-the-thread`
- `Task.Run(ProcessQueue)` where `ProcessQueue` loops over `BlockingCollection.GetConsumingEnumerable()` parks a pool thread for the life of the process. Use a dedicated thread (`new Thread { IsBackground = true }`), or - better in async code - a `Channel<T>` and `await foreach (var x in reader.ReadAllAsync(ct))` in a `BackgroundService`, which holds no thread while idle.
- `TaskCreationOptions.LongRunning` creates a dedicated thread, but **only until the first `await`** inside an async delegate; never use it with async code (`POOL004`). The source marks it as a scheduler hint, not a guarantee.
- Scanner `POOL005` (`Task.Run`/`StartNew` + `GetConsumingEnumerable`/`while(true)` with blocking calls).

## Synchronous I/O in async paths
Source: `SRC/AspNetCoreGuidance.md#avoid-using-synchronous-readwrite-overloads-on-httprequestbody-and-httpresponsebody`, `SRC/HttpClientGuidance.md`
- `File.ReadAllText`, `File.WriteAllText`, `StreamReader.ReadToEnd()`, `WebClient.DownloadString`, `HttpWebRequest.GetResponse`, `Thread.Sleep`, `DbContext.SaveChanges()`, ADO.NET `ExecuteReader()`/`ExecuteNonQuery()`/`ExecuteScalar()`, `Socket.Receive`, `HttpRequest.Form` (sync wrapper over `ReadFormAsync`) on request paths: each blocks a pool thread for the I/O duration.
- Only flag where an async alternative exists **and** the code is on a request/worker path with concurrency. Do not suggest async for: CPU-bound loops, in-memory `MemoryStream` operations, `Console` I/O, startup-time config reads, tiny local files in a CLI tool, or APIs without async counterparts. For file I/O, the async file APIs only help when the `FileStream` was opened with `useAsync: true`/`FileOptions.Asynchronous` (otherwise the "async" call is sync on a pool thread) - verify before recommending.
- Kestrel (3.0+) and IIS in-process disable synchronous body I/O by default (`AllowSynchronousIO = false`): the call throws `InvalidOperationException` instead of blocking. If the project re-enables it (`AllowSynchronousIO = true`, `IHttpBodyControlFeature.AllowSynchronousIO`), report starvation risk plus the config smell.
- Scanner: `IO001` file/stream/web, `IO002` `Thread.Sleep`, `IO003` ADO/EF sync, `IO004` request body/form sync.

## How these patterns hurt (use in "Runtime impact")
- Throughput: each blocked thread is capacity not serving other requests; sync-over-async consumes two.
- Latency: after the pool reaches its minimum worker count it adds threads at a slow, hill-climbing rate (on the order of one or two per second - verify with `dotnet-counters`), so a burst of blocking calls produces multi-second queue delays.
- Scalability: failure is non-linear; the service looks fine in test and falls over at a concurrency threshold, often with low CPU.
- Diagnostics to cite: `dotnet-counters` -> `System.Runtime` `ThreadPool Queue Length`, `ThreadPool Thread Count`; `dotnet-stack`; Microsoft's starvation walkthrough (link below).

## References
- Debug ThreadPool starvation: <https://learn.microsoft.com/dotnet/core/diagnostics/debug-threadpool-starvation>
- ASP.NET Core best practices (avoid blocking calls): <https://learn.microsoft.com/aspnet/core/fundamentals/best-practices>
- Cleary, async best practices (context deadlock): <https://learn.microsoft.com/archive/msdn-magazine/2013/march/async-await-best-practices-in-asynchronous-programming>
- ConfigureAwait FAQ: <https://devblogs.microsoft.com/dotnet/configureawait-faq/>
- CA1849 (call async methods when in an async method): <https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/ca1849>
- vs-threading analyzer VSTHRD002: <https://github.com/microsoft/vs-threading/blob/main/doc/analyzers/VSTHRD002.md>
