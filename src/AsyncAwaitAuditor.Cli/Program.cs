using AsyncAwaitAuditor.Cli;

const int UsageError = 2;
const int AuditError = 1;

CliOptions options;
try
{
    options = CliOptions.Parse(args);
} catch (ArgumentException exception)
{
    Console.Error.WriteLine($"{exception.Message}\n{CliOptions.Usage}");
    return UsageError;
}

Console.Error.WriteLine("Loading the solution runs its MSBuild logic and analyzers; only audit code you trust.");
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

try
{
    var session = await new SolutionLoader().LoadAsync(options.SolutionPath, cancellation.Token);
    try
    {
        var findings = await AuditService.AnalyzeAsync(session, options.Profiles, options.IncludeTestCode, cancellation.Token);
        var content = ReportRenderer.Render(options.Format, session.ToStatus(), findings, session.WorkspaceWarning());
        if (options.OutputPath is null)
        {
            Console.Out.Write(content);
        }
        else
        {
            var fullPath = Path.GetFullPath(options.OutputPath);
            var written = new ReportWriter(Path.GetDirectoryName(fullPath)).Write(options.Format, content, findings.Count, Path.GetFileName(fullPath));
            Console.Error.WriteLine($"Wrote {written.FindingCount} finding(s) to {written.Path}");
        }

        if (session.WorkspaceWarning() is { } warning)
        {
            Console.Error.WriteLine($"Warning: {warning}");
        }
    } finally
    {
        session.Workspace.Dispose();
    }

    return 0;
} catch (AuditException exception)
{
    Console.Error.WriteLine($"{exception.Error}: {exception.Message}");
    return AuditError;
} catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return AuditError;
}
