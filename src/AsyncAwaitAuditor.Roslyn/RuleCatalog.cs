using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Roslyn;

public sealed record RuleInfo(string Id, string Title, Severity Severity, string Recommendation);

public static class RuleCatalog
{
    public static RuleInfo BlockingResult { get; } = new(RuleIds.BlockingResult, "Blocking task result", Severity.High, "Make the caller async and await the task.");

    public static RuleInfo BlockingWait { get; } = new(RuleIds.BlockingWait, "Blocking task wait", Severity.High, "Make the caller async and await the task (Task.WhenAll/WhenAny for several).");

    public static RuleInfo SyncOverAsyncUnwrap { get; } = new(RuleIds.SyncOverAsyncUnwrap, "Sync-over-async unwrap", Severity.High, "Make the caller async and await the task.");

    public static RuleInfo DiscardedTask { get; } = new(RuleIds.DiscardedTask, "Discarded task", Severity.High, "Await the task, return it, or store it and observe it.");

    public static RuleInfo AsyncVoid { get; } = new(RuleIds.AsyncVoid, "Async void outside event boundary", Severity.High, "Return Task instead of void so callers can await and observe exceptions.");

    public static RuleInfo FireAndForget { get; } = new(RuleIds.FireAndForget, "Fire-and-forget without exception/lifetime policy", Severity.High, "Await the work, or hand it to a supervised background queue/hosted service that logs failures and honours shutdown.");

    public static RuleInfo AggregateNotObserved { get; } = new(RuleIds.AggregateNotObserved, "Task aggregate not observed", Severity.High, "Await the WhenAll/WhenAny result.");

    public static RuleInfo AsyncLambdaVoidDelegate { get; } = new(RuleIds.AsyncLambdaVoidDelegate, "Async lambda bound to void delegate", Severity.High, "Use an API that takes Func<Task> (for example Task.Run), or wrap the body in a try/catch and log, so failures cannot crash the process.");

    public static RuleInfo SyncBodyAccess { get; } = new(RuleIds.SyncBodyAccess, "Synchronous request body access", Severity.High, "Read the body asynchronously (ReadToEndAsync, DeserializeAsync) or let model binding read it.");

    public static RuleInfo HttpClientMisuse { get; } = new(RuleIds.HttpClientMisuse, "HttpClient created per call", Severity.Medium, "Use IHttpClientFactory (or one shared/static HttpClient) instead of creating a client per call.");

    public static RuleInfo SyncIo { get; } = new(RuleIds.SyncIo, "Synchronous I/O over a network stream", Severity.Medium, "Use the asynchronous read/deserialize APIs (for example JsonSerializer.DeserializeAsync) over the stream.");

    public static RuleInfo MissingCancellationForwarding { get; } = new(RuleIds.MissingCancellationForwarding, "Missing cancellation forwarding", Severity.Medium, "Pass the available CancellationToken to the downstream call.");

    public static RuleInfo RequestCancellationDropped { get; } = new(RuleIds.RequestCancellationDropped, "Request cancellation dropped", Severity.High, "Accept a CancellationToken parameter on the action (model-bound to RequestAborted) and pass it to the downstream call.");

    public static RuleInfo CancellationTokenReplaced { get; } = new(RuleIds.CancellationTokenReplaced, "Cancellation token replaced or reset", Severity.Medium, "Forward the in-scope CancellationToken instead of None/default.");

    public static RuleInfo TaskCompletionSourceInline { get; } = new(RuleIds.TaskCompletionSourceInline, "TaskCompletionSource without RunContinuationsAsynchronously", Severity.Medium, "Pass TaskCreationOptions.RunContinuationsAsynchronously so continuations do not run inline on the completing thread.");

    public static RuleInfo CancellationSourceLeak { get; } = new(RuleIds.CancellationSourceLeak, "CancellationTokenSource or delay timer not released", Severity.Medium, "Dispose the CancellationTokenSource (using), and cancel the Task.Delay timer with a token when it loses a WhenAny race.");

    public static RuleInfo DetachedScopedCapture { get; } = new(RuleIds.DetachedScopedCapture, "Detached work captures scoped dependency", Severity.High, "Create a new DI scope inside the background work (IServiceScopeFactory) instead of capturing the request-scoped instance.");

    public static RuleInfo OperationOutlivesResource { get; } = new(RuleIds.OperationOutlivesResource, "Operation outlives resource scope", Severity.High, "Make the method async and await the operation inside the using, or transfer ownership of the resource to the task.");

    public static RuleInfo HttpContextCapture { get; } = new(RuleIds.HttpContextCapture, "HttpContext captured beyond request scope", Severity.High, "Copy the values needed (user id, headers) before starting the detached work; HttpContext is invalid after the request completes.");

    public static RuleInfo SemaphoreNotReleasedInFinally { get; } = new(RuleIds.SemaphoreNotReleasedInFinally, "SemaphoreSlim not released in finally", Severity.High, "Wrap the guarded section in try/finally and call Release in the finally block.");

    public static RuleInfo DisposableLeak { get; } = new(RuleIds.DisposableLeak, "Disposable operation leaks timer, registration or connection", Severity.Medium, "Dispose it (using / await using / try-finally), or return or store it so its owner disposes it.");

    public static RuleInfo TaskRunTrivialWork { get; } = new(RuleIds.TaskRunTrivialWork, "Task.Run over precomputed or trivial work", Severity.Low, "Call the expression directly or return Task.FromResult; a thread-pool hop costs more than the work.");

    public static RuleInfo TaskRunBlockingLoop { get; } = new(RuleIds.TaskRunBlockingLoop, "Task.Run parks a pool thread on blocking work", Severity.High, "Use a dedicated thread (TaskCreationOptions.LongRunning), or Channel<T> with a BackgroundService and async waits.");

    public static RuleInfo ContinueWithMisuse { get; } = new(RuleIds.ContinueWithMisuse, "ContinueWith instead of await", Severity.Medium, "Use await so exceptions, context and cancellation flow naturally; keep ContinueWith only when a scheduler or state argument is genuinely needed.");

    public static RuleInfo LockAcrossAwait { get; } = new(RuleIds.LockAcrossAwait, "Thread-affine lock held across await", Severity.High, "Use SemaphoreSlim(1, 1) with WaitAsync, or release the lock before awaiting.");

    public static RuleInfo TaskRunOnRequestPath { get; } = new(RuleIds.TaskRunOnRequestPath, "Task.Run around async work in a request handler", Severity.Medium, "Await the asynchronous work directly; Task.Run only adds a thread hop without gaining capacity.");
}
