using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace AsyncAwaitAuditor.Roslyn;

public sealed partial class SolutionLoader
{
    private static readonly string[] SupportedExtensions = [".sln", ".slnx"];

    public async Task<WorkspaceSession> LoadAsync(string solutionPath, CancellationToken cancellationToken, string? sessionId = null)
    {
        var fullPath = Validate(solutionPath);
        var workspace = MSBuildWorkspace.Create();
        try
        {
            var solution = await workspace.OpenSolutionAsync(fullPath, progress: null, cancellationToken);
            var documents = solution.Projects.SelectMany(project => project.Documents).Where(document => document.FilePath is not null).ToList();
            return new WorkspaceSession(
                SessionId: sessionId ?? $"s-{Guid.NewGuid():N}"[..10],
                SolutionPath: fullPath,
                Workspace: workspace,
                Solution: solution,
                LoadedAtUtc: DateTimeOffset.UtcNow,
                SourceFingerprint: await FingerprintAsync(documents, cancellationToken),
                LoadedFileTimestamps: documents.DistinctBy(document => document.FilePath).ToDictionary(document => document.FilePath!, document => File.GetLastWriteTimeUtc(document.FilePath!)),
                Projects: await CoverAsync(solution, cancellationToken),
                Diagnostics: workspace.Diagnostics.Select(ToLoadDiagnostic).ToList());
        } catch
        {
            workspace.Dispose();
            throw;
        }
    }

    private static string Validate(string solutionPath)
    {
        if (string.IsNullOrWhiteSpace(solutionPath))
        {
            throw new AuditException(ErrorCode.InvalidArgument, "solutionPath is required.");
        }

        var fullPath = Path.GetFullPath(solutionPath);
        if (!SupportedExtensions.Contains(Path.GetExtension(fullPath), StringComparer.OrdinalIgnoreCase))
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"solutionPath must end with {string.Join(" or ", SupportedExtensions)}.");
        }

        return File.Exists(fullPath) ? fullPath : throw new AuditException(ErrorCode.FileNotFound, $"Solution file not found: {fullPath}");
    }

    private static async Task<string> FingerprintAsync(IEnumerable<Document> documents, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        foreach (var document in documents)
        {
            var text = await document.GetTextAsync(cancellationToken);
            lines.Add($"{document.FilePath}|{Convert.ToHexString(text.GetChecksum().AsSpan())}");
        }

        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))))[..16];
    }

    private static async Task<IReadOnlyList<ProjectCoverage>> CoverAsync(Solution solution, CancellationToken cancellationToken)
    {
        var coverage = new List<ProjectCoverage>();
        foreach (var project in solution.Projects)
        {
            var compilation = await project.GetCompilationAsync(cancellationToken);
            var errors = compilation?.GetDiagnostics(cancellationToken).Count(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) ?? 1;
            coverage.Add(new ProjectCoverage(project.Name, TargetFrameworkOf(project.Name), project.Documents.Count(), errors));
        }

        return coverage;
    }

    private static string? TargetFrameworkOf(string projectName)
    {
        var match = TargetFrameworkSuffix().Match(projectName);
        return match.Success ? match.Groups["tfm"].Value : null;
    }

    private static LoadDiagnostic ToLoadDiagnostic(WorkspaceDiagnostic diagnostic) => new(
        diagnostic.Kind == WorkspaceDiagnosticKind.Failure ? LoadDiagnosticKind.Failure : LoadDiagnosticKind.Warning,
        diagnostic.Message);

    [GeneratedRegex(@"\((?<tfm>[^)]+)\)$")]
    private static partial Regex TargetFrameworkSuffix();
}
