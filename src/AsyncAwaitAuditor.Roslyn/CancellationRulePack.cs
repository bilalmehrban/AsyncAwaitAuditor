using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class CancellationRulePack : IRulePack
{
    private const string DisposeMethod = "Dispose";
    private const string CreateLinkedTokenSource = "CreateLinkedTokenSource";

    public AuditProfile Profile => AuditProfile.Cancellation;

    public IEnumerable<Finding> Analyze(TreeContext context)
    {
        foreach (var node in context.Root.DescendantNodes())
        {
            var findings = node switch
            {
                InvocationExpressionSyntax invocation => AnalyzeInvocation(context, invocation),
                VariableDeclaratorSyntax declarator => AnalyzeSourceLeak(context, declarator),
                _ => [],
            };
            foreach (var finding in findings)
            {
                yield return finding;
            }
        }
    }

    private static IEnumerable<Finding> AnalyzeInvocation(TreeContext context, InvocationExpressionSyntax invocation)
    {
        if (context.Model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
        {
            yield break;
        }

        if (IsDelayRacedByWhenAny(context, invocation, method))
        {
            yield return context.Report(RuleCatalog.CancellationSourceLeak, invocation, "Task.Delay timer is not cancelled when the other task wins the WhenAny race; it keeps running until it elapses.");
        }

        var inScope = TokenInScope(context, invocation);
        foreach (var argument in invocation.ArgumentList.Arguments.Where(argument => IsNoneOrDefaultToken(context, argument.Expression)))
        {
            if (inScope is not null && !HasExplanatoryComment(argument))
            {
                yield return context.Report(RuleCatalog.CancellationTokenReplaced, argument, $"'{inScope}' is in scope but CancellationToken.None/default is passed to {method.Name}.");
            }
        }

        if (!HasTokenArgument(context, invocation) && MissingTokenParameter(method) && ForwardingFinding(context, invocation, method, inScope) is { } finding)
        {
            yield return finding;
        }
    }

    private static Finding? ForwardingFinding(TreeContext context, InvocationExpressionSyntax invocation, IMethodSymbol method, string? inScope)
    {
        if (inScope is not null)
        {
            return context.Report(RuleCatalog.MissingCancellationForwarding, invocation, $"'{inScope}' is in scope but {method.Name} is called without a CancellationToken although a cancellable overload exists.");
        }

        var action = invocation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        return action is not null
            && context.Model.GetDeclaredSymbol(action) is { IsAsync: true, DeclaredAccessibility: Accessibility.Public, ContainingType: { } owner }
            && AsyncTypes.DerivesFrom(owner, context.Types.ControllerBase)
            ? context.Report(RuleCatalog.RequestCancellationDropped, invocation, $"Controller action has no CancellationToken parameter, so client disconnects cannot cancel {method.Name}, which has a cancellable overload.")
            : null;
    }

    private static string? TokenInScope(TreeContext context, SyntaxNode node)
    {
        foreach (var ancestor in node.Ancestors())
        {
            var parameters = ancestor switch
            {
                BaseMethodDeclarationSyntax method => method.ParameterList.Parameters,
                LocalFunctionStatementSyntax local => local.ParameterList.Parameters,
                ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters,
                _ => [],
            };
            foreach (var parameter in parameters)
            {
                if (context.Model.GetDeclaredSymbol(parameter) is { } symbol && AsyncTypes.Is(context.Types.CancellationToken, symbol.Type))
                {
                    return symbol.Name;
                }
            }
        }

        return null;
    }

    // A comment on the statement means None/default is a documented decision (for example a must-complete commit).
    private static bool HasExplanatoryComment(SyntaxNode node) =>
        node.Ancestors().OfType<StatementSyntax>().FirstOrDefault() is { } statement
        && statement.GetLeadingTrivia().Any(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia));

    private static bool IsNoneOrDefaultToken(TreeContext context, ExpressionSyntax expression) =>
        AsyncTypes.Is(context.Types.CancellationToken, context.Model.GetTypeInfo(expression).Type)
        && (expression is DefaultExpressionSyntax || expression.IsKind(SyntaxKind.DefaultLiteralExpression)
            || context.Model.GetSymbolInfo(expression).Symbol is IFieldSymbol { Name: nameof(CancellationToken.None) } or IPropertySymbol { Name: nameof(CancellationToken.None) });

    private static bool HasTokenArgument(TreeContext context, InvocationExpressionSyntax invocation) =>
        invocation.ArgumentList.Arguments.Any(argument => AsyncTypes.Is(context.Types.CancellationToken, context.Model.GetTypeInfo(argument.Expression).Type));

    private static bool MissingTokenParameter(IMethodSymbol method) =>
        method.Parameters.Any(parameter => parameter.IsOptional && parameter.Type.Name == nameof(CancellationToken))
        || HasCancellableOverload(method);

    // The overload must be the same call plus one trailing CancellationToken; anything looser would guess.
    private static bool HasCancellableOverload(IMethodSymbol method)
    {
        var original = (method.ReducedFrom ?? method).OriginalDefinition;
        var shape = original.Parameters;
        return original.ContainingType.GetMembers(original.Name).OfType<IMethodSymbol>().Any(candidate =>
            candidate.IsStatic == original.IsStatic
            && candidate.DeclaredAccessibility is Accessibility.Public
            && candidate.Parameters.Length == shape.Length + 1
            && candidate.Parameters[^1].Type.Name == nameof(CancellationToken)
            && candidate.Parameters.Take(shape.Length).Zip(shape).All(pair => SymbolEqualityComparer.Default.Equals(pair.First.Type, pair.Second.Type)));
    }

    private static bool IsDelayRacedByWhenAny(TreeContext context, InvocationExpressionSyntax invocation, IMethodSymbol method) =>
        method is { Name: nameof(Task.Delay) }
        && AsyncTypes.Is(context.Types.Task, method.ContainingType)
        && !HasTokenArgument(context, invocation)
        && invocation.Ancestors().OfType<InvocationExpressionSyntax>().FirstOrDefault() is { } outer
        && context.Model.GetSymbolInfo(outer).Symbol is IMethodSymbol { Name: nameof(Task.WhenAny) } whenAny
        && AsyncTypes.Is(context.Types.Task, whenAny.ContainingType);

    private static IEnumerable<Finding> AnalyzeSourceLeak(TreeContext context, VariableDeclaratorSyntax declarator)
    {
        if (declarator.Initializer?.Value is not { } initializer
            || declarator.Parent?.Parent is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }
            || declarator.Parent?.Parent is not LocalDeclarationStatementSyntax
            || !IsSourceCreation(context, initializer)
            || context.Model.GetDeclaredSymbol(declarator) is not ILocalSymbol local
            || declarator.Ancestors().OfType<BlockSyntax>().FirstOrDefault() is not { } scope)
        {
            yield break;
        }

        var uses = scope.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(name => name.Identifier.ValueText == local.Name && SymbolEqualityComparer.Default.Equals(context.Model.GetSymbolInfo(name).Symbol, local))
            .ToList();
        var released = uses.Any(use => use.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: DisposeMethod }
            || use.Parent is UsingStatementSyntax or EqualsValueClauseSyntax { Parent.Parent.Parent: LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } });
        var escapes = uses.Any(use => use.Parent is ArgumentSyntax or ReturnStatementSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax || use.Parent is AssignmentExpressionSyntax assignment && assignment.Right == use);
        if (!released && !escapes)
        {
            yield return context.Report(RuleCatalog.CancellationSourceLeak, declarator, $"CancellationTokenSource '{local.Name}' is never disposed; its timer and linked registrations leak until finalisation.");
        }
    }

    private static bool IsSourceCreation(TreeContext context, ExpressionSyntax initializer) => initializer switch
    {
        BaseObjectCreationExpressionSyntax creation => AsyncTypes.Is(context.Types.CancellationTokenSource, context.Model.GetTypeInfo(creation).Type),
        InvocationExpressionSyntax invocation => context.Model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: CreateLinkedTokenSource } method && AsyncTypes.Is(context.Types.CancellationTokenSource, method.ContainingType),
        _ => false,
    };
}
