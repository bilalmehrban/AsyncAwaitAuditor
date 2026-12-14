# Async/await anti-patterns

Scanner rules: `ASY001`-`ASY009`. Source base: `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/` (abbreviated `SRC/`). Examples are condensed reconstructions, not verbatim copies (see `source-repository-overview.md`).

## Asynchrony is viral
Source: `SRC/AsyncGuidance.md#asynchrony-is-viral`
- Once a method is async, callers should be async; a half-async stack keeps a thread blocked and wins nothing.
- Bad: `public int Do() => CallAsync().Result + 1;` Good: `public async Task<int> DoAsync() => await CallAsync() + 1;`
- Auditor note: "viral" is about *call chains that perform I/O*. Do not push `async` through CPU-bound or already-completed-synchronously code (`ASY002`, `ASY003`).

## Async void
Source: `SRC/AsyncGuidance.md#async-void`, `SRC/AspNetCoreGuidance.md#do-not-use-the-httpcontext-after-the-request-is-complete`
- Exceptions from `async void` are raised on the `SynchronizationContext` or, absent one, on the thread pool, and **terminate the process** (unhandled exception). The caller cannot await or observe it.
- Legitimate: UI/event handlers whose delegate type is `void` (`EventHandler`, `RoutedEventHandler`, `Click` handlers) - keep the body in a `try/catch`.
- In ASP.NET Core a controller action or middleware that is `async void` completes the request before the work does; later `Response` access touches a recycled `HttpContext`.
- Bad: `[HttpPost] public async void Post() { await Work(); }`
- Good: return `Task`. If the work must outlive the request, use a queue (see `fire-and-forget.md`), not `Task.Run`.
- Severity: Critical if on a request/background path with a throwing body (process crash); Low/Info for a guarded event handler.

