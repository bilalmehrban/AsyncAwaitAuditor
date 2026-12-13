# ASP.NET Core asynchronous lifecycle

Scanner rules: `LIFE002`-`LIFE006`, `FF004`. `SRC/` = `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`. Source: `SRC/AspNetCoreGuidance.md` (headings quoted below).

## Where async code runs: classify first
For every suspicious location decide which lifecycle it executes in; the same pattern has different severity in each.

| Lifecycle | Examples | Notes |
|---|---|---|
| **Request** | controller action, Minimal API handler, middleware `InvokeAsync`, endpoint/action/exception filter, SignalR hub method (hub instances are transient, per invocation), Razor Page handler, `IAuthorizationHandler`, model binders | `HttpContext` valid only until the returned `Task` completes; scoped services die with the request scope. |
| **Hosted/background** | `BackgroundService.ExecuteAsync`, `IHostedService.StartAsync/StopAsync`, `IHostedLifecycleService` | Singleton lifetime; no `HttpContext`; scopes must be created manually; unhandled exception stops the host by default (.NET 6+). `StartAsync` blocking delays app start. |
| **Startup** | `Program.cs`, `Startup`, DI factory delegates, `IConfigureOptions`, `IStartupFilter` | Blocking here is a one-time cost, usually Low unless it runs per-resolve. |
| **Library/ambient** | `Timer`, `ThreadPool`, `Task.Run`, event handlers, `IMemoryCache` eviction callbacks | Runs outside any request; capturing request state is a bug. |

## Rules from the source guidance (headings preserved)

**Avoid adding headers after the HttpResponse has started** - `SRC/AspNetCoreGuidance.md#avoid-adding-headers-after-the-httpresponse-has-started`
- The first body write flushes headers. `Response.Headers[...] = ...` after `await WriteAsync(...)`/after `await next()` (when downstream wrote) fails or is ignored. Guard with `Response.HasStarted` or set headers in `Response.OnStarting(...)`. Note the source's middleware sample uses the pre-release `(next, context)` parameter order; real signature is `(context, next)`. Scanner `LIFE004` (heuristic: header write textually after a response write or `next()`).

**Do not use the HttpContext after the request is complete** - `#do-not-use-the-httpcontext-after-the-request-is-complete`
- `HttpContext` is recycled when the request delegate's task completes (and the type may be pooled). `async void` actions complete immediately; any later `Response.WriteAsync` on a background continuation throws or corrupts another request. Source: `AsyncVoidController`. Fix: return `Task`.

**Do not capture the HttpContext in background threads** - `#do-not-capture-the-httpcontext-in-background-threads`
- Copy needed values (`Path`, `TraceIdentifier`, `User` claims you need) into locals before starting the background work (source `FireAndForget5`). Scanner `FF004`.

**Do not capture services injected into the controllers on background threads** - `#do-not-capture-services-injected-into-the-controllers-on-background-threads`
- A request-scoped `DbContext` (or any scoped service) captured by a `Task.Run` closure is disposed when the request ends -> `ObjectDisposedException`. Create a scope in the background work: `IServiceScopeFactory.CreateAsyncScope()`, or inject `IDbContextFactory<T>`. See `fire-and-forget.md`.

**Do not store IHttpContextAccessor.HttpContext in a field** - `#do-not-store-ihttpcontextaccessorhttpcontext-in-a-field`
- Read `accessor.HttpContext` at use time, null-check; storing it in a constructor/field captures `null` or a stale request. `IHttpContextAccessor` uses `AsyncLocal` internally: it returns `null` on a thread/flow without request context (background threads, after `ExecutionContext.SuppressFlow`). Scanner `LIFE003`.

**Do not access the HttpContext from multiple threads in parallel. It is not thread safe.** - `#do-not-access-the-httpcontext-from-multiple-threads-in-parallel-it-is-not-thread-safe`
- Parallel branches (`Task.WhenAll(SearchAsync(...), ...)`) that read `HttpContext.Request.Path` from inside each branch race. Copy values first (source scenario: three parallel search engines logging the path).

## Entry-point checklist

**Controllers / Razor Pages**
- Action returns `Task`/`Task<T>`/`ValueTask<T>`, never `async void`; contains no `.Result`/`.Wait()`; receives `CancellationToken`.
- Starts no background work that touches `this`, `HttpContext`, or scoped fields.
- `Request.Form` (sync) vs `ReadFormAsync`; sync `Request.Body` reads (see `async-http-and-database-io.md`).

**Minimal APIs / endpoint filters**
- Handler lambdas: `async` lambda returning `Task`/`IResult`; `static` lambdas avoid accidental captures; `CancellationToken` parameter binds to `RequestAborted`; endpoint filters `await next(ctx)` (forgetting to return/await `next` yields a missing response or lost exceptions).
- A handler lambda that is `async void` does not compile to a valid RequestDelegate signature - flag if present.

