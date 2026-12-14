using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Application;

public static class TraceService
{
    public static async Task<CallChain> TraceAsync(WorkspaceSession session, string method, CallDirection direction, int maxDepth, CancellationToken cancellationToken) =>
        await CallChainTracer.TraceAsync(session, await SymbolResolver.ResolveMethodAsync(session, method, cancellationToken), direction, maxDepth, cancellationToken);

    public static async Task<MethodFlow> FlowAsync(WorkspaceSession session, string method, CancellationToken cancellationToken) =>
        await MethodFlowAnalyzer.AnalyzeAsync(session, await SymbolResolver.ResolveMethodAsync(session, method, cancellationToken), cancellationToken);
}
