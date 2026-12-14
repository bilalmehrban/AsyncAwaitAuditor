using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Roslyn;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AsyncAwaitAuditor.Mcp;

[McpServerToolType]
public sealed class AnalysisTools(SolutionLoader loader, SessionStore sessions, ReportWriter reports)
{
    private const string SessionIdHint = "From load_solution; omit when the server was started with --solution";
    private static readonly AuditProfile[] DisposalProfiles = [AuditProfile.Lifetime, AuditProfile.Cancellation];
    private static readonly AuditProfile[] ConcurrencyProfiles = [AuditProfile.Concurrency, AuditProfile.TaskConsumption];
    private static readonly string[] DisposalRules = [RuleIds.OperationOutlivesResource, RuleIds.DisposableLeak, RuleIds.CancellationSourceLeak, RuleIds.SemaphoreNotReleasedInFinally];
    private static readonly string[] ConcurrencyRules = [RuleIds.TaskRunTrivialWork, RuleIds.TaskRunBlockingLoop, RuleIds.ContinueWithMisuse, RuleIds.LockAcrossAwait, RuleIds.TaskRunOnRequestPath, RuleIds.AggregateNotObserved, RuleIds.TaskCompletionSourceInline];

    [McpServerTool(Name = "get_solution_overview", ReadOnly = true), Description("Per-project frameworks and async inventory (async methods, async void, awaits, controllers).")]
    public Task<CallToolResult> GetSolutionOverview([Description(SessionIdHint)] string? sessionId = null, CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async token => await SolutionInsights.OverviewAsync(await sessions.ResolveAsync(sessionId), token), cancellationToken);

    [McpServerTool(Name = "find_async_methods", ReadOnly = true), Description("List async or Task-returning methods. kind: Any|Async|TaskReturning|AsyncVoid.")]
    public Task<CallToolResult> FindAsyncMethods(
        [Description(SessionIdHint)] string? sessionId = null,
        string? nameContains = null,
        string? kind = null,
        bool? acceptsCancellationToken = null,
        string? pathContains = null,
        int maxResults = 100,
        int offset = 0,
        bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async token => await SolutionInsights.FindMethodsAsync(
            await sessions.ResolveAsync(sessionId),
            new AsyncMethodQuery(nameContains, ToolArgs.Parse(kind, "kind", AsyncMethodKind.Any), acceptsCancellationToken, pathContains, maxResults, offset, includeTestCode),
            token), cancellationToken);

    [McpServerTool(Name = "trace_async_call_chain", ReadOnly = true), Description("Callers/callees of a method: nodes, edges with call style (Awaited|Returned|Blocking|Discarded|Other) and whether a CancellationToken is passed. method: Name, Type.Method or doc-comment ID.")]
    public Task<CallToolResult> TraceAsyncCallChain(
        string method,
        [Description(SessionIdHint)] string? sessionId = null,
        [Description("Callers|Callees|Both, default Both")] string? direction = null,
        [Description("1-6, default 3")] int maxDepth = 3,
        CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async token =>
        {
            var session = await sessions.ResolveAsync(sessionId);
            return await CallChainTracer.TraceAsync(session, await SymbolResolver.ResolveMethodAsync(session, method, token), ToolArgs.Parse(direction, "direction", CallDirection.Both), maxDepth, token);
        }, cancellationToken);

    [McpServerTool(Name = "analyze_method_async_flow", ReadOnly = true), Description("One method: ordered async call steps (style, token passed) plus findings located inside it.")]
    public Task<CallToolResult> AnalyzeMethodAsyncFlow(string method, [Description(SessionIdHint)] string? sessionId = null, CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async token =>
        {
            var session = await sessions.ResolveAsync(sessionId);
            return await MethodFlowAnalyzer.AnalyzeAsync(session, await SymbolResolver.ResolveMethodAsync(session, method, token), token);
        }, cancellationToken);

