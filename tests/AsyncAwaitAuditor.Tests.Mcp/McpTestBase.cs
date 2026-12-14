using System.Text.Json;
using AsyncAwaitAuditor.Contracts;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Tests.Mcp;

public abstract class McpTestBase : IAsyncLifetime
{
    protected SampleSolutionCopy Sample { get; } = new();

    protected McpClient Client { get; private set; } = null!;

    public async Task InitializeAsync() => Client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
    {
        Name = "AsyncAwaitAuditor",
        Command = "dotnet",
        Arguments = [Path.Combine(AppContext.BaseDirectory, "AsyncAwaitAuditor.Mcp.dll"), .. ExtraServerArguments],
    }));

    public async Task DisposeAsync()
    {
        await Client.DisposeAsync();
        Sample.Dispose();
        Cleanup();
    }

    protected virtual void Cleanup()
    {
    }

    protected virtual string[] ExtraServerArguments => [];

    protected async Task<JsonDocument> CallAsync(string tool, Dictionary<string, object?> arguments, bool expectError = false)
    {
        var result = await Client.CallToolAsync(tool, arguments);

        Assert.Equal(expectError, result.IsError ?? false);
        return JsonDocument.Parse(result.Content.OfType<TextContentBlock>().Single().Text);
    }

    protected async Task<string> LoadAsync()
    {
        var status = await CallAsync("load_solution", new() { ["solutionPath"] = Sample.SolutionPath });
        return status.RootElement.GetProperty("sessionId").GetString()!;
    }
}
