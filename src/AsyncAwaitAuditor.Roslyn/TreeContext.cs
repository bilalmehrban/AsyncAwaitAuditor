using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class TreeContext(SyntaxTree tree, SyntaxNode root, SemanticModel model, AsyncTypes types, string rootDirectory)
{
    public SyntaxTree Tree { get; } = tree;

    public SyntaxNode Root { get; } = root;

    public SemanticModel Model { get; } = model;

    public AsyncTypes Types { get; } = types;

    // When compile errors break overload resolution, same-named candidates on one type still identify the callee.
    public (IReadOnlyList<IMethodSymbol> Methods, bool Exact) ResolveCalls(InvocationExpressionSyntax invocation)
    {
        var info = Model.GetSymbolInfo(invocation);
        if (info.Symbol is IMethodSymbol exact)
        {
            return ([exact], true);
        }

        var candidates = info.CandidateSymbols.OfType<IMethodSymbol>().ToList();
        var sameCallee = candidates.Count > 0 && candidates.All(candidate =>
            candidate.Name == candidates[0].Name && SymbolEqualityComparer.Default.Equals(candidate.ContainingType.OriginalDefinition, candidates[0].ContainingType.OriginalDefinition));
        return (sameCallee ? candidates : [], false);
    }

    public SourceLocation Locate(SyntaxNode node) => Locate(node.Span);

    public SourceLocation Locate(TextSpan span)
    {
        var lineSpan = Tree.GetLineSpan(span);
        var path = Path.IsPathRooted(Tree.FilePath) ? Path.GetRelativePath(rootDirectory, Tree.FilePath).Replace('\\', '/') : Tree.FilePath;
        return new SourceLocation(path, lineSpan.StartLinePosition.Line + 1, lineSpan.StartLinePosition.Character + 1, lineSpan.EndLinePosition.Line + 1, lineSpan.EndLinePosition.Character + 1);
    }
}
