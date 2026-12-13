using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace AsyncAwaitAuditor.Roslyn;

public sealed record WorkspaceSession(
    string SessionId,
    string SolutionPath,
    MSBuildWorkspace Workspace,
    Solution Solution,
    DateTimeOffset LoadedAtUtc,
    string SourceFingerprint,
    IReadOnlyDictionary<string, DateTime> LoadedFileTimestamps,
    IReadOnlyList<ProjectCoverage> Projects,
    IReadOnlyList<LoadDiagnostic> Diagnostics)
{
    public bool Incomplete => Projects.Any(project => project.CompilationErrorCount > 0) || Diagnostics.Any(diagnostic => diagnostic.Kind == LoadDiagnosticKind.Failure);

    public string SolutionDirectory => Path.GetDirectoryName(SolutionPath)!;

    public SolutionStatus ToStatus() => new(SessionId, SolutionPath, SourceFingerprint, LoadedAtUtc, Incomplete, Projects, Diagnostics);

    public string? WorkspaceWarning()
    {
        if (!Incomplete)
        {
            return null;
        }

        var failing = Projects.Where(project => project.CompilationErrorCount > 0).Select(project => project.Name).ToList();
        var failures = Diagnostics.Count(diagnostic => diagnostic.Kind == LoadDiagnosticKind.Failure);
        return $"Workspace incomplete: {failures} load failure(s); projects with compilation errors: [{string.Join(", ", failing)}]. Absence of findings does not mean the code is clean.";
    }
}
