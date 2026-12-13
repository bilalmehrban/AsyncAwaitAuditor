using System.Text.Json;
using AsyncAwaitAuditor.Contracts;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Tests.Mcp;

public sealed class McpServerTests : IAsyncLifetime
{
    private const int ToolDefinitionBudgetBytes = 15 * 1024;

    private readonly SampleSolutionCopy sample = new();
    private McpClient client = null!;

    public async Task InitializeAsync() => client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
    {
        Name = "AsyncAwaitAuditor",
        Command = "dotnet",
        Arguments = [Path.Combine(AppContext.BaseDirectory, "AsyncAwaitAuditor.Mcp.dll")],
    }));

    public async Task DisposeAsync()
    {
        await client.DisposeAsync();
        sample.Dispose();
    }

    [Fact]
    public async Task ListTools_ExposesPhase0ToolsWithinSizeBudget()
    {
        var tools = await client.ListToolsAsync();

        Assert.Equal(["find_blocking_calls", "find_task_disposition_issues", "get_solution_status", "load_solution", "run_async_audit", "trace_cancellation_flow"], tools.Select(tool => tool.Name).Order());
        var size = JsonSerializer.Serialize(tools.Select(tool => tool.ProtocolTool)).Length;
        Assert.True(size < ToolDefinitionBudgetBytes, $"Tool definitions are {size} bytes; budget is {ToolDefinitionBudgetBytes}.");
    }

    [Fact]
    public void ServerInstructions_CarryTheSharedConventions() =>
        Assert.Contains("workspaceWarning", client.ServerInstructions);

    [Fact]
    public async Task LoadThenFind_ReturnsSemanticBlockingFindings_AndLeavesSourceUntouched()
    {
        var before = sample.Snapshot();

        var status = await CallAsync("load_solution", new() { ["solutionPath"] = sample.SolutionPath });
        var sessionId = status.RootElement.GetProperty("sessionId").GetString();
        var page = await CallAsync("find_blocking_calls", new() { ["sessionId"] = sessionId });

        Assert.False(status.RootElement.TryGetProperty("incomplete", out _));
        Assert.Equal(3, page.RootElement.GetProperty("totalFound").GetInt32());
        Assert.Equal(["ASYNC001", "ASYNC002", "ASYNC003"], page.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("ruleId").GetString()));
        Assert.DoesNotContain("null", page.RootElement.GetRawText());
        Assert.DoesNotContain("false", page.RootElement.GetRawText());
        Assert.Equal(before, sample.Snapshot());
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
        var error = await CallAsync("load_solution", new() { ["solutionPath"] = Path.Combine(sample.Directory, "nope.sln") }, expectError: true);

        Assert.Equal(nameof(ErrorCode.FileNotFound), error.RootElement.GetProperty("error").GetString());
    }

    private async Task<JsonDocument> CallAsync(string tool, Dictionary<string, object?> arguments, bool expectError = false)
    {
        var result = await client.CallToolAsync(tool, arguments);

        Assert.Equal(expectError, result.IsError ?? false);
        return JsonDocument.Parse(result.Content.OfType<TextContentBlock>().Single().Text);
    }
}
