# Async resource management

Scanner rules: `RES001`-`RES004`, `ASY008`. `SRC/` = `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`.

## `await using` vs. `using` (`RES001`)
- `IAsyncDisposable` types: `DbContext` (and its transactions: `IDbContextTransaction`), `DbConnection`/`SqlConnection`, `Utf8JsonWriter`, `StreamWriter`/`StreamReader`/`BinaryWriter`/`FileStream`/`NetworkStream`/`GZipStream`/`CryptoStream` (on supported runtimes), `ServiceProvider`/`AsyncServiceScope`, `IAsyncEnumerator<T>`, Azure SDK clients that implement it.
- `using (var tx = await db.Database.BeginTransactionAsync(ct))` compiles and calls the **sync** `Dispose()`, which can do blocking I/O (rollback). Use `await using`.
- Flag only when the type is *known* to implement `IAsyncDisposable` (check with `get_symbol_detail`/`get_type_hierarchy`); a `using` on an `IDisposable`-only type is correct.
- Severity: Low (starvation only under load, only if the dispose path performs I/O), Medium for transactions/connections on hot paths.
- Scope creation: prefer `await using var scope = provider.CreateAsyncScope();` (.NET 6+) in background code that resolves `IAsyncDisposable` services; `CreateScope()` + `using` disposes them synchronously.

## Flush before dispose (source scenario)
Source: `SRC/AsyncGuidance.md#always-call-flushasync-on-streamwriters-or-streams-before-calling-dispose`
- `using (var w = new StreamWriter(context.Response.Body)) { await w.WriteAsync("..."); }` - the implicit `Dispose()` flushes **synchronously** into the response stream. On servers with sync I/O disabled (default since ASP.NET Core 3.0) this throws; where enabled, it blocks.
- Fix: `await using var w = new StreamWriter(...)` (flushes asynchronously in `DisposeAsync`) or call `await w.FlushAsync()` before the sync `Dispose`.
- Only an issue when the underlying stream does real I/O (network/file), not for `MemoryStream`.
- Scanner `RES002`.

## Implementing `IAsyncDisposable` correctly (`RES003`)
Correct shape (sealed class, no finalizer):
```csharp
public sealed class Connection : IAsyncDisposable {
    private readonly Stream _stream;
    private bool _disposed;

    public async ValueTask DisposeAsync() {
        if (_disposed) {
            return;
        }
        _disposed = true;
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}
```
Non-sealed types follow the `DisposeAsyncCore()` + `Dispose(bool)` pattern from the Microsoft docs and call `GC.SuppressFinalize(this)`.

Defects:
- `async void DisposeAsync()` or `Task DisposeAsync()` (the interface requires `ValueTask`; `async void` crashes the process on failure and cannot be awaited). Scanner `RES003`.
- A type implements both `IDisposable` and `IAsyncDisposable` but `Dispose()` does blocking sync-over-async (`DisposeAsync().AsTask().Wait()`): High on request paths.
- `DisposeAsync` that calls sync `Dispose()` on members that have `DisposeAsync` (loses async flush).
- Not idempotent (second call throws or double-releases).
- Swallowing exceptions in `DisposeAsync` so resource leaks are hidden / or throwing from `DisposeAsync` during exception unwinding masking the original.
- Disposable fields never disposed because the owner implements only `IDisposable` and cannot call async disposal; DI container then calls the right one only if the registration implements it - check the registered lifetime.
- Type registered in DI as singleton but implementing only `IDisposable` while holding `IAsyncDisposable` members.

## Resource disposed before the async work completes (`ASY008`)
```csharp
public Task<string> ReadAsync() {          // not async
    using var reader = new StreamReader(_stream);
    return reader.ReadToEndAsync();        // reader disposed before this completes
}
```
Same class: returning `Task` from inside `try/catch` (exceptions skip the catch), `lock`, or code that sets `AsyncLocal`. Fix: `async` + `await` inside the scope. High - produces `ObjectDisposedException` or truncated reads/writes at random.
Also: returning a `Stream` that depends on a disposed `HttpClient`/`HttpResponseMessage`/`DbContext`/scope - e.g. `using var response = await client.GetAsync(url); return await response.Content.ReadAsStreamAsync();` closes the response when the method returns (for buffered content the data is already read; for `ResponseHeadersRead` it is a defect). Verify the completion option.
Source parallels: `HttpClientController`/`CancelAsyncOperationController` return `ReadAsStreamAsync()` from inside `using` blocks of the client; confirm what actually owns the connection before reporting.

