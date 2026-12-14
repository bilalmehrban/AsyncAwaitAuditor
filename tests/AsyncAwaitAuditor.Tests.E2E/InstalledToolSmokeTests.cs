using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Tests.E2E;

public sealed class InstalledToolSmokeTests : IDisposable
{
    private readonly ToolSandbox sandbox = new();
    private readonly SampleSolutionCopy sample = new();

    [Fact]
    public async Task PackedAndInstalledMcpTool_RunsFromArbitraryCwd_AndAnalyzesSampleSolution()
    {
        var executable = sandbox.Install("AsyncAwaitAuditor.Mcp", "asyncawaitauditor-mcp");

        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "asyncawaitauditor-mcp",
            Command = executable,
            WorkingDirectory = sandbox.WorkingDirectory,
        }));
        var status = await CallAsync(client, "load_solution", new() { ["solutionPath"] = sample.SolutionPath });
        var page = await CallAsync(client, "find_blocking_calls", new() { ["sessionId"] = status.RootElement.GetProperty("sessionId").GetString() });

        Assert.False(status.RootElement.TryGetProperty("incomplete", out _), status.RootElement.GetRawText());
        Assert.Equal(3, page.RootElement.GetProperty("totalFound").GetInt32());
    }

    [Fact]
    public void PackedAndInstalledCliTool_WritesAReportOutsideTheSourceTree_AndLeavesSourceUntouched()
    {
        var executable = sandbox.Install("AsyncAwaitAuditor.Cli", "asyncawaitauditor");
        var report = Path.Combine(sandbox.WorkingDirectory, "report.json");
        var before = sample.Snapshot();

        var audit = ToolSandbox.Execute(sandbox.WorkingDirectory, executable, "audit", sample.SolutionPath, "--profile", "Blocking", "--format", "json", "--out", report);
        var stdout = ToolSandbox.Execute(sandbox.WorkingDirectory, executable, "audit", sample.SolutionPath, "--profile", "Blocking");
        var again = ToolSandbox.Execute(sandbox.WorkingDirectory, executable, "audit", sample.SolutionPath, "--format", "json", "--out", report);
        var usage = ToolSandbox.Execute(sandbox.WorkingDirectory, executable, "audit");

        Assert.True(audit.ExitCode == 0, audit.Error);
        Assert.Equal(3, JsonDocument.Parse(File.ReadAllText(report)).RootElement.GetProperty("findingCount").GetInt32());
        Assert.Contains("## ASYNC001", stdout.Output);
        Assert.NotEqual(0, again.ExitCode);
        Assert.Contains("already exists", again.Error);
        Assert.Equal(2, usage.ExitCode);
        Assert.Equal(before, sample.Snapshot());
    }

    public void Dispose()
    {
        sandbox.Dispose();
        sample.Dispose();
    }

    private static async Task<JsonDocument> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await client.CallToolAsync(tool, arguments);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        Assert.True(result.IsError != true, text);
        return JsonDocument.Parse(text);
    }
}