**Middleware**
- `InvokeAsync(HttpContext context)` must `await _next(context)` (not `return`-less calls, not `.Wait()`); code after `await _next` that writes the response must check `HasStarted`.
- Conventional middleware is a **singleton** constructed once: scoped dependencies must come via `InvokeAsync` parameters, not the constructor (captive dependency).
- Catch blocks that swallow `OperationCanceledException` on aborted requests hide cancellation (`cancellation-propagation.md`).

**Hosted services / `BackgroundService`** (`LIFE002`)
- `ExecuteAsync` should reach its first `await` quickly; `StartAsync` of other hosted services waits for the synchronous part of `ExecuteAsync` (host start is delayed by blocking code before the first yield; long sync init belongs behind `await Task.Yield()` or in `StartAsync` explicitly).
- Loop: `while (!stoppingToken.IsCancellationRequested)` with awaits that receive `stoppingToken`; `PeriodicTimer.WaitForNextTickAsync(stoppingToken)`; per-iteration `try/catch` so one failure does not stop the host; scoped work via a new scope per iteration.
- Unhandled exception from `ExecuteAsync` stops the host by default since .NET 6 (`HostOptions.BackgroundServiceExceptionBehavior`). Report a loop without a catch as Medium/High depending on whether the app tolerates host stop.
- `StopAsync`/shutdown: honor the token; default shutdown timeout is 30 s on .NET 6+ (verify target; configurable via `HostOptions.ShutdownTimeout`).

**SignalR hubs**
- Hub instances are transient per invocation: no fire-and-forget over `this`/`Clients`/`Context` after the method returns (use `IHubContext<T>` in singleton workers); `Clients.All.SendAsync(...)` must be awaited.

**Streaming responses and file transfer**
- Write with `await response.Body.WriteAsync(buffer, ct)`/`Response.WriteAsync`; use `PipeWriter`/`FileStreamResult`/`Results.Stream` instead of buffering whole payloads; propagate `RequestAborted` into the loop so a disconnect stops production; do not hold a `DbContext` open for the entire stream unless intended; use `await using` for streams and call `FlushAsync` where buffered (`async-resource-management.md`).
- Uploads: avoid `IFormFile.OpenReadStream().ReadToEnd()`-style sync copies and `ReadAllBytes` of large bodies (LOH); use streaming (`MultipartReader`), `CopyToAsync(dest, ct)`, size limits.

## DI lifetimes that decide async correctness
- Singleton capturing scoped (captive dependency): an async method on the singleton that uses the captured scoped service after the original scope ended fails. Verify with registrations (`get_di_registrations` or grep `AddScoped|AddSingleton|AddTransient|AddHostedService`; the scanner's `--di` lists them) and the constructor parameters of the *calling* type.
- Scoped service starting background work from a controller: fields die with the request.
- Typed `HttpClient` registered via `AddHttpClient<T>` is transient with pooled handlers: fine to await long after construction, but not to cache across handler-lifetime without care.
- `IOptionsSnapshot<T>` is scoped; `IOptionsMonitor<T>` is singleton-safe.
- Validate with `ValidateScopes`/`ValidateOnBuild` in Development (default on in Development for `WebApplication`).

## Detecting "work after the response completed"
Triggers: `async void` anywhere on the request path; `Task.Run`/`QueueUserWorkItem`/discarded tasks that reference `Response`, `Request`, `HttpContext`, `User`, `Session`, `TempData`, `ViewBag`; `Response.OnCompleted(async () => ...)` (callback is not awaited reliably - `OnCompleted` is for synchronous cleanup; use `OnStarting` for headers); `IActionResult` executors that start tasks. Use `find_callers`/`find_references` to confirm the object (request-scoped vs. singleton) before assigning severity.

## References
- ASP.NET Core best practices: <https://learn.microsoft.com/aspnet/core/fundamentals/best-practices>
- `HttpContext` guidance: <https://learn.microsoft.com/aspnet/core/fundamentals/http-context>
- Hosted services: <https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services>
- Middleware: <https://learn.microsoft.com/aspnet/core/fundamentals/middleware/write>
- Minimal API filters: <https://learn.microsoft.com/aspnet/core/fundamentals/minimal-apis/min-api-filters>
- SignalR hubs: <https://learn.microsoft.com/aspnet/core/signalr/hubs>
- Dependency injection lifetimes: <https://learn.microsoft.com/dotnet/core/extensions/dependency-injection#service-lifetimes>

## Constructors and AsyncLocal (scanner `LIFE005`, `LIFE006`)

- `LIFE005`: `.Result`, `.Wait()` or `GetAwaiter().GetResult()` inside a constructor. DI resolves the constructor on the request path, so this blocks a pool thread per resolution. Constructors cannot be `async`; confirm the call is not already-completed, then recommend an async factory (`static Task<T> CreateAsync`) or lazy async initialization. Source: `SRC/AsyncGuidance.md` section "Constructors".
- `LIFE006`: every `AsyncLocal<T>` declaration is a prompt to check that values are not leaked across unrelated operations and are not set outside async methods (the set is lost on return). Informational unless a leak or lost-set path is traced. Source: `SRC/AsyncGuidance.md` section "AsyncLocal<T>". See `concurrency-and-synchronization.md`.
