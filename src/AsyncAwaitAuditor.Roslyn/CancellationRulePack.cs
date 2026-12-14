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
                TypeDeclarationSyntax type => AnalyzeControllerActions(context, type),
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

        foreach (var delay in LeakedDelays(context, invocation, method))
        {
            yield return context.Report(RuleCatalog.CancellationSourceLeak, delay, "Task.Delay timer (and its token registration) is not cancelled when the other task wins the WhenAny race; it lives until it elapses or the passed token fires.");
        }

        var inScope = TokenInScope(context, invocation);
        foreach (var argument in invocation.ArgumentList.Arguments.Where(argument => IsNoneOrDefaultToken(context, argument.Expression) && !HasExplanatoryComment(argument)))
        {
            if (inScope is not null)
            {
                yield return context.Report(RuleCatalog.CancellationTokenReplaced, argument, $"'{inScope}' is in scope but CancellationToken.None/default is passed to {method.Name}.");
            }
            else if (InRequestScopedClass(context, invocation))
            {
                yield return context.Report(RuleCatalog.RequestCancellationDropped, argument, $"CancellationToken.None is passed to {method.Name} inside a controller; HttpContext.RequestAborted is available.", Confidence.Medium);
            }
        }

        if (!HasTokenArgument(context, invocation) && MissingTokenParameter(method) && ForwardingFinding(context, invocation, method, inScope) is { } finding)
        {
            yield return finding;
        }
    }

    private static Finding? ForwardingFinding(TreeContext context, InvocationExpressionSyntax invocation, IMethodSymbol method, string? inScope) =>
        inScope is null
            ? null
            : context.Report(RuleCatalog.MissingCancellationForwarding, invocation, $"'{inScope}' is in scope but {method.Name} is called without a CancellationToken although a cancellable overload exists.");

    // One finding per controller, not per action: the fix (bind RequestAborted via a token parameter) is the same everywhere and per-action reports bury the signal.
    private static IEnumerable<Finding> AnalyzeControllerActions(TreeContext context, TypeDeclarationSyntax type)
    {
        if (!AsyncTypes.DerivesFrom(context.Model.GetDeclaredSymbol(type), context.Types.ControllerBase))
        {
            yield break;
        }

        var actions = type.Members.OfType<MethodDeclarationSyntax>()
            .Where(method => IsUncancellableAction(context, method))
            .Select(method => $"{method.Identifier.ValueText} (line {method.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1})")
            .ToList();
        if (actions.Count > 0)
        {
            yield return context.Report(RuleCatalog.RequestCancellationDropped, type.Identifier.Span, $"{actions.Count} public async action(s) take no CancellationToken but call APIs with a cancellable overload, so client disconnects cannot stop the work: {string.Join(", ", actions)}.");
        }
    }

    private static bool IsUncancellableAction(TreeContext context, MethodDeclarationSyntax method) =>
        method.Modifiers.Any(SyntaxKind.PublicKeyword)
        && method.Modifiers.Any(SyntaxKind.AsyncKeyword)
        && !method.ParameterList.Parameters.Any(parameter => context.Model.GetDeclaredSymbol(parameter) is { } symbol && AsyncTypes.Is(context.Types.CancellationToken, symbol.Type))
        && method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
            context.Model.GetSymbolInfo(call).Symbol is IMethodSymbol callee && !HasTokenArgument(context, call) && MissingTokenParameter(callee));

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

    private static bool InRequestScopedClass(TreeContext context, SyntaxNode node) =>
        node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } type
        && AsyncTypes.DerivesFrom(context.Model.GetDeclaredSymbol(type), context.Types.ControllerBase);

    // Safe only when the delay is cancelled through a local CancellationTokenSource that the method cancels; a caller-supplied token keeps the timer alive.
    private static IEnumerable<InvocationExpressionSyntax> LeakedDelays(TreeContext context, InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        if (method is not { Name: nameof(Task.WhenAny) } || !AsyncTypes.Is(context.Types.Task, method.ContainingType))
        {
            yield break;
        }

        var body = invocation.Ancestors().FirstOrDefault(node => node is BaseMethodDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
        foreach (var delay in invocation.ArgumentList.Arguments.Select(argument => DelayOf(context, argument.Expression)).OfType<InvocationExpressionSyntax>())
        {
            if (!IsCancelledByLocalSource(context, delay, body))
            {
                yield return delay;
            }
        }
    }

    private static InvocationExpressionSyntax? DelayOf(TreeContext context, ExpressionSyntax expression)
    {
        if (expression is IdentifierNameSyntax
            && context.Model.GetSymbolInfo(expression).Symbol is ILocalSymbol { DeclaringSyntaxReferences: [{ } reference] }
            && reference.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } initializer })
        {
            expression = initializer;
        }

        return expression is InvocationExpressionSyntax call
            && context.Model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: nameof(Task.Delay) } delay
            && AsyncTypes.Is(context.Types.Task, delay.ContainingType)
                ? call
                : null;
    }

    private static bool IsCancelledByLocalSource(TreeContext context, InvocationExpressionSyntax delay, SyntaxNode? body)
    {
        var tokenArgument = delay.ArgumentList.Arguments.Select(argument => argument.Expression).FirstOrDefault(expression => AsyncTypes.Is(context.Types.CancellationToken, context.Model.GetTypeInfo(expression).Type));
        if (tokenArgument is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: nameof(CancellationTokenSource.Token), Expression: { } source }
            || context.Model.GetSymbolInfo(source).Symbol is not ILocalSymbol local
            || body is null)
        {
            return false;
        }

        return body.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
            call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: nameof(CancellationTokenSource.Cancel) or nameof(CancellationTokenSource.CancelAsync) } access
            && SymbolEqualityComparer.Default.Equals(context.Model.GetSymbolInfo(access.Expression).Symbol, local));
    }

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
