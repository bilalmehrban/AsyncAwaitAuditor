using System.ComponentModel;
using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Roslyn;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AsyncAwaitAuditor.Mcp;

[McpServerToolType]
public sealed class AuditTools(SolutionLoader loader, SessionStore sessions)
{
    private const string SessionIdHint = "From load_solution; omit when the server was started with --solution";

    [McpServerTool(Name = "load_solution"), Description("Load a .sln/.slnx; returns sessionId and project coverage. Runs the solution's MSBuild logic and analyzers: only load trusted code.")]
    public Task<CallToolResult> LoadSolution([Description("Absolute path to .sln or .slnx")] string solutionPath, CancellationToken cancellationToken) =>
        ToolResponse.RunAsync(async token =>
        {
            var session = await loader.LoadAsync(solutionPath, token);
            sessions.Add(session);
            return session.ToStatus();
        }, cancellationToken);

    [McpServerTool(Name = "get_solution_status", ReadOnly = true), Description("Project/TFM coverage and load diagnostics for a session.")]
    public Task<CallToolResult> GetSolutionStatus([Description(SessionIdHint)] string? sessionId = null, CancellationToken cancellationToken = default) =>
        ToolResponse.RunAsync(async _ => (await sessions.ResolveAsync(sessionId)).ToStatus(), cancellationToken);

    [McpServerTool(Name = "find_blocking_calls", ReadOnly = true), Description("Semantically confirmed .Result, .Wait()/WaitAll/WaitAny and GetAwaiter().GetResult() on tasks (ASYNC001-003).")]
    public Task<CallToolResult> FindBlockingCalls(
        [Description(SessionIdHint)] string? sessionId = null,
        [Description("Page size, 1-1000, default 100")] int maxFindings = 100,
        [Description("Page offset, default 0")] int offset = 0,
        [Description("Include test projects (informational), default false")] bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        FindAsync(sessionId, [AuditProfile.Blocking], maxFindings, offset, includeTestCode, cancellationToken);

    [McpServerTool(Name = "find_task_disposition_issues", ReadOnly = true), Description("Task consumption defects: async void (ASYNC005), dropped tasks (004), fire-and-forget (016), unobserved WhenAll/WhenAny (020), async lambdas over void delegates (021), TaskCompletionSource without RunContinuationsAsynchronously (025).")]
    public Task<CallToolResult> FindTaskDispositionIssues(
        [Description(SessionIdHint)] string? sessionId = null,
        int maxFindings = 100,
        int offset = 0,
        bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        FindAsync(sessionId, [AuditProfile.TaskConsumption], maxFindings, offset, includeTestCode, cancellationToken);

    [McpServerTool(Name = "trace_cancellation_flow", ReadOnly = true), Description("Cancellation defects: token not forwarded (ASYNC006), request cancellation dropped (007), None/default token (015), undisposed CancellationTokenSource or un-cancelled WhenAny Delay timer (026).")]
    public Task<CallToolResult> TraceCancellationFlow(
        [Description(SessionIdHint)] string? sessionId = null,
        int maxFindings = 100,
        int offset = 0,
        bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        FindAsync(sessionId, [AuditProfile.Cancellation], maxFindings, offset, includeTestCode, cancellationToken);

    [McpServerTool(Name = "run_async_audit", ReadOnly = true), Description("Run selected rule profiles and return one paged findings list. Profiles: Blocking, TaskConsumption, Cancellation, Lifetime (detached capture of HttpContext/DbContext 034/008, task outliving using 009, SemaphoreSlim without finally 037), Io (HttpClient per call ASYNC036, sync stream reads 032/043), Concurrency (Task.Run misuse 022/023/045, ContinueWith 024, lock across await 038). Default: all.")]
    public Task<CallToolResult> RunAsyncAudit(
        [Description(SessionIdHint)] string? sessionId = null,
        string[]? profiles = null,
        int maxFindings = 100,
        int offset = 0,
        bool includeTestCode = false,
        CancellationToken cancellationToken = default) =>
        FindAsync(sessionId, ParseProfiles(profiles), maxFindings, offset, includeTestCode, cancellationToken);

    private Task<CallToolResult> FindAsync(string? sessionId, IReadOnlyCollection<AuditProfile> profiles, int maxFindings, int offset, bool includeTestCode, CancellationToken cancellationToken) =>
        ToolResponse.RunAsync(
            async token => await AuditService.FindAsync(await sessions.ResolveAsync(sessionId), profiles, new FindingsOptions(maxFindings, offset, includeTestCode), token),
            cancellationToken);

    private static IReadOnlyCollection<AuditProfile> ParseProfiles(string[]? names)
    {
        if (names is null or { Length: 0 })
        {
            return Enum.GetValues<AuditProfile>().ToHashSet();
        }

        return names.Select(name => Enum.TryParse<AuditProfile>(name, ignoreCase: true, out var profile)
                ? profile
                : throw new AuditException(ErrorCode.InvalidArgument, $"Unknown profile '{name}'. Valid: {string.Join(", ", Enum.GetNames<AuditProfile>())}."))
            .ToHashSet();
    }
}
