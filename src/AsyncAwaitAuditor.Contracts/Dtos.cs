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

public sealed record FindingFilter(IReadOnlyCollection<string>? RuleIds = null, IReadOnlyCollection<Severity>? Severities = null, string? PathContains = null);

public sealed record FindingsOptions(int MaxFindings = 100, int Offset = 0, bool IncludeTestCode = false, FindingFilter? Filter = null);

public sealed record SourceContext(int StartLine, IReadOnlyList<string> Lines);

public sealed record FindingDetails(Finding Finding, SourceContext Context, string? WorkspaceWarning = null);

public sealed record MethodRef(string Symbol, string Name, string ContainingType, SourceLocation? Location, bool IsAsync, string ReturnType, bool AcceptsCancellationToken);

public sealed record ChainNode(MethodRef Method, bool External = false);

public sealed record ChainEdge(string From, string To, SourceLocation CallSite, CallStyle Style, bool PassesCancellationToken);

public sealed record CallChain(MethodRef Root, CallDirection Direction, IReadOnlyList<ChainNode> Nodes, IReadOnlyList<ChainEdge> Edges, bool Truncated, string? WorkspaceWarning = null);

public sealed record FlowStep(int Line, CallStyle Style, string Target, bool PassesCancellationToken, bool InLambda = false);

public sealed record MethodFlow(MethodRef Method, IReadOnlyList<FlowStep> Steps, IReadOnlyList<Finding> Findings, string? WorkspaceWarning = null);

public sealed record AsyncInventory(int AsyncMethods, int TaskReturningMethods, int AsyncVoidMethods, int AwaitExpressions, int Controllers);

public sealed record ProjectOverview(string Name, string? TargetFramework, IReadOnlyList<string> Frameworks, AsyncInventory Inventory);

public sealed record SolutionOverview(string SessionId, string SolutionPath, AsyncInventory Totals, IReadOnlyList<ProjectOverview> Projects, string? WorkspaceWarning = null);

public sealed record AsyncMethodQuery(string? NameContains = null, AsyncMethodKind Kind = AsyncMethodKind.Any, bool? AcceptsCancellationToken = null, string? PathContains = null, int MaxResults = 100, int Offset = 0, bool IncludeTestCode = false);

public sealed record ReportResult(string Path, ReportFormat Format, int FindingCount, long Bytes);

public sealed record SessionDiagnostics(string SessionId, string SolutionPath, DateTimeOffset LoadedAtUtc, int ProjectCount, int LoadFailures, int LoadWarnings, int CachedAnalyses, int IndexedFindings, AnalysisRun? LastAnalysis);

public sealed record AnalysisRun(DateTimeOffset AtUtc, double DurationMs, int FindingCount);

public sealed record EngineDiagnostics(string ServerVersion, string Runtime, string Os, IReadOnlyList<SessionDiagnostics> Sessions);
