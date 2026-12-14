using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Core;

public static class FindingQueries
{
    public const int MaxLimit = 1000;

    // Multi-targeted projects yield one compilation per TFM; merge by location and give every consumer one deterministic order.
    public static IReadOnlyList<Finding> Normalize(IEnumerable<Finding> findings) => findings
        .DistinctBy(finding => finding.FindingId)
        .OrderBy(finding => finding.Location.Path, StringComparer.Ordinal)
        .ThenBy(finding => finding.Location.StartLine)
        .ThenBy(finding => finding.Location.StartColumn)
        .ThenBy(finding => finding.RuleId, StringComparer.Ordinal)
        .ToList();

    public static Page<Finding> Page(IReadOnlyList<Finding> findings, FindingsOptions options, string? workspaceWarning)
    {
        if (options.MaxFindings is < 1 or > MaxLimit)
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"maxFindings must be between 1 and {MaxLimit}.");
        }

        if (options.Offset < 0)
        {
            throw new AuditException(ErrorCode.InvalidArgument, "offset must be >= 0.");
        }

        var matching = findings.Where(finding => Matches(finding, options.Filter)).ToList();
        var page = matching.Skip(options.Offset).Take(options.MaxFindings).ToList();
        return new Page<Finding>(page.Count, matching.Count, options.Offset + page.Count < matching.Count, options.MaxFindings, page, workspaceWarning);
    }

    private static bool Matches(Finding finding, FindingFilter? filter) =>
        filter is null
        || (filter.RuleIds is not { Count: > 0 } rules || rules.Contains(finding.RuleId, StringComparer.OrdinalIgnoreCase))
        && (filter.Severities is not { Count: > 0 } severities || severities.Contains(finding.Severity))
        && (string.IsNullOrEmpty(filter.PathContains) || finding.Location.Path.Contains(filter.PathContains, StringComparison.OrdinalIgnoreCase));
}
