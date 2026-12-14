using System.Text.Json;
using AsyncAwaitAuditor.Contracts;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Tests.Mcp;

public sealed class McpServerTests : McpTestBase
{
    private const int ToolDefinitionBudgetBytes = 15 * 1024;

    [Fact]
    public async Task ListTools_ExposesAllSeventeenToolsWithinSizeBudget()
    {
        var tools = await Client.ListToolsAsync();

        Assert.Equal(
            [
                "analyze_async_disposal", "analyze_method_async_flow", "analyze_task_concurrency", "find_async_methods", "find_blocking_calls", "find_task_disposition_issues",
                "generate_audit_report", "get_engine_diagnostics", "get_finding_details", "get_findings", "get_solution_overview", "get_solution_status",
                "load_solution", "refresh_solution", "run_async_audit", "trace_async_call_chain", "trace_cancellation_flow",
            ],
            tools.Select(tool => tool.Name).Order(StringComparer.Ordinal));
        var size = JsonSerializer.Serialize(tools.Select(tool => tool.ProtocolTool)).Length;
        Assert.True(size < ToolDefinitionBudgetBytes, $"Tool definitions are {size} bytes; budget is {ToolDefinitionBudgetBytes}.");
    }

    [Fact]
    public void ServerInstructions_CarryTheSharedConventions() =>
        Assert.Contains("workspaceWarning", Client.ServerInstructions);

    [Fact]
    public async Task LoadThenFind_ReturnsSemanticBlockingFindings_AndLeavesSourceUntouched()
    {
        var before = Sample.Snapshot();

        var status = await CallAsync("load_solution", new() { ["solutionPath"] = Sample.SolutionPath });
        var sessionId = status.RootElement.GetProperty("sessionId").GetString();
        var page = await CallAsync("find_blocking_calls", new() { ["sessionId"] = sessionId });

        Assert.False(status.RootElement.TryGetProperty("incomplete", out _));
        Assert.Equal(3, page.RootElement.GetProperty("totalFound").GetInt32());
        Assert.Equal(["ASYNC001", "ASYNC002", "ASYNC003"], page.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("ruleId").GetString()));
        Assert.DoesNotContain("null", page.RootElement.GetRawText());
        Assert.DoesNotContain("false", page.RootElement.GetRawText());
        Assert.Equal(before, Sample.Snapshot());
    }

    [Fact]
    public async Task UnknownSession_ReturnsStaleSessionError()
    {
        var error = await CallAsync("get_solution_status", new() { ["sessionId"] = "s-nope" }, expectError: true);

        Assert.Equal(nameof(ErrorCode.StaleSession), error.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task MissingSolution_ReturnsFileNotFoundError()
    {
        var error = await CallAsync("load_solution", new() { ["solutionPath"] = Path.Combine(Sample.Directory, "nope.sln") }, expectError: true);

        Assert.Equal(nameof(ErrorCode.FileNotFound), error.RootElement.GetProperty("error").GetString());
    }
}
