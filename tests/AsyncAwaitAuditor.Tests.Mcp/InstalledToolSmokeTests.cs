using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Tests.Mcp;

public sealed class InstalledToolSmokeTests : IDisposable
{
    private const string ToolCommand = "asyncawaitauditor-mcp";
    private const string PackageId = "AsyncAwaitAuditor.Mcp";

    private readonly string workDirectory = Path.Combine(Path.GetTempPath(), $"aaa-tool-{Guid.NewGuid():N}");
    private readonly SampleSolutionCopy sample = new();

    [Fact]
    public async Task PackedAndInstalledTool_RunsFromArbitraryCwd_AndAnalyzesSampleSolution()
    {
        var (packages, tools, cwd) = (Path.Combine(workDirectory, "pkg"), Path.Combine(workDirectory, "tools"), Path.Combine(workDirectory, "cwd"));
        Directory.CreateDirectory(cwd);
        Run(RepositoryRoot(), "dotnet", "pack", Path.Combine("src", PackageId, $"{PackageId}.csproj"), "-c", "Release", "-o", packages);
        Run(cwd, "dotnet", "tool", "install", PackageId, "--tool-path", tools, "--add-source", packages, "--ignore-failed-sources");

        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = ToolCommand,
            Command = Path.Combine(tools, OperatingSystem.IsWindows() ? $"{ToolCommand}.exe" : ToolCommand),
            WorkingDirectory = cwd,
        }));
        var status = await CallAsync(client, "load_solution", new() { ["solutionPath"] = sample.SolutionPath });
        var page = await CallAsync(client, "find_blocking_calls", new() { ["sessionId"] = status.RootElement.GetProperty("sessionId").GetString() });

        Assert.False(status.RootElement.TryGetProperty("incomplete", out _), status.RootElement.GetRawText());
        Assert.Equal(3, page.RootElement.GetProperty("totalFound").GetInt32());
    }

    public void Dispose()
    {
        sample.Dispose();
        if (Directory.Exists(workDirectory))
        {
            Directory.Delete(workDirectory, recursive: true);
        }
    }

    private static async Task<JsonDocument> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await client.CallToolAsync(tool, arguments);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        Assert.True(result.IsError != true, text);
        return JsonDocument.Parse(text);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !directory.EnumerateFiles("AsyncAwaitAuditor.slnx").Any())
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (AsyncAwaitAuditor.slnx) not found.");
    }

    private static void Run(string workingDirectory, string command, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(command, arguments) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{command} {string.Join(' ', arguments)} failed:\n{output.Result}\n{error.Result}");
    }
}
