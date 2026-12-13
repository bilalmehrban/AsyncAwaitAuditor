namespace AsyncAwaitAuditor.Contracts;

public enum ErrorCode
{
    InvalidArgument,
    SymbolNotFound,
    AmbiguousMatch,
    WrongSymbolKind,
    FileNotFound,
    NoSource,
    StaleSession,
    WorkspaceIncomplete,
    AnalysisTimeout,
}
