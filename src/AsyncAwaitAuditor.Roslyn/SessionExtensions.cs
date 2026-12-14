using Microsoft.CodeAnalysis;

namespace AsyncAwaitAuditor.Roslyn;

public static class SessionExtensions
{
    public static async Task<IReadOnlyList<(Project Project, TreeContext Context)>> TreesAsync(this WorkspaceSession session, bool includeTestCode, CancellationToken cancellationToken)
    {
        var trees = new List<(Project, TreeContext)>();
        foreach (var project in session.Solution.Projects)
        {
            if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
            {
                continue;
            }

            trees.AddRange((await AuditEngine.TreesAsync(compilation, session.SolutionDirectory, includeTestCode, cancellationToken)).Select(context => (project, context)));
        }

        return trees;
    }
}
