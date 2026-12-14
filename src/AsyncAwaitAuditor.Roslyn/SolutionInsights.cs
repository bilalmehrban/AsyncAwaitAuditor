using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public static class SolutionInsights
{
    public const int MaxResults = 1000;

    public static async Task<SolutionOverview> OverviewAsync(WorkspaceSession session, CancellationToken cancellationToken)
    {
        var projects = new List<ProjectOverview>();
        foreach (var project in session.Solution.Projects)
        {
            if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
            {
                continue;
            }

            var types = new AsyncTypes(compilation);
            var trees = await AuditEngine.TreesAsync(compilation, session.SolutionDirectory, includeTestCode: true, cancellationToken);
            var methods = trees.SelectMany(context => context.Root.DescendantNodes().OfType<MethodDeclarationSyntax>().Select(method => (Context: context, Method: method))).ToList();
            var coverage = session.Projects.FirstOrDefault(candidate => candidate.Name == project.Name);
            projects.Add(new ProjectOverview(project.Name, coverage?.TargetFramework, FrameworksOf(types), new AsyncInventory(
                methods.Count(pair => IsAsync(pair.Method)),
                methods.Count(pair => !IsAsync(pair.Method) && types.IsTaskLike(pair.Context.Model.GetDeclaredSymbol(pair.Method)?.ReturnType)),
                methods.Count(pair => IsAsync(pair.Method) && pair.Method.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword }),
                trees.Sum(context => context.Root.DescendantNodes().OfType<AwaitExpressionSyntax>().Count()),
                trees.Sum(context => context.Root.DescendantNodes().OfType<ClassDeclarationSyntax>().Count(type => AsyncTypes.DerivesFrom(context.Model.GetDeclaredSymbol(type), types.ControllerBase))))));
        }

        var totals = new AsyncInventory(
            projects.Sum(project => project.Inventory.AsyncMethods),
            projects.Sum(project => project.Inventory.TaskReturningMethods),
            projects.Sum(project => project.Inventory.AsyncVoidMethods),
            projects.Sum(project => project.Inventory.AwaitExpressions),
            projects.Sum(project => project.Inventory.Controllers));
        return new SolutionOverview(session.SessionId, session.SolutionPath, totals, projects, session.WorkspaceWarning());
    }

    public static async Task<Page<MethodRef>> FindMethodsAsync(WorkspaceSession session, AsyncMethodQuery query, CancellationToken cancellationToken)
    {
        if (query.MaxResults is < 1 or > MaxResults || query.Offset < 0)
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"maxResults must be 1-{MaxResults} and offset >= 0.");
        }

        var found = new List<MethodRef>();
        foreach (var (_, context) in await session.TreesAsync(query.IncludeTestCode, cancellationToken))
        {
            foreach (var declaration in context.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (context.Model.GetDeclaredSymbol(declaration, cancellationToken) is { } method && Matches(context, declaration, method, query))
                {
                    found.Add(CallChainTracer.Describe(method, context.Types, session.SolutionDirectory));
                }
            }
        }

        var distinct = found.DistinctBy(method => method.Symbol).OrderBy(method => method.Location?.Path, StringComparer.Ordinal).ThenBy(method => method.Location?.StartLine).ToList();
        var page = distinct.Skip(query.Offset).Take(query.MaxResults).ToList();
        return new Page<MethodRef>(page.Count, distinct.Count, query.Offset + page.Count < distinct.Count, query.MaxResults, page, session.WorkspaceWarning());
    }

    private static bool Matches(TreeContext context, MethodDeclarationSyntax declaration, IMethodSymbol method, AsyncMethodQuery query)
    {
        var isAsync = IsAsync(declaration);
        var returnsTask = context.Types.IsTaskLike(method.ReturnType);
        var isVoid = method.ReturnsVoid;
        var kindMatches = query.Kind switch
        {
            AsyncMethodKind.Async => isAsync,
            AsyncMethodKind.TaskReturning => returnsTask,
            AsyncMethodKind.AsyncVoid => isAsync && isVoid,
            _ => isAsync || returnsTask,
        };
        var hasToken = method.Parameters.Any(parameter => AsyncTypes.Is(context.Types.CancellationToken, parameter.Type));
        return kindMatches
            && (query.NameContains is null || method.Name.Contains(query.NameContains, StringComparison.OrdinalIgnoreCase))
            && (query.AcceptsCancellationToken is not { } wanted || wanted == hasToken)
            && (query.PathContains is null || context.Locate(declaration.Identifier.Span).Path.Contains(query.PathContains, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAsync(MethodDeclarationSyntax method) => method.Modifiers.Any(SyntaxKind.AsyncKeyword);

    private static IReadOnlyList<string> FrameworksOf(AsyncTypes types)
    {
        var frameworks = new List<string>();
        if (types.ControllerBase is not null)
        {
            frameworks.Add("AspNetCore");
        }

        if (types.DbContext is not null)
        {
            frameworks.Add("EntityFrameworkCore");
        }

        if (types.IsTestCode)
        {
            frameworks.Add("Tests");
        }

        return frameworks;
    }
}
