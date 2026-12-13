using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class TaskConsumptionRulePack : IRulePack
{
    public AuditProfile Profile => AuditProfile.TaskConsumption;

    public IEnumerable<Finding> Analyze(TreeContext context)
    {
        foreach (var node in context.Root.DescendantNodes())
        {
            var finding = node switch
            {
                MethodDeclarationSyntax or LocalFunctionStatementSyntax => AsyncVoid(context, node),
                AnonymousFunctionExpressionSyntax lambda => AsyncLambdaOverVoidDelegate(context, lambda),
                InvocationExpressionSyntax invocation => DroppedCall(context, invocation),
                BaseObjectCreationExpressionSyntax creation => InlineContinuationSource(context, creation),
                AssignmentExpressionSyntax assignment => DiscardedAssignment(context, assignment),
                VariableDeclaratorSyntax declarator => UnusedTaskLocal(context, declarator),
                _ => null,
            };
            if (finding is not null)
            {
                yield return finding;
            }
        }
    }

    private static Finding? InlineContinuationSource(TreeContext context, BaseObjectCreationExpressionSyntax creation)
    {
        if (!AsyncTypes.IsAny(context.Types.TaskCompletionSources, context.Model.GetTypeInfo(creation).Type as INamedTypeSymbol))
        {
            return null;
        }

        var options = creation.ArgumentList?.Arguments
            .Select(argument => argument.Expression)
            .FirstOrDefault(expression => AsyncTypes.Is(context.Types.TaskCreationOptions, context.Model.GetTypeInfo(expression).Type));
        var flagged = options is null || (context.Model.GetConstantValue(options) is { HasValue: true, Value: { } value } && (Convert.ToInt32(value) & (int)TaskCreationOptions.RunContinuationsAsynchronously) == 0);
        return flagged ? context.Report(RuleCatalog.TaskCompletionSourceInline, creation, "Continuations of this task run synchronously on the thread that completes it, which can stall that thread or cause re-entrancy.") : null;
    }

    private static Finding? AsyncVoid(TreeContext context, SyntaxNode node)
    {
        if (context.Model.GetDeclaredSymbol(node) is not IMethodSymbol { IsAsync: true, ReturnsVoid: true } method || IsEventHandlerShape(context.Types, method.Parameters))
        {
            return null;
        }

        var dictated = method.IsOverride || method.ExplicitInterfaceImplementations.Length > 0 || ImplementsInterfaceMember(method);
        var (modifiers, returnType, parameters) = node switch
        {
            MethodDeclarationSyntax m => (m.Modifiers, m.ReturnType.SpanStart, m.ParameterList.Span.End),
            LocalFunctionStatementSyntax l => (l.Modifiers, l.ReturnType.SpanStart, l.ParameterList.Span.End),
            _ => throw new InvalidOperationException("Unexpected node."),
        };
        var start = modifiers.Count > 0 ? modifiers[0].SpanStart : returnType;
        return context.Report(
            RuleCatalog.AsyncVoid,
            TextSpan.FromBounds(start, parameters),
            dictated ? "async void method; the signature is dictated by a base or interface member, so the fix may need an API change." : "async void method: exceptions cannot be awaited or caught by callers and can crash the process.",
            dictated ? Confidence.Medium : null);
    }

    private static bool ImplementsInterfaceMember(IMethodSymbol method) =>
        method.ContainingType.AllInterfaces.Any(@interface => @interface.GetMembers(method.Name).Any(member => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method)));

    private static bool IsEventHandlerShape(AsyncTypes types, IReadOnlyList<IParameterSymbol> parameters) =>
        parameters is [{ Type.SpecialType: SpecialType.System_Object }, { } args] && AsyncTypes.DerivesFrom(args.Type, types.EventArgs);

    private static Finding? AsyncLambdaOverVoidDelegate(TreeContext context, AnonymousFunctionExpressionSyntax lambda)
    {
        if (!lambda.Modifiers.Any(SyntaxKind.AsyncKeyword)
            || context.Model.GetSymbolInfo(lambda).Symbol is not IMethodSymbol { ReturnsVoid: true } symbol
            || IsEventHandlerShape(context.Types, symbol.Parameters))
        {
            return null;
        }

        var headEnd = lambda switch
        {
            LambdaExpressionSyntax l => l.ArrowToken.Span.End,
            AnonymousMethodExpressionSyntax a => a.DelegateKeyword.Span.End,
            _ => lambda.Span.End,
        };
        return context.Report(RuleCatalog.AsyncLambdaVoidDelegate, TextSpan.FromBounds(lambda.SpanStart, headEnd), "async lambda converted to a delegate that returns void: it compiles to async void and an unhandled exception can crash the process.");
    }

    private static Finding? DroppedCall(TreeContext context, InvocationExpressionSyntax invocation)
    {
        if (!IsValueDropped(context, invocation))
        {
            return null;
        }

        var (method, exact) = TaskCall(context, invocation);
        if (method is null)
        {
            return null;
        }

        var rule = RuleFor(context.Types, method);
        var reason = rule.Id == RuleIds.FireAndForget
            ? $"Task from {method.Name} is dropped: it runs unobserved, so failures and shutdown are not handled."
            : $"Task returned by {method.Name} is dropped, not awaited, returned or stored.";
        return Report(context, rule, invocation, reason, exact, supervised: rule.Id == RuleIds.FireAndForget && HasCatchAll(invocation));
    }

    private static Finding? DiscardedAssignment(TreeContext context, AssignmentExpressionSyntax assignment)
    {
        if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || context.Model.GetSymbolInfo(assignment.Left).Symbol is not IDiscardSymbol)
        {
            return null;
        }

        var (method, exact) = assignment.Right is InvocationExpressionSyntax call ? TaskCall(context, call) : (null, true);
        if (method is null && !context.Types.IsTaskLike(context.Model.GetTypeInfo(assignment.Right).Type))
        {
            return null;
        }

        var rule = method is not null && IsAggregate(context.Types, method) ? RuleCatalog.AggregateNotObserved : RuleCatalog.FireAndForget;
        return Report(context, rule, assignment, "Task explicitly discarded: it runs unobserved, so failures and shutdown are not handled.", exact, HasCatchAll(assignment.Right));
    }

    private static Finding? UnusedTaskLocal(TreeContext context, VariableDeclaratorSyntax declarator)
    {
        if (declarator.Initializer?.Value is not InvocationExpressionSyntax initializer
            || declarator.Parent?.Parent is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }
            || context.Model.GetDeclaredSymbol(declarator) is not ILocalSymbol local)
        {
            return null;
        }

        var (method, exact) = TaskCall(context, initializer);
        if (method is null)
        {
            return null;
        }

        var scope = declarator.Ancestors().OfType<BlockSyntax>().FirstOrDefault();
        var used = scope is not null && scope.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name =>
            name.Identifier.ValueText == local.Name && SymbolEqualityComparer.Default.Equals(context.Model.GetSymbolInfo(name).Symbol, local));
        return used || scope is null
            ? null
            : Report(context, RuleFor(context.Types, method), declarator, $"Task from {method.Name} is stored in '{local.Name}' but never awaited, returned or observed.", exact, supervised: false);
    }

    private static (IMethodSymbol? Method, bool Exact) TaskCall(TreeContext context, InvocationExpressionSyntax invocation)
    {
        var (methods, exact) = context.ResolveCalls(invocation);
        return methods.Count > 0 && methods.All(method => context.Types.IsTaskLike(method.ReturnType)) ? (methods[0], exact) : (null, exact);
    }

    private static Finding Report(TreeContext context, RuleInfo rule, SyntaxNode node, string reason, bool exact, bool supervised) =>
        context.Report(
            rule,
            node,
            exact ? reason : reason + " (callee inferred from overload candidates because the workspace has compile errors)",
            exact && !supervised ? null : Confidence.Medium);

    private static RuleInfo RuleFor(AsyncTypes types, IMethodSymbol method) => method switch
    {
        _ when IsAggregate(types, method) => RuleCatalog.AggregateNotObserved,
        { Name: nameof(Task.Run) } when Is(types.Task, method.ContainingType) => RuleCatalog.FireAndForget,
        { Name: nameof(TaskFactory.StartNew) } when Is(types.TaskFactory, method.ContainingType) => RuleCatalog.FireAndForget,
        _ => RuleCatalog.DiscardedTask,
    };

    private static bool IsAggregate(AsyncTypes types, IMethodSymbol method) =>
        method is { Name: nameof(Task.WhenAll) or nameof(Task.WhenAny) } && Is(types.Task, method.ContainingType);

    private static bool Is(INamedTypeSymbol? expected, INamedTypeSymbol type) => AsyncTypes.Is(expected, type);

    internal static bool IsValueDropped(TreeContext context, InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = invocation;
        if (node.Parent is ConditionalAccessExpressionSyntax access && access.WhenNotNull == node)
        {
            node = access;
        }

        return node.Parent switch
        {
            ExpressionStatementSyntax => true,
            ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax method } => context.Model.GetDeclaredSymbol(method) is { ReturnsVoid: true, IsAsync: false },
            LambdaExpressionSyntax lambda when lambda.ExpressionBody == node => context.Model.GetSymbolInfo(lambda).Symbol is IMethodSymbol { ReturnsVoid: true, IsAsync: false },
            _ => false,
        };
    }

    private static bool HasCatchAll(SyntaxNode node) =>
        node.DescendantNodes().OfType<CatchClauseSyntax>().Any(clause => clause.Declaration is null || clause.Declaration.Type.ToString() is nameof(Exception) or "System.Exception");
}
