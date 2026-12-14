namespace AsyncAwaitAuditor.Contracts;

public enum Severity
{
    Critical,
    High,
    Medium,
    Low,
    Informational,
}

public enum Confidence
{
    High,
    Medium,
    Low,
}

public enum SourceKind
{
    Production,
    Test,
}

public enum LoadDiagnosticKind
{
    Failure,
    Warning,
}

public enum AuditProfile
{
    Blocking,
    TaskConsumption,
    Cancellation,
    Lifetime,
    Io,
    Concurrency,
}

public enum CallStyle
{
    Awaited,
    Returned,
    Blocking,
    Discarded,
    Other,
}

public enum CallDirection
{
    Callers,
    Callees,
    Both,
}

public enum AsyncMethodKind
{
    Any,
    Async,
    TaskReturning,
    AsyncVoid,
}

public enum ReportFormat
{
    Markdown,
    Json,
}
