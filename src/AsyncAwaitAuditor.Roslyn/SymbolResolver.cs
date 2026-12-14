using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;

namespace AsyncAwaitAuditor.Roslyn;

public static class SymbolResolver
{
    private const string MethodDocIdPrefix = "M:";
    private const int MaxCandidates = 10;

    // Accepts a bare name, Type.Method, Namespace.Type.Method or a documentation-comment ID; reports ambiguity instead of guessing.
    public static async Task<IMethodSymbol> ResolveMethodAsync(WorkspaceSession session, string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new AuditException(ErrorCode.InvalidArgument, "method is required.");
        }

        var methods = await MethodsAsync(session, cancellationToken);
        var matches = (name.StartsWith(MethodDocIdPrefix, StringComparison.Ordinal) ? methods.Where(method => method.GetDocumentationCommentId() == name) : methods.Where(method => NameMatches(method, name))).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw NotFound(name, methods),
            _ => throw new AuditException(ErrorCode.AmbiguousMatch, $"'{name}' matches {matches.Count} methods; pass Type.Method or a documentation-comment ID.", candidates: matches.Take(MaxCandidates).Select(Describe).ToList()),
        };
    }

    public static string Describe(IMethodSymbol method) => method.GetDocumentationCommentId() ?? method.ToDisplayString();

    private static async Task<IReadOnlyList<IMethodSymbol>> MethodsAsync(WorkspaceSession session, CancellationToken cancellationToken)
    {
        var methods = new List<IMethodSymbol>();
        foreach (var project in session.Solution.Projects)
        {
            if (await project.GetCompilationAsync(cancellationToken) is { } compilation)
            {
                methods.AddRange(compilation.GetSymbolsWithName(_ => true, SymbolFilter.Member, cancellationToken)
                    .OfType<IMethodSymbol>()
                    .Where(method => method.MethodKind == MethodKind.Ordinary && method.Locations.Any(location => location.IsInSource)));
            }
        }

        // Multi-targeted projects declare the same method once per TFM.
        return methods.DistinctBy(Describe).ToList();
    }

    private static bool NameMatches(IMethodSymbol method, string query)
    {
        var bare = query.Split('(')[0];
        var qualified = $"{method.ContainingType.ToDisplayString()}.{method.Name}";
        return method.Name == bare || qualified.EndsWith($".{bare}", StringComparison.Ordinal) || qualified == bare;
    }

    private static AuditException NotFound(string name, IReadOnlyList<IMethodSymbol> methods)
    {
        var bare = name.Split('(')[0].Split('.')[^1];
        var suggestions = methods.Where(method => method.Name.Contains(bare, StringComparison.OrdinalIgnoreCase) || bare.Contains(method.Name, StringComparison.OrdinalIgnoreCase))
            .Select(method => $"{method.ContainingType.Name}.{method.Name}").Distinct().Take(MaxCandidates).ToList();
        return new AuditException(ErrorCode.SymbolNotFound, $"No method matches '{name}'.", didYouMean: suggestions);
    }
}
