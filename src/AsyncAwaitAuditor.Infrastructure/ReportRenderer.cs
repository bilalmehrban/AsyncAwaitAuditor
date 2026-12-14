using System.Text;
using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Infrastructure;

public static class ReportRenderer
{
    public static string Render(ReportFormat format, SolutionStatus status, IReadOnlyList<Finding> findings, string? workspaceWarning) => format switch
    {
        ReportFormat.Json => ToolJson.Serialize(new { solution = status.SolutionPath, sourceFingerprint = status.SourceFingerprint, generatedAtUtc = DateTimeOffset.UtcNow, workspaceWarning, findingCount = findings.Count, findings }),
        _ => Markdown(status, findings, workspaceWarning),
    };

    private static string Markdown(SolutionStatus status, IReadOnlyList<Finding> findings, string? workspaceWarning)
    {
        var text = new StringBuilder();
        text.AppendLine("# Async/await audit report").AppendLine();
        text.AppendLine($"- Solution: `{status.SolutionPath}`").AppendLine($"- Source fingerprint: `{status.SourceFingerprint}`").AppendLine($"- Findings: {findings.Count}").AppendLine();
        if (workspaceWarning is not null)
        {
            text.AppendLine($"> **Incomplete workspace.** {workspaceWarning}").AppendLine();
        }

        text.AppendLine("## Summary").AppendLine().AppendLine("| Severity | Count |").AppendLine("|---|---|");
        foreach (var group in findings.GroupBy(finding => finding.Severity).OrderBy(group => group.Key))
        {
            text.AppendLine($"| {group.Key} | {group.Count()} |");
        }

        foreach (var group in findings.GroupBy(finding => finding.RuleId).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            text.AppendLine().AppendLine($"## {group.Key}: {group.First().Title}");
            foreach (var finding in group)
            {
                text.AppendLine().AppendLine($"- **{finding.Location.Path}:{finding.Location.StartLine}** ({finding.Severity}{(finding.Confidence is { } confidence ? $", {confidence} confidence" : "")}{(finding.SourceKind is SourceKind.Test ? ", test code" : "")})")
                    .AppendLine($"  - Evidence: `{finding.Evidence.Snippet.Replace('`', '\'')}`")
                    .AppendLine($"  - Why: {finding.Evidence.Reason}")
                    .AppendLine($"  - Fix: {finding.Recommendation.Summary}")
                    .AppendLine($"  - Id: `{finding.FindingId}`");
            }
        }

        return text.ToString();
    }
}