## Impersonation (source scenario)
Source: `SRC/AsyncGuidance.md#windowsidentityrunimpersonated`
- `WindowsIdentity.RunImpersonated(token, ctx => { task = QueryAsync(); }); return await task;` - the async work escapes the impersonation scope. `RunImpersonated(..., () => QueryAsync().Result)` blocks. Use the `Func<Task<T>>` overload / `RunImpersonatedAsync` (.NET 5+) and await the result. Windows-only; Low frequency, High impact when it appears.

## HttpClient lifetime
- `new HttpClient()` per call leaks sockets (TIME_WAIT exhaustion) and ignores DNS changes when held forever. Use `IHttpClientFactory` (typed/named clients) or a long-lived `SocketsHttpHandler` with `PooledConnectionLifetime`. Source scenarios `httpclient-1/2/3` (worse/bad/good); `using (new HttpClient())` is the "bad" variant. Scanner `IO005`; see `async-http-and-database-io.md`.

## Streams
- Sync `Read/Write/CopyTo` on request/response bodies (see `blocking-and-thread-pool-starvation.md`), `Stream.Flush()` vs `FlushAsync()`, `File.OpenRead` for async work without `FileOptions.Asynchronous`/`useAsync: true` (the async call then runs synchronous I/O on a pool thread).
- Do not recommend async for in-memory streams or when `Stream` is a `MemoryStream` (async overloads complete synchronously; no gain, minor overhead).

## Undisposed timers (source scenario `EmphemeralOperationController`, `timer-1`/`timer-2`)
Source: `SRC/Scenarios/Services/EphemeralOperation.cs`
- An object that creates a `System.Threading.Timer` whose callback closes over `this` forms a cycle rooted by the timer queue (timer -> state/closure -> object -> timer). Without `Dispose()` the GC never collects it: one leaked object per request. The source's fix variant passes a `WeakReference<T>` as timer state and uses a `static` callback. Primary fix: dispose the owner (`using`) or own the timer in a singleton/`BackgroundService`.
- Report `new Timer(...)`/`new EphemeralThing()` created per request and never disposed as Medium (High if per-request on a hot path). `Timer` callbacks that are `async void` are `ASY007`.

## Cancellation source lifetime
Covered in `cancellation-propagation.md` (`CAN003`): dispose timeout/linked CTS; do not dispose a CTS while a registered callback may still run.

## References
- Implement a `DisposeAsync` method: <https://learn.microsoft.com/dotnet/standard/garbage-collection/implementing-disposeasync>
- Cleanup of unmanaged resources / `await using`: <https://learn.microsoft.com/dotnet/standard/garbage-collection/using-objects>
- `CreateAsyncScope`: <https://learn.microsoft.com/dotnet/api/microsoft.extensions.dependencyinjection.serviceproviderserviceextensions.createasyncscope>
- HttpClient guidelines: <https://learn.microsoft.com/dotnet/fundamentals/networking/http/httpclient-guidelines>
- `WindowsIdentity.RunImpersonatedAsync`: <https://learn.microsoft.com/dotnet/api/system.security.principal.windowsidentity.runimpersonatedasync>

## Impersonation (scanner `RES004`)

`WindowsIdentity.RunImpersonated(token, async () => ...)` impersonates the current thread. The impersonation ends when the delegate returns its first `Task`, so work after the first `await` can run unimpersonated on another thread. Use the `RunImpersonatedAsync` overload (platform-specific; confirm availability for the target framework). Windows-only; skip on non-Windows targets. Source: `SRC/AsyncGuidance.md` section "WindowsIdentity.RunImpersonated".
