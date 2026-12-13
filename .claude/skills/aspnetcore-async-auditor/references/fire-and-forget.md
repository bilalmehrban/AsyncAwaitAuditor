# Fire-and-forget operations

Scanner rules: `FF001`-`FF004`, `ASY001`, `ASY004`, `ASY007`, `LIFE002`. `SRC/` = `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`.

## What goes wrong
1. **Lost exceptions.** A dropped `Task` that faults is *unobserved*. Since .NET 4.5 that does not crash the process by default; the exception is raised later via `TaskScheduler.UnobservedTaskException` when the task is garbage-collected - nondeterministic and usually never logged. `async void` and implicit `async void` delegates, in contrast, crash the process.
2. **Lifetime escape.** The work outlives the HTTP request: `HttpContext` is recycled, request-scoped services (`DbContext`, `IOptionsSnapshot`, scoped loggers/user context) are disposed when the request scope ends.
3. **Lost work at shutdown.** Untracked tasks are abandoned (or killed) when the host stops; there is no drain, retry or persistence.
4. **Unbounded concurrency.** A burst of requests creates an unbounded number of background tasks (memory, DB connections, pool pressure).

## Source scenarios (name -> verdict)
Source: `SRC/AspNetCoreGuidance.md#do-not-capture-the-httpcontext-in-background-threads`, `#do-not-capture-services-injected-into-the-controllers-on-background-threads`, `SRC/Scenarios/Controllers/FireAndForgetController.cs`

| Source variant | Pattern | Verdict |
|---|---|---|
| `FireAndForget1` | `ThreadPool.QueueUserWorkItem(async state => ...)` capturing the action's `DbContext` | Worst: implicit `async void` (process crash) + disposed scoped service. Critical when body can throw. |
| `FireAndForget2` | `Task.Run(async () => ...)` capturing the `DbContext` | `ObjectDisposedException` becomes unobserved; data silently not written. High. |
| `FireAndForget3` | `Task.Run` + `IServiceScopeFactory.CreateScope()` inside + `try/catch` + logging | Correct *shape* for lifetime and exceptions; still untracked at shutdown, unbounded, no retry. Medium/Low (acceptable for best-effort work). |
| `FireAndForget4` | As 3 but reads `HttpContext` (via `IHttpContextAccessor` in the new scope) after the request | Broken: no `HttpContext` after completion. High. |
| `FireAndForget5` | As 3 but copies `HttpContext.TraceIdentifier` first | The correct way to carry request data: copy plain values before starting. |
| Async void controller | `public async void BackgroundOperationAsync()` called from an action | Critical. Source's "good" version `Task.Run(BackgroundOperationAsync)` is only a partial fix (see deviations). |
| Timer callbacks | `new Timer(async state => await client.GetAsync(...))` | `async void`; blocking version `...GetResult()` starves the pool; `_ = DoAsync()` loses exceptions unless wrapped; prefer `PeriodicTimer` in a `BackgroundService`. |

## Differentiating intentional from unsafe fire-and-forget

| Question | Unsafe if... | Acceptable if... |
|---|---|---|
| Who observes failure? | nobody | the task body wraps everything in `try/catch` and logs (and metrics) |
| What does it capture? | `HttpContext`, request-scoped services, controller `this` | only immutable values copied before starting, plus `IServiceScopeFactory`/`IDbContextFactory<T>`/singletons |
| Does it need to finish? | yes (payment, email, audit) but runs on an untracked task | best-effort (cache warm, telemetry ping) |
| Concurrency bound? | request-driven, unbounded | bounded queue/semaphore |
| Where does it start? | in a request path | in `Program.cs`, a `BackgroundService`, or an app-lifetime component |
| Shutdown? | abandoned | linked to `IHostApplicationLifetime.ApplicationStopping` / stoppingToken and drained |

