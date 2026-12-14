namespace AsyncAwaitAuditor.Contracts;

public static class RuleIds
{
    public const string BlockingResult = "ASYNC001";
    public const string BlockingWait = "ASYNC002";
    public const string SyncOverAsyncUnwrap = "ASYNC003";
    public const string DiscardedTask = "ASYNC004";
    public const string AsyncVoid = "ASYNC005";
    public const string MissingCancellationForwarding = "ASYNC006";
    public const string RequestCancellationDropped = "ASYNC007";
    public const string CancellationTokenReplaced = "ASYNC015";
    public const string DetachedScopedCapture = "ASYNC008";
    public const string OperationOutlivesResource = "ASYNC009";
    public const string FireAndForget = "ASYNC016";
    public const string TaskRunTrivialWork = "ASYNC022";
    public const string TaskRunBlockingLoop = "ASYNC023";
    public const string ContinueWithMisuse = "ASYNC024";
    public const string LockAcrossAwait = "ASYNC038";
    public const string TaskRunOnRequestPath = "ASYNC045";
    public const string AggregateNotObserved = "ASYNC020";
    public const string AsyncLambdaVoidDelegate = "ASYNC021";
    public const string TaskCompletionSourceInline = "ASYNC025";
    public const string CancellationSourceLeak = "ASYNC026";
    public const string HttpContextCapture = "ASYNC034";
    public const string SemaphoreNotReleasedInFinally = "ASYNC037";
    public const string DisposableLeak = "ASYNC041";
    public const string SyncBodyAccess = "ASYNC032";
    public const string HttpClientMisuse = "ASYNC036";
    public const string SyncIo = "ASYNC043";
}
