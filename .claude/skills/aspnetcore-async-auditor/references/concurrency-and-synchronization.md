# Concurrency and synchronization

Scanner rules: `CON003`-`CON008`. `SRC/` = `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`.

## Locks and async

| Pattern | Reality | Verdict |
|---|---|---|
| `lock (_gate) { await X(); }` | **Compile error CS1996** - the language forbids `await` inside `lock`. | Not a runtime bug; if you see it in review the code does not build. |
| `lock (_gate) { X().Wait(); }` / `.Result` / `GetAwaiter().GetResult()` | Compiles. Holds the lock while blocking a pool thread on async work; every other waiter blocks too. Deadlock if the awaited continuation needs the same lock. | **High** (`CON004`). |
| `lock (_gate) { _ = X(); }` (task started under lock, completes outside) | The lock does not protect the async part; false sense of safety. | Medium/High. |
| `Monitor.Enter(o); await X(); Monitor.Exit(o);` | `Monitor` is thread-affine; after the `await` you may be on a different thread -> `SynchronizationLockException` or a permanently held lock. | **High** (`CON005`). |
| `Mutex`, `ReaderWriterLockSlim`, `Thread`-affine primitives across `await` | Same thread-affinity problem. | High. |
| Slow I/O performed inside a *synchronous* `lock` | Serializes the callers, blocks pool threads while waiting. | Medium; refactor to async primitive. |

Async-compatible mutual exclusion: `SemaphoreSlim(1, 1)`; `Channel<T>` (serialize through one consumer - preferred for state machines/aggregators); `System.Threading.Lock` (.NET 9) is a *synchronous* lock, still no `await` inside.

## `SemaphoreSlim` misuse (`CON003`)
Correct template:
```csharp
await _gate.WaitAsync(cancellationToken);   // outside the try: if the wait is cancelled, we do not hold the semaphore
try {
    await DoWorkAsync(cancellationToken);
} finally {
    _gate.Release();
}
```
Defects:
- `Release()` not in `finally` (any exception permanently reduces capacity -> eventual deadlock for waiters). High.
- `WaitAsync(ct)` **inside** the `try` whose `finally` releases: a cancelled wait releases a permit it never acquired -> `SemaphoreFullException` or silently raised capacity. Medium/High.
- Sync `Wait()` in an async method (blocks; starvation). Medium/High on request paths.
- No token on `WaitAsync` in a request path: waiters pile up after client disconnect.
- Semaphore created per call (`new SemaphoreSlim(1)` as a local/field of a transient/scoped service) - protects nothing. Registered scoped/transient service holding the gate as an instance field has the same flaw; the gate must be shared (static or singleton).
- Disposing a semaphore while waiters exist.
- Using a semaphore where the correct tool is atomic (`Interlocked`) or concurrent (`ConcurrentDictionary`).

## Shared mutable state and races (`CON007`)
Signals: `static` non-readonly fields, `static Dictionary<,>`/`List<>`/`HashSet<>`/`Queue<>` mutated from request code; singleton services with instance fields written per request (`_current`, `_lastResult`); `Parallel.For` writing to a plain collection; lazy init via `if (_x == null) _x = ...` without `Lazy<T>`/`Interlocked`; `+=`/`++` on shared ints across tasks.
Verify before reporting: is the type registered singleton (`AddSingleton`/static) or shared across tasks? Scoped/transient instance fields touched by one request thread at a time are fine. Read-only after startup is fine.
Fixes: immutable snapshots + atomic swap (`Volatile.Write`/`Interlocked.Exchange`), `ConcurrentDictionary`, `Interlocked`, `Lazy<T>(LazyThreadSafetyMode.ExecutionAndPublication)`, `Channel<T>` serialization, per-request state instead of shared fields.

