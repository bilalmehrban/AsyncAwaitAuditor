using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class DisposalRulePack : IRulePack
{
    private static readonly string[] ReleaseMethods = ["Dispose", "DisposeAsync", "Close"];

    public AuditProfile Profile => AuditProfile.Lifetime;

    public IEnumerable<Finding> Analyze(TreeContext context)
    {
        foreach (var node in context.Root.DescendantNodes())
        {
            var finding = node switch
            {
                VariableDeclaratorSyntax declarator when InScope(context, declarator) => UnreleasedLocal(context, declarator),
                ExpressionStatementSyntax { Expression: var expression } statement when InScope(context, statement) => DiscardedRegistration(context, expression),
                _ => null,
            };
            if (finding is not null)
            {
                yield return finding;
            }
        }
    }

    // Async-style (async or Task-returning) and controller methods are the paths where a per-call leak accumulates under load.
    private static bool InScope(TreeContext context, SyntaxNode node) =>
        node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } method
        && context.Model.GetDeclaredSymbol(method) is { } symbol
        && (symbol.IsAsync || context.Types.IsTaskLike(symbol.ReturnType) || AsyncTypes.DerivesFrom(symbol.ContainingType, context.Types.ControllerBase));

    private static Finding? DiscardedRegistration(TreeContext context, ExpressionSyntax expression)
    {
        var call = expression is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "_" } } assignment ? assignment.Right : expression;
        return call is InvocationExpressionSyntax invocation && IsRegistration(context, invocation)
            ? context.Report(RuleCatalog.DisposableLeak, invocation, "The CancellationTokenRegistration is discarded; the callback stays registered with the token's source until the source is disposed.")
            : null;
    }

    private static Finding? UnreleasedLocal(TreeContext context, VariableDeclaratorSyntax declarator)
    {
        if (declarator.Initializer?.Value is not { } initializer
            || declarator.Parent?.Parent is not LocalDeclarationStatementSyntax { UsingKeyword.RawKind: 0 }
            || context.Model.GetDeclaredSymbol(declarator) is not ILocalSymbol local
            || OwnershipReason(context, initializer) is not { } reason
            || declarator.Ancestors().OfType<BlockSyntax>().FirstOrDefault() is not { } scope)
        {
            return null;
        }

        var uses = scope.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(name => name.Identifier.ValueText == local.Name && SymbolEqualityComparer.Default.Equals(context.Model.GetSymbolInfo(name).Symbol, local))
            .ToList();
        return uses.Any(use => ReleasesOrEscapes(use, scope))
            ? null
            : context.Report(RuleCatalog.DisposableLeak, declarator, $"'{local.Name}' ({reason}) is never disposed, returned, stored or handed to an owner.");
    }

    private static string? OwnershipReason(TreeContext context, ExpressionSyntax initializer)
    {
        var expression = initializer is AwaitExpressionSyntax await ? await.Expression : initializer;
        var type = context.Model.GetTypeInfo(initializer).Type as INamedTypeSymbol;
        return expression switch
        {
            BaseObjectCreationExpressionSyntax when type is { TypeKind: TypeKind.Class } && IsDisposable(context.Types, type) && !AsyncTypes.IsAny(context.Types.DisposalIsNoOp, type) => $"new {type.Name}",
            InvocationExpressionSyntax invocation when IsRegistration(context, invocation) => "CancellationTokenRegistration",
            InvocationExpressionSyntax invocation when AsyncTypes.Is(context.Types.HttpResponseMessage, type) && context.Model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { ContainingType: { } owner } && AsyncTypes.Is(context.Types.HttpClient, owner) => "HttpResponseMessage from HttpClient",
            _ => null,
        };
    }

    private static bool IsDisposable(AsyncTypes types, INamedTypeSymbol type) =>
        type.AllInterfaces.Any(@interface => AsyncTypes.IsAny(types.Disposables, @interface));

    private static bool IsRegistration(TreeContext context, InvocationExpressionSyntax invocation) =>
        context.Model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: nameof(CancellationToken.Register) or nameof(CancellationToken.UnsafeRegister) } method
        && AsyncTypes.Is(context.Types.CancellationTokenRegistration, method.ReturnType);

    private static bool ReleasesOrEscapes(IdentifierNameSyntax use, SyntaxNode scope) => use.Parent switch
    {
        MemberAccessExpressionSyntax access when access.Expression == use => ReleaseMethods.Contains(access.Name.Identifier.ValueText) || IsCapturedByLambda(use, scope),
        ConditionalAccessExpressionSyntax conditional when conditional.Expression == use => conditional.WhenNotNull.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => ReleaseMethods.Contains(name.Identifier.ValueText)),
        UsingStatementSyntax => true,
        ArgumentSyntax or ReturnStatementSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax or InitializerExpressionSyntax or CastExpressionSyntax => true,
        AssignmentExpressionSyntax assignment => assignment.Right == use,
        _ => IsCapturedByLambda(use, scope),
    };

    private static bool IsCapturedByLambda(SyntaxNode use, SyntaxNode scope) =>
        use.Ancestors().TakeWhile(node => node != scope).Any(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
}
