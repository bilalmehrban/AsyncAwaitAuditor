using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class ConcurrencyRulePack : IRulePack
{
    private const string ContinueWithMethod = "ContinueWith";
    private static readonly string[] TaskBlockingMembers = [nameof(Task<int>.Result), nameof(Task.Wait), "GetResult", nameof(Task.WaitAll), nameof(Task.WaitAny)];
    private static readonly string[] BlockingCollectionMembers = ["Take", "GetConsumingEnumerable"];

    public AuditProfile Profile => AuditProfile.Concurrency;

    public IEnumerable<Finding> Analyze(TreeContext context)
    {
        foreach (var node in context.Root.DescendantNodes())
        {
            var findings = node switch
            {
                InvocationExpressionSyntax invocation => AnalyzeInvocation(context, invocation),
                MethodDeclarationSyntax { Modifiers: var modifiers } method when modifiers.Any(SyntaxKind.AsyncKeyword) => AnalyzeLockAcrossAwait(context, method),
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
            return [];
        }

        if (method.Name == nameof(Task.Run) && AsyncTypes.Is(context.Types.Task, method.ContainingType))
        {
            return invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression switch
            {
                AnonymousFunctionExpressionSyntax lambda => AnalyzeTaskRun(context, invocation, lambda),
                { } methodGroup => AnalyzeMethodGroup(context, invocation, methodGroup),
                _ => [],
            };
        }

        return method.Name == ContinueWithMethod && context.Types.IsTaskLike(method.ContainingType) ? [ContinueWithFinding(context, invocation)] : [];
    }

    private static Finding ContinueWithFinding(TreeContext context, InvocationExpressionSyntax invocation)
    {
        var needsExtras = invocation.ArgumentList.Arguments.Count > 1;
        return context.Report(
            RuleCatalog.ContinueWithMisuse,
            invocation,
            needsExtras ? "ContinueWith with scheduler, options or state arguments; advisory: confirm they are needed before converting to await." : "ContinueWith where await preserves exceptions, context and cancellation.",
            severity: needsExtras ? Severity.Low : null);
    }

    private static IEnumerable<Finding> AnalyzeTaskRun(TreeContext context, InvocationExpressionSyntax invocation, AnonymousFunctionExpressionSyntax lambda)
    {
        var body = OwnNodes(lambda.Body).ToList();
        var isAsync = lambda.AsyncKeyword.RawKind != 0;

        if (!isAsync && IsTrivial(context, lambda.Body))
        {
            yield return context.Report(RuleCatalog.TaskRunTrivialWork, invocation, "Task.Run wraps a trivial expression; a thread-pool hop costs more than the work.");
        }

        if (!isAsync && BlockingLoopCall(context, body) is { } blocking)
        {
            yield return context.Report(RuleCatalog.TaskRunBlockingLoop, invocation, $"Task.Run runs a loop that blocks on {blocking}, parking a pool thread for its whole lifetime.");
        }

        if (IsAlreadyAsyncOnRequestPath(context, invocation, lambda, body))
        {
            yield return context.Report(RuleCatalog.TaskRunOnRequestPath, invocation, "Task.Run wraps work that is already asynchronous on a request path; it adds a thread hop and no capacity.");
        }
    }

    // Task.Run(ProcessQueue): only a same-tree, synchronous target can be judged; anything else stays unreported.
    private static IEnumerable<Finding> AnalyzeMethodGroup(TreeContext context, InvocationExpressionSyntax invocation, ExpressionSyntax methodGroup)
    {
        if (context.Model.GetSymbolInfo(methodGroup).Symbol is IMethodSymbol { DeclaringSyntaxReferences: [{ } reference] }
            && reference.GetSyntax() is MethodDeclarationSyntax { Body: { } body } target
            && reference.SyntaxTree == context.Tree
            && !target.Modifiers.Any(SyntaxKind.AsyncKeyword)
            && BlockingLoopCall(context, OwnNodes(body).ToList()) is { } blocking)
        {
            yield return context.Report(RuleCatalog.TaskRunBlockingLoop, invocation, $"Task.Run runs {target.Identifier.ValueText}, a loop that blocks on {blocking}, parking a pool thread for its whole lifetime.");
        }
    }

    private static IEnumerable<SyntaxNode> OwnNodes(SyntaxNode body) =>
        body.DescendantNodesAndSelf(node => node == body || node is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax);

    private static bool IsTrivial(TreeContext context, CSharpSyntaxNode body)
    {
        var expression = body is BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } returned }] } ? returned : body as ExpressionSyntax;
        if (expression is null)
        {
            return false;
        }

        return OwnNodes(expression).All(node => node switch
        {
            BaseObjectCreationExpressionSyntax or AwaitExpressionSyntax or QueryExpressionSyntax or ElementAccessExpressionSyntax or AnonymousFunctionExpressionSyntax => false,
            InvocationExpressionSyntax or MemberAccessExpressionSyntax => context.Model.GetSymbolInfo(node).Symbol is { } symbol && IsTrivialSymbol(context, symbol),
            _ => true,
        });
    }

    private static bool IsTrivialSymbol(TreeContext context, ISymbol symbol) => symbol switch
    {
        IFieldSymbol or ILocalSymbol or IParameterSymbol or INamespaceOrTypeSymbol => true,
        IMethodSymbol or IPropertySymbol => AsyncTypes.IsAny(context.Types.TrivialWorkTypes, symbol.ContainingType),
        _ => false,
    };

    private static string? BlockingLoopCall(TreeContext context, List<SyntaxNode> nodes)
    {
        foreach (var call in nodes.OfType<InvocationExpressionSyntax>())
        {
            if (call.Ancestors().Any(ancestor => ancestor is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or ForEachStatementSyntax)
                && context.Model.GetSymbolInfo(call).Symbol is IMethodSymbol method
                && BlockingMember(context, method) is { } description)
            {
                return description;
            }
        }

        return null;
    }

    private static string? BlockingMember(TreeContext context, IMethodSymbol method)
    {
        var owner = method.ContainingType;
        return method.Name switch
        {
            nameof(Thread.Sleep) when AsyncTypes.Is(context.Types.Thread, owner) => "Thread.Sleep",
            "WaitOne" when AsyncTypes.DerivesFrom(owner, context.Types.WaitHandle) => "WaitHandle.WaitOne",
            nameof(SemaphoreSlim.Wait) when AsyncTypes.Is(context.Types.SemaphoreSlim, owner) => "SemaphoreSlim.Wait",
            var name when BlockingCollectionMembers.Contains(name) && AsyncTypes.Is(context.Types.BlockingCollection, owner) => $"BlockingCollection.{name}",
            _ => null,
        };
    }

    private static bool IsAlreadyAsyncOnRequestPath(TreeContext context, InvocationExpressionSyntax invocation, AnonymousFunctionExpressionSyntax lambda, List<SyntaxNode> body)
    {
        if (invocation.Parent is not (AwaitExpressionSyntax or ReturnStatementSyntax or ArrowExpressionClauseSyntax)
            || !OnRequestPath(context, invocation)
            || body.Any(node => node is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or ForEachStatementSyntax)
            || BlocksOnTask(context, body))
        {
            return false;
        }

        return lambda.AsyncKeyword.RawKind != 0
            ? body.Any(node => node is AwaitExpressionSyntax)
            : lambda.Body is InvocationExpressionSyntax call && context.Types.IsTaskLike(context.Model.GetTypeInfo(call).Type);
    }

    private static bool OnRequestPath(TreeContext context, SyntaxNode node) =>
        node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } method
        && (AsyncTypes.DerivesFrom(context.Model.GetDeclaredSymbol(method)?.ContainingType, context.Types.ControllerBase)
            || method.ParameterList.Parameters.Any(parameter => context.Model.GetDeclaredSymbol(parameter) is { } symbol && AsyncTypes.IsAny(context.Types.RequestScopedTypes, symbol.Type)));

    // Task.Run around sync-over-async is the blocking rules' territory; do not report it twice.
    private static bool BlocksOnTask(TreeContext context, List<SyntaxNode> nodes) =>
        nodes.OfType<MemberAccessExpressionSyntax>().Any(access =>
            TaskBlockingMembers.Contains(access.Name.Identifier.ValueText)
            && context.Model.GetSymbolInfo(access).Symbol?.ContainingType is { } owner
            && (context.Types.IsTaskLike(owner) || AsyncTypes.IsAny(context.Types.AwaiterTypes, owner)));

    private static IEnumerable<Finding> AnalyzeLockAcrossAwait(TreeContext context, MethodDeclarationSyntax method)
    {
        var nodes = OwnNodes(method).ToList();
        var calls = nodes.OfType<InvocationExpressionSyntax>().Select(call => (Call: call, Method: context.Model.GetSymbolInfo(call).Symbol as IMethodSymbol)).Where(pair => pair.Method is not null).ToList();
        var awaits = nodes.OfType<AwaitExpressionSyntax>().ToList();
        var exits = calls.Where(pair => IsLockExit(context, pair.Method!)).Select(pair => pair.Call.SpanStart).ToList();

        foreach (var (call, lockMethod) in calls.Where(pair => IsLockEnter(context, pair.Call, pair.Method!)))
        {
            var exit = exits.Where(start => start > call.Span.End).DefaultIfEmpty(int.MaxValue).Min();
            if (awaits.Any(await => await.SpanStart > call.Span.End && await.SpanStart < exit))
            {
                yield return context.Report(RuleCatalog.LockAcrossAwait, call, $"{lockMethod!.ContainingType.Name}.{lockMethod.Name} is held across an await; the continuation may resume on another thread, so the release fails or the lock stays held.", exit == int.MaxValue ? Confidence.Medium : null);
            }
        }
    }

    // WaitOne is declared on WaitHandle, so the receiver's own type tells a Mutex from other handles.
    private static bool IsLockEnter(TreeContext context, InvocationExpressionSyntax call, IMethodSymbol method) =>
        method.Name is nameof(Monitor.Enter) or nameof(Monitor.TryEnter) && AsyncTypes.Is(context.Types.Monitor, method.ContainingType)
        || method.Name == "WaitOne" && call.Expression is MemberAccessExpressionSyntax receiver && AsyncTypes.Is(context.Types.Mutex, context.Model.GetTypeInfo(receiver.Expression).Type);

    private static bool IsLockExit(TreeContext context, IMethodSymbol method) =>
        method.Name == nameof(Monitor.Exit) && AsyncTypes.Is(context.Types.Monitor, method.ContainingType)
        || method.Name == nameof(Mutex.ReleaseMutex) && AsyncTypes.Is(context.Types.Mutex, method.ContainingType);
}
