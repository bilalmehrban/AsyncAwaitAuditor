namespace AsyncAwaitAuditor.Contracts;

public static class RuleIds
{
    public const string BlockingResult = "ASYNC001";
    public const string BlockingWait = "ASYNC002";
    public const string SyncOverAsyncUnwrap = "ASYNC003";
}