## Implicit async void delegates (async lambda passed to `Action`)
Source: `SRC/AsyncGuidance.md#implicit-async-void-delegates`
- `ThreadPool.QueueUserWorkItem(async s => ...)`, `list.ForEach(async x => ...)`, `new Timer(async _ => ...)`, `Parallel.ForEach(src, async x => ...)`, `observable.Subscribe(async x => ...)` all bind to `Action`-shaped delegates; the compiler silently produces `async void`.
- Fix: use an API that accepts `Func<Task>` (`Parallel.ForEachAsync`, `Task.Run(Func<Task>)`, an overload on your own queue) or wrap with a `try/catch` that logs.
- Library design: offer both `Action` and `Func<Task>` overloads (the source's `BackgroundQueue.FireAndForget` example).
- Scanner: `ASY007`.

## Missing await / unawaited tasks
- A statement that calls a `Task`-returning method and drops the result: exceptions are lost, ordering is lost, and in a scoped service the operation can race the disposal of its scope.
- The compiler warns CS4014 only inside `async` methods and only for direct statement calls; in non-async methods nothing warns. Run the build with warnings visible before trusting the scanner.
- Not a defect: `_ = Task.Run(...)` in `Main`/startup code for a deliberate process-lifetime job that handles its own exceptions (still note under `fire-and-forget.md`).
- Scanner: `ASY004` (bare `...Async(...)` statement), `FF001`/`FF002` (explicit discards), `FF003` (raw `ThreadPool`/`Thread`/`StartNew` background starts; same fire-and-forget family, see `fire-and-forget.md`).

## Async methods that perform no async work
- `async` method without `await` compiles to a state machine, runs synchronously, and reports CS1998. Severity Low; becomes Medium when it hides blocking work behind an async signature ("async over sync"), because callers expect non-blocking behavior.
- Fix choices (smallest first): remove `async` and return `Task.CompletedTask`/`Task.FromResult`; or, if the work is CPU-bound, keep a sync signature and let the caller decide about `Task.Run` (never inside a request handler for throughput reasons - see `blocking-and-thread-pool-starvation.md`).
- Scanner: `ASY002`.

## Unnecessary state machines vs. incorrectly returned tasks
Source: `SRC/AsyncGuidance.md#prefer-asyncawait-over-directly-returning-task` (the source prefers `async/await`; the auditor is scope-sensitive).

| Situation | Verdict |
|---|---|
| `Task<T> Foo() => inner.FooAsync();` - a pure pass-through, no `using`/`try`/`lock`/`await`-dependent state, no argument validation that should be async-normalized | Fine. Eliding is a legitimate micro-optimization. Do not report, or report Informational at most. |
| `async Task<T> Foo() { return await inner.FooAsync(); }` as the *only* statement in a hot, deep call chain | Informational (unnecessary state machine). Do not recommend churn in cold code. |
| `Task<T> Foo() { using var x = ...; return x.FooAsync(); }` | **Defect** (`ASY008`): `x` is disposed when the method returns, before the task completes. Same for `try/catch/finally`, `lock`, `CancellationTokenSource` scopes, and `AsyncLocal` writes. High. |
| Pass-through that throws synchronously (argument validation) before returning the task | Behavior difference: sync throw instead of faulted task. Medium/Low depending on callers. |

Fix for `ASY008`: make the method `async` and `await` inside the scope.

## `Task<Task<T>>` and nested tasks
- Cause: `Task.Factory.StartNew(async () => ...)` returns `Task<Task>`; awaiting once leaves the inner task unobserved. Also `Task.Run(async ...)` is fine (it unwraps).
- Fix: `Task.Run(async () => ...)`, or `await await`/`.Unwrap()` if `StartNew` options are needed. Scanner: `ASY005`.

## Prefer `await` over `ContinueWith`
Source: `SRC/AsyncGuidance.md#prefer-await-over-continuewith`
- `ContinueWith` defaults to `TaskScheduler.Current` (not `Default`), does not capture `SynchronizationContext` the way `await` does, wraps exceptions in `AggregateException`, and `task.Result` inside the continuation blocks if the antecedent faulted differently than expected.
- Not a defect when used for deliberate scheduling (`TaskContinuationOptions.OnlyOnFaulted` observers, `ExecuteSynchronously` in low-level code). Report Low; Medium when it passes no scheduler in code that may run under a non-default scheduler. Scanner: `ASY006`.

## `TaskCompletionSource<T>` without `RunContinuationsAsynchronously`
Source: `SRC/AsyncGuidance.md#always-create-taskcompletionsourcet-with-taskcreationoptionsruncontinuationsasynchronously`
- By default awaiters resume **inline on the thread that calls `SetResult`**. That can run arbitrary caller code inside your lock, your I/O callback, or your dispatcher loop -> deadlocks, starvation, state corruption.
- Fix: `new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously)`.
- Pitfall: `TaskContinuationOptions.RunContinuationsAsynchronously` is a different enum; passing it to the TCS constructor compiles to the wrong flag (analyzer CA2247 flags this).
- Scanner: `ASY009`. Severity: Medium by default; High if `SetResult` is called while a lock is held or from an I/O completion loop.

## Constructors
Source: `SRC/AsyncGuidance.md#constructors`
- A constructor cannot await. `ctor() { _conn = factory.ConnectAsync().Result; }` is sync-over-async during DI resolution (blocks the request thread, can starve the pool).
- Fix: static async factory (`public static async Task<Service> CreateAsync(...)`), lazy `AsyncLazy`, or an `IHostedService`/`IAsyncInitializer` that initializes before use. With DI, register the factory result: `services.AddSingleton(sp => ...)` still blocks - prefer a hosted initializer. Severity depends on the target framework: a singleton factory that blocks with `.Result` on async code that then resolves another service deadlocked on the container lock in a repro on `netcoreapp3.1` (DI 3.1.32) and completed on `net8.0` and `net10.0` (not tested on 5.0/6.0). Call it a deadlock only on old DI; elsewhere report blocking/starvation and say which TFM you checked.
- Scanner: `BLK00x` inside constructor; report under this heading.

## Incorrect exception propagation / handling around async
Check manually (no reliable regex):
1. `try { return CallAsync(); } catch { ... }` in a non-async method: the `catch` never sees the fault.
2. `catch (Exception) { }` around `await` that swallows `OperationCanceledException` (see `cancellation-propagation.md`).
3. `throw ex;` instead of `throw;` loses the stack.
4. `Task.WhenAll` surfaces only the first exception on `await`; inspect `task.Exception.InnerExceptions` when all failures matter.
5. `.Result`/`.Wait()` wrap in `AggregateException`; `GetAwaiter().GetResult()` does not - callers' `catch (AggregateException)` behavior changes when "fixing" one into the other.
6. Exceptions in fire-and-forget tasks are unobserved (`fire-and-forget.md`).

## References
- <https://learn.microsoft.com/dotnet/csharp/asynchronous-programming/>
- <https://learn.microsoft.com/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap>
- <https://learn.microsoft.com/archive/msdn-magazine/2013/march/async-await-best-practices-in-asynchronous-programming>
- <https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/ca2247>
- <https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/cs4014>
- <https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/async-await-errors> (CS1998)
