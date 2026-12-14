using System.Text.Json;
using AsyncAwaitAuditor.Contracts;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Tests.Mcp;

public sealed class DefaultSolutionTests : IDisposable
{
    private readonly SampleSolutionCopy sample = new();
    private readonly List<string> stderr = [];
    private readonly List<McpClient> clients = [];

    public void Dispose()
    {
        foreach (var client in clients)
        {
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        sample.Dispose();
    }

    [Fact]
    public async Task SolutionFlag_LoadsDefaultSession_SoToolsCanOmitSessionId()
    {
        var client = await StartAsync(["--solution", sample.SolutionPath]);

        var page = await CallAsync(client, "find_blocking_calls");
        var status = await CallAsync(client, "get_solution_status");

        Assert.Equal(3, page.RootElement.GetProperty("totalFound").GetInt32());
        Assert.Equal(Path.GetFullPath(sample.SolutionPath), Path.GetFullPath(status.RootElement.GetProperty("solutionPath").GetString()!));
    }

    [Fact]
    public async Task NoFlag_ToolWithoutSessionId_ReturnsInvalidArgument_AndNothingAutoLoads()
    {
        var client = await StartAsync();

        var error = await CallAsync(client, "find_blocking_calls", expectError: true);

        Assert.Equal(nameof(ErrorCode.InvalidArgument), error.RootElement.GetProperty("error").GetString());
        Assert.Contains("--solution", error.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task BadSolutionPath_LogsToStderr_KeepsServerAlive_AndReportsFileNotFound()
    {
        var client = await StartAsync(["--solution", Path.Combine(sample.Directory, "missing.sln")]);

        var error = await CallAsync(client, "find_blocking_calls", expectError: true);
        var status = await CallAsync(client, "load_solution", new() { ["solutionPath"] = sample.SolutionPath });

        Assert.Equal(nameof(ErrorCode.FileNotFound), error.RootElement.GetProperty("error").GetString());
        Assert.NotNull(status.RootElement.GetProperty("sessionId").GetString());
        Assert.Contains(stderr, line => line.Contains("--solution") && line.Contains("could not be loaded"));
    }

    [Fact]
    public async Task ExplicitSessionId_StillWinsOverDefaultSession()
    {
        var client = await StartAsync(["--solution", sample.SolutionPath]);

        var error = await CallAsync(client, "get_solution_status", new() { ["sessionId"] = "s-nope" }, expectError: true);

        Assert.Equal(nameof(ErrorCode.StaleSession), error.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SolutionEnvironmentVariable_DoesNotTriggerALoad()
    {
        var client = await StartAsync(environment: new() { ["solution"] = sample.SolutionPath, ["Solution"] = sample.SolutionPath });

        var error = await CallAsync(client, "find_blocking_calls", expectError: true);

        Assert.Equal(nameof(ErrorCode.InvalidArgument), error.RootElement.GetProperty("error").GetString());
    }

    private async Task<McpClient> StartAsync(string[]? serverArguments = null, Dictionary<string, string?>? environment = null)
    {
        var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "AsyncAwaitAuditor",
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "AsyncAwaitAuditor.Mcp.dll"), .. serverArguments ?? []],
            EnvironmentVariables = environment,
            StandardErrorLines = line => { lock (stderr) { stderr.Add(line); } },
        }));
        clients.Add(client);
        return client;
    }

    private static async Task<JsonDocument> CallAsync(McpClient client, string tool, Dictionary<string, object?>? arguments = null, bool expectError = false)
    {
        var result = await client.CallToolAsync(tool, arguments ?? []);

        Assert.Equal(expectError, result.IsError ?? false);
        return JsonDocument.Parse(result.Content.OfType<TextContentBlock>().Single().Text);
    }
}