## Recommended alternatives (smallest sufficient first)
1. **Just await it.** If the caller can afford the latency, do `await`. Many "fire-and-forget" tasks exist from habit.
2. **In-process queue + `BackgroundService`** (default recommendation): bounded `Channel<T>`, producer enqueues a *data* work item (not a delegate over request state), consumer creates a scope per item.
3. **Durable queue / job system** (Azure Service Bus/Storage Queues, Hangfire, Quartz, outbox pattern) when work must survive restarts, be retried, or be idempotently processed.
4. **Deliberate untracked task**: allowed only with copy-before-start, own scope, full `try/catch`, cancellation token tied to the host lifetime, and a comment explaining why loss at shutdown is acceptable.

Pattern for (2), condensed:

```csharp
public sealed class WorkQueue(int capacity) {
    private readonly Channel<WorkItem> _channel = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait });
    public ValueTask EnqueueAsync(WorkItem item, CancellationToken ct) => _channel.Writer.WriteAsync(item, ct);
    public IAsyncEnumerable<WorkItem> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public sealed class WorkWorker(WorkQueue queue, IServiceScopeFactory scopes, ILogger<WorkWorker> log) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        await foreach (var item in queue.ReadAllAsync(stoppingToken)) {
            try {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IWorkHandler>().HandleAsync(item, stoppingToken);
            } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                break;
            } catch (Exception ex) {
                log.LogError(ex, "Work item {Id} failed", item.Id);
            }
        }
    }
}
```

Trade-offs to state in findings: in-memory queue loses items on crash (use a durable queue if that matters); a bounded channel applies back-pressure to the HTTP request (`Wait`) or sheds load (`DropWrite` + 429) - pick deliberately; `BackgroundService` exceptions escaping `ExecuteAsync` stop the host by default since .NET 6 (`BackgroundServiceExceptionBehavior`), which is why the per-item `catch` is there.

## Unobserved exception facts to cite carefully
- Default since .NET Framework 4.5 / .NET Core: unobserved task exceptions do not terminate the process (`ThrowUnobservedTaskExceptions` legacy switch off).
- `TaskScheduler.UnobservedTaskException` fires on finalization of the faulted task; do not describe it as immediate.
- `async void` exceptions are rethrown on the captured `SynchronizationContext`, or on the thread pool if none: process crash.
- Verify the project has not set the legacy `<ThrowUnobservedTaskExceptions enabled="true"/>` runtime setting before claiming either behavior.

## Tracing checklist for every fire-and-forget candidate
1. Is the task started in a request path, a hosted service, or startup? (lifecycle decides severity)
2. Does the closure/lambda capture: `HttpContext`, `Request`/`Response`, controller fields, scoped services, a `DbContext`, an injected `ILogger<T>` (safe), an `IHttpClientFactory` (safe), a `CancellationToken` from `RequestAborted` (**cancels when the client disconnects - background work silently aborts**)?
3. Where does the exception go? Is there a `try/catch` inside the started delegate, not around the `Task.Run` call (the latter catches nothing)?
4. What DI lifetime owns the type containing the call (`AddScoped` service started from controller -> its fields die with the request)?
5. Is there any shutdown linkage (`stoppingToken`, `ApplicationStopping`)?

## References
- Hosted services / `BackgroundService`: <https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services>
- Channels: <https://learn.microsoft.com/dotnet/core/extensions/channels>
- Unobserved exceptions: <https://learn.microsoft.com/dotnet/api/system.threading.tasks.taskscheduler.unobservedtaskexception>
- BackgroundService exception behavior (.NET 6): <https://learn.microsoft.com/dotnet/core/compatibility/core-libraries/6.0/hosting-exception-handling>
- Best practices (background capture rules): <https://learn.microsoft.com/aspnet/core/fundamentals/best-practices>
- VSTHRD110 (observe result of async calls): <https://github.com/microsoft/vs-threading/blob/main/doc/analyzers/VSTHRD110.md>
