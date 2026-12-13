namespace AsyncAwaitAuditor.Contracts;

public sealed record ToolError(ErrorCode Error, string Message, IReadOnlyList<string>? DidYouMean = null, IReadOnlyList<string>? Candidates = null);

public sealed record Page<T>(int Count, int TotalFound, bool Truncated, int Limit, IReadOnlyList<T> Items, string? WorkspaceWarning = null);

public sealed record SourceLocation(string Path, int StartLine, int StartColumn, int EndLine, int EndColumn);

public sealed record Evidence(string Snippet, string Reason);

public sealed record Recommendation(string Summary);

public sealed record Finding(
    string FindingId,
    string RuleId,
    string Title,
    Severity Severity,
    SourceLocation Location,
    Evidence Evidence,
    Recommendation Recommendation,
    Confidence? Confidence = null,
    SourceKind? SourceKind = null);

public sealed record ProjectCoverage(string Name, string? TargetFramework, int DocumentCount, int CompilationErrorCount);

public sealed record LoadDiagnostic(LoadDiagnosticKind Kind, string Message);

public sealed record SolutionStatus(
    string SessionId,
    string SolutionPath,
    string SourceFingerprint,
    DateTimeOffset LoadedAtUtc,
    bool Incomplete,
    IReadOnlyList<ProjectCoverage> Projects,
    IReadOnlyList<LoadDiagnostic> Diagnostics);

public sealed record FindBlockingCallsOptions(int MaxFindings = 100, int Offset = 0, bool IncludeTestCode = false);
