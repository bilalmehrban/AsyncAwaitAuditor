namespace AsyncAwaitAuditor.Mcp;

public static class ServerInstructions
{
    public const string Text = """
        AsyncAwaitAuditor: read-only Roslyn async/await analysis. Flow: load_solution -> sessionId -> other tools.
        Errors: {"error": Code, "message"}; codes InvalidArgument, SymbolNotFound (DidYouMean), AmbiguousMatch (Candidates), FileNotFound, NoSource, StaleSession (reload), WorkspaceIncomplete, AnalysisTimeout.
        Lists: count, totalFound, truncated, limit; page with offset. Null/false fields are omitted; absent confidence = high, absent sourceKind = production.
        workspaceWarning means the workspace is incomplete: empty results are not proof of clean code.
        Findings are semantically confirmed blocking facts, not proof of deadlock; call context is not classified yet.
        """;
}
