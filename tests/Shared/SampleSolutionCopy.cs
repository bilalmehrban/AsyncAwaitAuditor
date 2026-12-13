using System.Diagnostics;

namespace AsyncAwaitAuditor.Tests;

public sealed class SampleSolutionCopy : IDisposable
{
    public SampleSolutionCopy()
    {
        Directory = Path.Combine(Path.GetTempPath(), $"aaa-sample-{Guid.NewGuid():N}");
        var source = Path.Combine(AppContext.BaseDirectory, "SampleSolution");
        foreach (var file in System.IO.Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(Directory, Path.GetRelativePath(source, file));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        Restore();
    }

    public string Directory { get; }

    public string SolutionPath => Path.Combine(Directory, "Sample.slnx");

    public List<string> Snapshot() => System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories)
        .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
        .Select(file => $"{file}|{File.GetLastWriteTimeUtc(file):O}|{new FileInfo(file).Length}")
        .Order()
        .ToList();

    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

    private void Restore()
    {
        using var process = Process.Start(new ProcessStartInfo("dotnet", ["restore", SolutionPath]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "dotnet restore of the sample solution failed.");
    }
}