## Concurrent collections: common misuse
- **Check-then-act** (`if (!d.ContainsKey(k)) d[k] = v;`) is racy even on `ConcurrentDictionary`; use `TryAdd`/`GetOrAdd`/`AddOrUpdate`.
- **`GetOrAdd(key, factory)`** may run `factory` multiple times concurrently and publishes only one value; side-effecting or expensive factories must be wrapped (`Lazy<T>`), as the source recommends.
- **Async values** (source: *ConcurrentDictionary.GetOrAdd* scenario, `SRC/AsyncGuidance.md#concurrentdictionarygetoradd`): `GetOrAdd(k, _ => LoadAsync(k).Result)` blocks (BLK001). Caching `Task<T>` removes the block, but (a) the factory may still run more than once, (b) a **faulted or cancelled** task stays cached forever, (c) the cache has no expiry (unbounded growth - the source's own `MemoryLeakController` shows the leak). Prefer `IMemoryCache.GetOrCreateAsync`/`HybridCache` (.NET 9, stampede-protected), or `AsyncLazy`/`Lazy<Task<T>>` with removal on fault and a bounded/expiring store.
- Enumerating a `ConcurrentDictionary` is safe but not a snapshot; `Count`/`IsEmpty` are O(n)/locking in some members.
- `ConcurrentBag<T>` is rarely the right choice; `ConcurrentQueue<T>`/`Channel<T>` are.
- `Dictionary` read concurrently with a writer: undefined behavior (can loop forever on older runtimes).

## `AsyncLocal<T>` hazards
Source: `SRC/AsyncGuidance.md#asynclocalt`
- The execution context (and every `AsyncLocal` in it) flows implicitly into `Task.Run`, `Timer`, `ThreadPool.QueueUserWorkItem`, `CancellationToken.Register`, `FileSystemWatcher`, `SocketAsyncEventArgs`. Values are copy-on-write: setting `Current = null` after capture does **not** clear what was already captured.
- Do **not** store disposable objects in an `AsyncLocal` (captured copies observe the disposed instance -> `ObjectDisposedException`); do **not** store non-thread-safe objects (code on any thread may read them concurrently; use thread-safe types).
- Memory leak pattern: a long-lived registration (`cts.Token.Register` in a cache) captures the execution context and pins everything in the async locals; use `UnsafeRegister` (does not capture the context) or clear values with a `StrongBox<T>` wrapper (source: the 10,000 `ChunkyObject` example; the source reports ~650 MB before/after GC vs. ~10 MB after the fix on its machine - treat figures as illustrative).
- Do not set an `AsyncLocal` in a non-async method expecting the value to stay scoped: changes leak to the caller; async methods restore the context on exit.
- Report as Medium (leak/crash) only when a concrete lifetime mismatch exists; otherwise Informational.

## `HttpContext` and `DbContext` are not thread-safe
- Concurrent use of `HttpContext` from `Task.WhenAll` branches or background threads: corruption/undefined behavior (`aspnetcore-lifecycle.md`).
- `DbContext`: one operation at a time per instance (`task-coordination.md`). Singleton/static `DbContext` fields in a request-driven app are a High-severity race.

## Deadlocks to look for beyond `.Result`
- Two locks acquired in different orders; `lock` + blocking wait on a task that needs the lock; `SemaphoreSlim(1)` re-entered by the same logical flow (not re-entrant: a method holding the gate calls another method that waits on the same gate -> self-deadlock); `TaskCompletionSource` completed while holding a lock with inline continuations (default `TCS` runs continuations synchronously - `RunContinuationsAsynchronously` fixes).
- A `BackgroundService` that awaits something only another hosted service starts later (startup ordering deadlock).

## References
- `lock` statement: <https://learn.microsoft.com/dotnet/csharp/language-reference/statements/lock>
- `SemaphoreSlim`: <https://learn.microsoft.com/dotnet/api/system.threading.semaphoreslim>
- Thread-safe collections: <https://learn.microsoft.com/dotnet/standard/collections/thread-safe/>
- `AsyncLocal<T>`: <https://learn.microsoft.com/dotnet/api/system.threading.asynclocal-1>
- `ExecutionContext`: <https://learn.microsoft.com/dotnet/api/system.threading.executioncontext>
- EF Core threading: <https://learn.microsoft.com/ef/core/dbcontext-configuration/#avoiding-dbcontext-threading-issues>
- `IMemoryCache` / `HybridCache`: <https://learn.microsoft.com/aspnet/core/performance/caching/hybrid>
