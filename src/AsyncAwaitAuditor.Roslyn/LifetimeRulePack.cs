using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class LifetimeRulePack : IRulePack
{
    private const string ReleaseMethod = "Release";

    private static readonly string[] AcquireMethods = [nameof(SemaphoreSlim.WaitAsync), nameof(SemaphoreSlim.Wait)];

    public AuditProfile Profile => AuditProfile.Lifetime;

    public IEnumerable<Finding> Analyze(TreeContext context)
    {
        foreach (var node in context.Root.DescendantNodes())
        {
            var findings = node switch
            {
                InvocationExpressionSyntax invocation => DetachedCapture(context, invocation).Concat(SemaphoreAcquire(context, invocation)),
                ReturnStatementSyntax returnStatement => OutlivedResource(context, returnStatement),
                _ => [],
            };
            foreach (var finding in findings)
            {
                yield return finding;
            }
        }
    }

    private static IEnumerable<Finding> DetachedCapture(TreeContext context, InvocationExpressionSyntax invocation)
    {
        if (context.Model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
            || !IsDetachingApi(context.Types, method)
            || !(TaskConsumptionRulePack.IsValueDropped(context, invocation) || IsExplicitDiscard(invocation))
            || invocation.ArgumentList.Arguments.Select(argument => argument.Expression).OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault() is not { } lambda)
        {
            yield break;
        }

        var reported = new HashSet<string>();
        foreach (var access in lambda.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Where(access => IsAccessorHttpContext(context, access)))
        {
            if (reported.Add(RuleIds.HttpContextCapture + access.ToString()))
            {
                yield return context.Report(RuleCatalog.HttpContextCapture, access, $"IHttpContextAccessor.HttpContext is read inside work that outlives the request ({method.Name} result is not awaited); it is null or stale by then.", Confidence.Medium);
            }
        }

        foreach (var name in lambda.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (CapturedType(context, name, lambda) is not { } type)
            {
                continue;
            }

            var rule = AsyncTypes.IsAny(context.Types.RequestScopedTypes, type) ? RuleCatalog.HttpContextCapture
                : AsyncTypes.DerivesFrom(type, context.Types.DbContext) ? RuleCatalog.DetachedScopedCapture
                : null;
            if (rule is not null && reported.Add(rule.Id + name.Identifier.ValueText))
            {
                yield return context.Report(rule, name, $"'{name.Identifier.ValueText}' ({type.Name}) is captured by work that outlives the request: {method.Name} result is not awaited.");
            }
        }
    }

    private static bool IsAccessorHttpContext(TreeContext context, MemberAccessExpressionSyntax access) =>
        access.Name.Identifier.ValueText == "HttpContext"
        && context.Model.GetSymbolInfo(access).Symbol is IPropertySymbol { ContainingType: { } owner }
        && (AsyncTypes.Is(context.Types.HttpContextAccessor, owner) || owner.AllInterfaces.Any(@interface => AsyncTypes.Is(context.Types.HttpContextAccessor, @interface)));

    private static bool IsDetachingApi(AsyncTypes types, IMethodSymbol method) => method switch
    {
        { Name: nameof(Task.Run) } => AsyncTypes.Is(types.Task, method.ContainingType),
        { Name: nameof(TaskFactory.StartNew) } => AsyncTypes.Is(types.TaskFactory, method.ContainingType),
        { Name: nameof(ThreadPool.QueueUserWorkItem) or nameof(ThreadPool.UnsafeQueueUserWorkItem) } => AsyncTypes.Is(types.ThreadPool, method.ContainingType),
        _ => false,
    };

    private static bool IsExplicitDiscard(InvocationExpressionSyntax invocation) =>
        invocation.Parent is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "_" } };

    private static INamedTypeSymbol? CapturedType(TreeContext context, IdentifierNameSyntax name, SyntaxNode lambda)
    {
        var symbol = context.Model.GetSymbolInfo(name).Symbol;
        var declaredInside = symbol?.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == lambda.SyntaxTree && lambda.Span.Contains(reference.Span)) == true;
        if (declaredInside)
        {
            return null;
        }

        return symbol switch
        {
            ILocalSymbol local => local.Type as INamedTypeSymbol,
            IParameterSymbol parameter => parameter.Type as INamedTypeSymbol,
            IFieldSymbol field => field.Type as INamedTypeSymbol,
            IPropertySymbol { IsStatic: false } property when name.Parent is not MemberAccessExpressionSyntax access || access.Name != name || access.Expression is ThisExpressionSyntax => property.Type as INamedTypeSymbol,
            _ => null,
        };
    }

    private static IEnumerable<Finding> SemaphoreAcquire(TreeContext context, InvocationExpressionSyntax invocation)
    {
        if (context.Model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { } method
            || !AcquireMethods.Contains(method.Name)
            || !AsyncTypes.Is(context.Types.SemaphoreSlim, method.ContainingType)
            || invocation.Expression is not MemberAccessExpressionSyntax { Expression: { } receiver }
            || !IsStatementWithUnusedResult(invocation)
            || context.Model.GetSymbolInfo(receiver).Symbol is not { } semaphore)
        {
            yield break;
        }

        var body = invocation.Ancestors().FirstOrDefault(node => node is BaseMethodDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);
        var releases = body?.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => context.Model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: ReleaseMethod } release
                && AsyncTypes.Is(context.Types.SemaphoreSlim, release.ContainingType)
                && call.Expression is MemberAccessExpressionSyntax access
                && SymbolEqualityComparer.Default.Equals(context.Model.GetSymbolInfo(access.Expression).Symbol, semaphore))
            .ToList() ?? [];
        if (releases.Count > 0 && !releases.Any(release => release.Ancestors().OfType<FinallyClauseSyntax>().Any()))
        {
            yield return context.Report(RuleCatalog.SemaphoreNotReleasedInFinally, invocation, "Release is not in a finally block: an exception between acquire and release leaves the semaphore held forever.", Confidence.Medium);
        }
    }

    private static bool IsStatementWithUnusedResult(InvocationExpressionSyntax invocation) =>
        (invocation.Parent is AwaitExpressionSyntax await ? await.Parent : invocation.Parent) is ExpressionStatementSyntax;

    private static IEnumerable<Finding> OutlivedResource(TreeContext context, ReturnStatementSyntax returnStatement)
    {
        if (returnStatement.Expression is not InvocationExpressionSyntax invocation
            || returnStatement.Ancestors().FirstOrDefault(node => node is MethodDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax) is not MethodDeclarationSyntax method
            || context.Model.GetDeclaredSymbol(method) is not { IsAsync: false }
            || !context.Types.IsTaskLike(context.Model.GetTypeInfo(invocation).Type))
        {
            yield break;
        }

        var used = invocation.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Select(name => context.Model.GetSymbolInfo(name).Symbol).OfType<ILocalSymbol>().ToHashSet(SymbolEqualityComparer.Default);
        foreach (var owned in UsingResources(returnStatement).Select(declarator => context.Model.GetDeclaredSymbol(declarator)).Where(symbol => symbol is not null && used.Contains(symbol)))
        {
            yield return context.Report(RuleCatalog.OperationOutlivesResource, returnStatement, $"'{owned!.Name}' is disposed when the method returns, but the returned task may still be using it.");
            yield break;
        }
    }

    private static IEnumerable<VariableDeclaratorSyntax> UsingResources(ReturnStatementSyntax returnStatement)
    {
        foreach (var ancestor in returnStatement.Ancestors().TakeWhile(node => node is not BaseMethodDeclarationSyntax))
        {
            switch (ancestor)
            {
                case UsingStatementSyntax { Declaration: { } declaration }:
                    foreach (var declarator in declaration.Variables)
                    {
                        yield return declarator;
                    }

                    break;
                case BlockSyntax block:
                    foreach (var declarator in block.Statements.TakeWhile(statement => statement.Span.End <= returnStatement.SpanStart).OfType<LocalDeclarationStatementSyntax>().Where(statement => statement.UsingKeyword.RawKind != 0).SelectMany(statement => statement.Declaration.Variables))
                    {
                        yield return declarator;
                    }

                    break;
            }
        }
    }
}
