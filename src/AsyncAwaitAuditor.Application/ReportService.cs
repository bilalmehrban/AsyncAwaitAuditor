using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Infrastructure;

namespace AsyncAwaitAuditor.Application;

public static class ReportService
{
    public static async Task<ReportResult> GenerateAsync(WorkspaceSession session, IReadOnlyCollection<AuditProfile> profiles, bool includeTestCode, ReportFormat format, ReportWriter writer, string outputPath, CancellationToken cancellationToken)
    {
        var findings = await AuditService.AnalyzeAsync(session, profiles, includeTestCode, cancellationToken);
        return writer.Write(format, ReportRenderer.Render(format, session.ToStatus(), findings, session.WorkspaceWarning()), findings.Count, outputPath);
    }
}
