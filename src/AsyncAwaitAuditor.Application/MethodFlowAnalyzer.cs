using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Application;

public static class MethodFlowAnalyzer
{
    public static async Task<MethodFlow> AnalyzeAsync(WorkspaceSession session, IMethodSymbol method, CancellationToken cancellationToken)
    {
        var project = session.Solution.GetProject(method.ContainingAssembly) ?? throw new AuditException(ErrorCode.NoSource, $"{method.Name} is not declared in the loaded solution.");
        var syntax = method.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken)).OfType<MethodDeclarationSyntax>().FirstOrDefault()
            ?? throw new AuditException(ErrorCode.NoSource, $"{method.Name} has no method body in source.");
        var compilation = (await project.GetCompilationAsync(cancellationToken))!;
        var types = new AsyncTypes(compilation);
        var model = compilation.GetSemanticModel(syntax.SyntaxTree);

        var steps = syntax.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(call => (Call: call, Callee: model.GetSymbolInfo(call, cancellationToken).Symbol as IMethodSymbol))
            .Where(pair => pair.Callee is not null && IsAsyncRelevant(pair.Call, pair.Callee, types))
            .Select(pair => new FlowStep(
                pair.Call.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                CallChainTracer.Classify(pair.Call),
                $"{pair.Callee!.ContainingType.Name}.{pair.Callee.Name}",
                CallChainTracer.PassesToken(pair.Call, model, types),
                pair.Call.Ancestors().TakeWhile(ancestor => ancestor != syntax).Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
            .ToList();

        var span = syntax.GetLocation().GetLineSpan();
        var (first, last) = (span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1);
        var path = Path.GetRelativePath(session.SolutionDirectory, span.Path).Replace('\\', '/');
        var all = await AuditService.AnalyzeAsync(session, Enum.GetValues<AuditProfile>(), includeTestCode: true, cancellationToken);
        var findings = all.Where(finding => finding.Location.Path == path && finding.Location.StartLine >= first && finding.Location.StartLine <= last).ToList();
        return new MethodFlow(CallChainTracer.Describe(method, types, session.SolutionDirectory), steps, findings, session.WorkspaceWarning());
    }

    // Only calls that return a task, or block on one, tell the async story; plain sync calls are noise.
    private static bool IsAsyncRelevant(InvocationExpressionSyntax call, IMethodSymbol callee, AsyncTypes types) =>
        types.IsTaskLike(callee.ReturnType) || CallChainTracer.Classify(call) == CallStyle.Blocking;
}
