using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Roslyn;

public static class AuditService
{
    public const int MaxLimit = 1000;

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

        var all = new List<Finding>();
        foreach (var project in session.Solution.Projects)
        {
            if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
            {
                continue;
            }

            all.AddRange(await AuditEngine.AnalyzeAsync(compilation, session.SolutionDirectory, profiles, options.IncludeTestCode, cancellationToken));
        }

        // Multi-targeted projects yield one compilation per TFM; merge by location.
        var distinct = all
            .DistinctBy(finding => finding.FindingId)
            .OrderBy(finding => finding.Location.Path, StringComparer.Ordinal)
            .ThenBy(finding => finding.Location.StartLine)
            .ThenBy(finding => finding.Location.StartColumn)
            .ThenBy(finding => finding.RuleId, StringComparer.Ordinal)
            .ToList();
        var page = distinct.Skip(options.Offset).Take(options.MaxFindings).ToList();
        return new Page<Finding>(page.Count, distinct.Count, options.Offset + page.Count < distinct.Count, options.MaxFindings, page, session.WorkspaceWarning());
    }
}
