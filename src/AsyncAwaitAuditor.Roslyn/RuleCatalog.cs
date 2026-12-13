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
}