    [McpServerTool(Name = "analyze_async_disposal", ReadOnly = true), Description("Resource/task lifetime defects: task outliving using (009), undisposed disposables (041), CancellationTokenSource/timer leaks (026), SemaphoreSlim without finally (037).")]
    public Task<CallToolResult> AnalyzeAsyncDisposal(
        [Description(SessionIdHint)] string? sessionId = null,
        int maxFindings = 100,
        int offset = 0,
        bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        ToolArgs.FindAsync(sessions, sessionId, DisposalProfiles, new FindingsOptions(maxFindings, offset, includeTestCode, new FindingFilter(DisposalRules)), cancellationToken);

    [McpServerTool(Name = "analyze_task_concurrency", ReadOnly = true), Description("Concurrency defects: Task.Run misuse (022/023/045), ContinueWith (024), Monitor/Mutex across await (038), unobserved WhenAll/WhenAny (020), TaskCompletionSource inline continuations (025).")]
    public Task<CallToolResult> AnalyzeTaskConcurrency(
        [Description(SessionIdHint)] string? sessionId = null,
        int maxFindings = 100,
        int offset = 0,
        bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        ToolArgs.FindAsync(sessions, sessionId, ConcurrencyProfiles, new FindingsOptions(maxFindings, offset, includeTestCode, new FindingFilter(ConcurrencyRules)), cancellationToken);

    [McpServerTool(Name = "get_findings", ReadOnly = true), Description("Filter and page findings by rule, severity or path. Ids are stable within a session.")]
    public Task<CallToolResult> GetFindings(
        [Description(SessionIdHint)] string? sessionId = null,
        string[]? profiles = null,
        string[]? ruleIds = null,
        [Description("Critical|High|Medium|Low|Informational")] string[]? severities = null,
        string? pathContains = null,
        int maxFindings = 100,
        int offset = 0,
        bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        ToolArgs.FindAsync(
            sessions,
            sessionId,
            ToolArgs.ParseProfiles(profiles),
            new FindingsOptions(maxFindings, offset, includeTestCode, new FindingFilter(ruleIds, severities?.Select(name => ToolArgs.Parse<Severity>(name, "severity")).ToList(), pathContains)),
            cancellationToken);

    [McpServerTool(Name = "get_finding_details", ReadOnly = true), Description("One finding with surrounding source lines. findingId comes from run_async_audit or get_findings.")]
    public Task<CallToolResult> GetFindingDetails(string findingId, [Description(SessionIdHint)] string? sessionId = null, CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async _ => AuditService.Details(await sessions.ResolveAsync(sessionId), findingId), cancellationToken);

    [McpServerTool(Name = "refresh_solution", Idempotent = true), Description("Reload the solution after source changes, keeping the sessionId. Runs MSBuild like load_solution; discards cached findings.")]
    public Task<CallToolResult> RefreshSolution([Description(SessionIdHint)] string? sessionId = null, CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async token =>
        {
            var previous = await sessions.PeekAsync(sessionId);
            var refreshed = await loader.LoadAsync(previous.SolutionPath, token, previous.SessionId);
            sessions.Add(refreshed);
            return refreshed.ToStatus();
        }, cancellationToken);

    [McpServerTool(Name = "get_engine_diagnostics", ReadOnly = true), Description("Server version, runtime, and per-session load/analysis diagnostics. Works on stale sessions.")]
    public Task<CallToolResult> GetEngineDiagnostics([Description("Omit for all sessions")] string? sessionId = null, CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(_ =>
        {
            var selected = string.IsNullOrWhiteSpace(sessionId) ? sessions.All : [sessions.Peek(sessionId)];
            return Task.FromResult(new EngineDiagnostics(
                typeof(AnalysisTools).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription,
                selected.Select(session => new SessionDiagnostics(
                    session.SessionId,
                    session.SolutionPath,
                    session.LoadedAtUtc,
                    session.Projects.Count,
                    session.Diagnostics.Count(diagnostic => diagnostic.Kind == LoadDiagnosticKind.Failure),
                    session.Diagnostics.Count(diagnostic => diagnostic.Kind == LoadDiagnosticKind.Warning),
                    session.AnalysisCache.Count,
                    session.FindingIndex.Count,
                    session.LastAnalysis)).ToList()));
        }, cancellationToken);

    [McpServerTool(Name = "generate_audit_report", Destructive = false), Description("Write a Markdown or JSON audit report. Only tool that writes files: to --report-dir if configured, else an absolute path outside the source tree. Inside it only when the user asked.")]
    public Task<CallToolResult> GenerateAuditReport(
        string outputPath,
        [Description(SessionIdHint)] string? sessionId = null,
        [Description("Markdown|Json, default Markdown")] string? format = null,
        string[]? profiles = null,
        bool includeTestCode = false,
        bool allowInsideSourceTree = false,
        bool overwrite = false,
        CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async token =>
        {
            var session = await sessions.ResolveAsync(sessionId);
            var reportFormat = ToolArgs.Parse(format, "format", ReportFormat.Markdown);
            var findings = await AuditService.AnalyzeAsync(session, ToolArgs.ParseProfiles(profiles), includeTestCode, token);
            var content = ReportRenderer.Render(reportFormat, session.ToStatus(), findings, session.WorkspaceWarning());
            return reports.Write(reportFormat, content, findings.Count, outputPath, session.SolutionDirectory, allowInsideSourceTree, overwrite);
        }, cancellationToken);
}
