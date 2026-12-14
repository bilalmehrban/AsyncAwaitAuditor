using System.Diagnostics;

namespace AsyncAwaitAuditor.Tests.E2E;

// Packs a tool from this repository and installs it into a throwaway --tool-path, exactly as a user's global install would.
public sealed class ToolSandbox : IDisposable
{
    private readonly string workDirectory = Path.Combine(Path.GetTempPath(), $"aaa-tool-{Guid.NewGuid():N}");

    public ToolSandbox() => Directory.CreateDirectory(WorkingDirectory);

    public string WorkingDirectory => Path.Combine(workDirectory, "cwd");

    public string Install(string packageId, string command)
    {
        var (packages, tools) = (Path.Combine(workDirectory, "pkg"), Path.Combine(workDirectory, "tools"));
        Run(RepositoryRoot(), "dotnet", "pack", Path.Combine("src", packageId, $"{packageId}.csproj"), "-c", "Release", "-o", packages);
        Run(WorkingDirectory, "dotnet", "tool", "install", packageId, "--tool-path", tools, "--add-source", packages, "--ignore-failed-sources");
        return Path.Combine(tools, OperatingSystem.IsWindows() ? $"{command}.exe" : command);
    }

    public static (int ExitCode, string Output, string Error) Execute(string workingDirectory, string command, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(command, arguments) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, output.Result, error.Result);
    }

    public void Dispose()
    {
        if (Directory.Exists(workDirectory))
        {
            Directory.Delete(workDirectory, recursive: true);
        }
    }

    private static void Run(string workingDirectory, string command, params string[] arguments)
    {
        var (exitCode, output, error) = Execute(workingDirectory, command, arguments);
        Assert.True(exitCode == 0, $"{command} {string.Join(' ', arguments)} failed:\n{output}\n{error}");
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
}
