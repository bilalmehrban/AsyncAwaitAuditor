using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Roslyn;

public static class AuditService
{
    public const int MaxLimit = 1000;

    private const int ContextLines = 5;
    private const int MaxContextLineLength = 200;

    public static async Task<Page<Finding>> FindAsync(WorkspaceSession session, IReadOnlyCollection<AuditProfile> profiles, FindingsOptions options, CancellationToken cancellationToken)
    {
        if (options.MaxFindings is < 1 or > MaxLimit)
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"maxFindings must be between 1 and {MaxLimit}.");
        }

        if (options.Offset < 0)
        {
            throw new AuditException(ErrorCode.InvalidArgument, "offset must be >= 0.");
        }

        var distinct = await AnalyzeAsync(session, profiles, options.IncludeTestCode, cancellationToken);
        var matching = distinct.Where(finding => Matches(finding, options.Filter)).ToList();
        var page = matching.Skip(options.Offset).Take(options.MaxFindings).ToList();
        return new Page<Finding>(page.Count, matching.Count, options.Offset + page.Count < matching.Count, options.MaxFindings, page, session.WorkspaceWarning());
    }

    public static async Task<IReadOnlyList<Finding>> AnalyzeAsync(WorkspaceSession session, IReadOnlyCollection<AuditProfile> profiles, bool includeTestCode, CancellationToken cancellationToken)
    {
        var key = $"{string.Join(',', profiles.Order())}|{includeTestCode}";
        if (session.AnalysisCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var started = DateTimeOffset.UtcNow;
        var all = new List<Finding>();
        foreach (var project in session.Solution.Projects)
        {
            if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
            {
                continue;
            }

            all.AddRange(await AuditEngine.AnalyzeAsync(compilation, session.SolutionDirectory, profiles, includeTestCode, cancellationToken));
        }

        // Multi-targeted projects yield one compilation per TFM; merge by location.
        IReadOnlyList<Finding> distinct = all
            .DistinctBy(finding => finding.FindingId)
            .OrderBy(finding => finding.Location.Path, StringComparer.Ordinal)
            .ThenBy(finding => finding.Location.StartLine)
            .ThenBy(finding => finding.Location.StartColumn)
            .ThenBy(finding => finding.RuleId, StringComparer.Ordinal)
            .ToList();
        foreach (var finding in distinct)
        {
            session.FindingIndex[finding.FindingId] = finding;
        }

        session.AnalysisCache[key] = distinct;
        session.LastAnalysis = new AnalysisRun(started, (DateTimeOffset.UtcNow - started).TotalMilliseconds, distinct.Count);
        return distinct;
    }

    public static FindingDetails Details(WorkspaceSession session, string findingId)
    {
        if (!session.FindingIndex.TryGetValue(findingId, out var finding))
        {
            throw new AuditException(ErrorCode.SymbolNotFound, $"Unknown findingId '{findingId}'. Ids come from run_async_audit/get_findings in this session and change after refresh_solution.");
        }

        var path = Path.Combine(session.SolutionDirectory, finding.Location.Path);
        if (!File.Exists(path))
        {
            throw new AuditException(ErrorCode.NoSource, $"Source file no longer exists: {finding.Location.Path}");
        }

        var lines = File.ReadAllLines(path);
        var start = Math.Max(1, finding.Location.StartLine - ContextLines);
        var end = Math.Min(lines.Length, finding.Location.EndLine + ContextLines);
        var context = lines[(start - 1)..end].Select(line => line.Length <= MaxContextLineLength ? line : line[..MaxContextLineLength]).ToList();
        return new FindingDetails(finding, new SourceContext(start, context), session.WorkspaceWarning());
    }

    private static bool Matches(Finding finding, FindingFilter? filter) =>
        filter is null
        || (filter.RuleIds is not { Count: > 0 } rules || rules.Contains(finding.RuleId, StringComparer.OrdinalIgnoreCase))
        && (filter.Severities is not { Count: > 0 } severities || severities.Contains(finding.Severity))
        && (string.IsNullOrEmpty(filter.PathContains) || finding.Location.Path.Contains(filter.PathContains, StringComparison.OrdinalIgnoreCase));
}
