using System.Runtime.CompilerServices;
using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class BlockingRulePack : IRulePack
{
    private static readonly string[] CandidateNames =
    [
        nameof(Task<int>.Result),
        nameof(Task.Wait),
        nameof(Task.WaitAll),
        nameof(Task.WaitAny),
        nameof(TaskAwaiter.GetResult),
    ];

    public AuditProfile Profile => AuditProfile.Blocking;

    public IEnumerable<Finding> Analyze(TreeContext context)
    {
        foreach (var name in context.Root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => CandidateNames.Contains(name.Identifier.ValueText)))
        {
            if (!IsInsideNameof(context, name) && Classify(context.Types, context.Model.GetSymbolInfo(name).Symbol) is { } rule && !IsCompletedBefore(context, name, rule))
            {
                yield return context.Report(rule, ExpressionOf(name), ReasonFor(rule));
            }
        }
    }

    // nameof(Task.Result) names the member; it never executes a blocking call.
    private static bool IsInsideNameof(TreeContext context, SyntaxNode node) =>
        node.Ancestors().OfType<InvocationExpressionSyntax>().Any(invocation =>
            invocation.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" } && context.Model.GetSymbolInfo(invocation).Symbol is null && context.Model.GetConstantValue(invocation).HasValue);

    private static RuleInfo? Classify(AsyncTypes types, ISymbol? symbol) => symbol switch
    {
        IPropertySymbol { Name: nameof(Task<int>.Result) } property when AsyncTypes.IsAny(types.TaskTypes, property.ContainingType) => RuleCatalog.BlockingResult,
        IMethodSymbol { Name: nameof(Task.Wait) or nameof(Task.WaitAll) or nameof(Task.WaitAny) } method when AsyncTypes.IsAny(types.TaskTypes, method.ContainingType) => RuleCatalog.BlockingWait,
        IMethodSymbol { Name: nameof(TaskAwaiter.GetResult) } method when AsyncTypes.IsAny(types.AwaiterTypes, method.ContainingType) => RuleCatalog.SyncOverAsyncUnwrap,
        _ => null,
    };

    private static string ReasonFor(RuleInfo rule) => rule.Id switch
    {
        RuleIds.BlockingResult => ".Result blocks the calling thread until the task completes.",
        RuleIds.BlockingWait => "Wait/WaitAll/WaitAny block the calling thread until the task(s) complete.",
        _ => "GetAwaiter().GetResult() blocks the calling thread until the task completes.",
    };

    // ponytail: only straight-line awaits in an enclosing block are recognised; add flow analysis if false positives matter.
    private static bool IsCompletedBefore(TreeContext context, IdentifierNameSyntax name, RuleInfo rule)
    {
        if (rule.Id != RuleIds.BlockingResult || name.Parent is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver })
        {
            return false;
        }

        var receiverSymbol = context.Model.GetSymbolInfo(receiver).Symbol;
        if (receiverSymbol is not (ILocalSymbol or IParameterSymbol))
        {
            return false;
        }

        var body = name.Ancestors().FirstOrDefault(node => node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
        return body is not null && body.DescendantNodes().OfType<AwaitExpressionSyntax>().Any(await =>
            await.Span.End <= name.SpanStart
            && DominatesUse(await, name)
            && AwaitCompletes(context, await.Expression, receiverSymbol));
    }

    private static bool DominatesUse(AwaitExpressionSyntax await, SyntaxNode use) =>
        await.Ancestors().OfType<StatementSyntax>().FirstOrDefault()?.Parent is BlockSyntax block && block.Span.Contains(use.Span);

    private static bool AwaitCompletes(TreeContext context, ExpressionSyntax operand, ISymbol? receiver)
    {
        operand = Unwrap(operand);
        if (SymbolEqualityComparer.Default.Equals(context.Model.GetSymbolInfo(operand).Symbol, receiver))
        {
            return true;
        }

        return operand is InvocationExpressionSyntax invocation
            && context.Model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: nameof(Task.WhenAll) } method
            && AsyncTypes.IsAny(context.Types.TaskTypes, method.ContainingType)
            && invocation.ArgumentList.Arguments
                .SelectMany(WhenAllOperands)
                .Any(expression => SymbolEqualityComparer.Default.Equals(context.Model.GetSymbolInfo(expression).Symbol, receiver));
    }

    private static IEnumerable<SyntaxNode> WhenAllOperands(ArgumentSyntax argument) =>
        argument.Expression is ImplicitArrayCreationExpressionSyntax or ArrayCreationExpressionSyntax or CollectionExpressionSyntax
            ? argument.Expression.DescendantNodes().OfType<IdentifierNameSyntax>()
            : [argument.Expression];

    private static ExpressionSyntax Unwrap(ExpressionSyntax operand) =>
        operand is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: nameof(Task.ConfigureAwait) } configure }
            ? configure.Expression
            : operand;

    private static ExpressionSyntax ExpressionOf(IdentifierNameSyntax name) => name.Parent switch
    {
        MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation } access when access.Name == name => invocation,
        MemberAccessExpressionSyntax access when access.Name == name => access,
        _ => name,
    };
}
