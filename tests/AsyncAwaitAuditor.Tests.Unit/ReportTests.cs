using System.Text.Json;
using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Infrastructure;

namespace AsyncAwaitAuditor.Tests.Unit;

public sealed class ReportTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"aaa-unit-{Guid.NewGuid():N}");

    public ReportTests() => Directory.CreateDirectory(directory);

    private static Finding Finding => new("ASYNC001:a.cs:3:5", "ASYNC001", "Blocking task result", Severity.High, new SourceLocation("a.cs", 3, 5, 3, 20), new Evidence("work.Result", "blocks"), new Recommendation("await it"));

    private static SolutionStatus Status => new("s-1", "C:/x/App.sln", "abc", DateTimeOffset.UnixEpoch, false, [], []);

    private static AuditException Rejected(Action action) => Assert.Throws<AuditException>(action);

    [Fact]
    public void Writer_IsDisabledWithoutAnApprovedDirectory()
    {
        var exception = Rejected(() => new ReportWriter(null).Write(ReportFormat.Markdown, "x", 0, "r.md"));

        Assert.Contains("--report-dir", exception.Message);
    }

    [Fact]
    public void Writer_WritesNewFilesInsideTheDirectoryOnly()
    {
        var writer = new ReportWriter(directory);

        var written = writer.Write(ReportFormat.Markdown, "hello", 1, Path.Combine("sub", "r.md"));

        Assert.Equal(Path.Combine(directory, "sub", "r.md"), written.Path);
        Assert.Equal("hello", File.ReadAllText(written.Path));
        Rejected(() => writer.Write(ReportFormat.Markdown, "x", 0, Path.Combine("..", "escape.md")));
        Rejected(() => writer.Write(ReportFormat.Markdown, "x", 0, Path.Combine(Path.GetTempPath(), "other.md")));
    }

    [Fact]
    public void Writer_RefusesOverwritesAndWrongExtensions()
    {
        var writer = new ReportWriter(directory);
        writer.Write(ReportFormat.Json, "{}", 0, "r.json");

        Rejected(() => writer.Write(ReportFormat.Json, "{}", 0, "r.json"));
        Rejected(() => writer.Write(ReportFormat.Json, "{}", 0, "Program.cs"));
        Rejected(() => writer.Write(ReportFormat.Markdown, "x", 0, "r.json"));
    }

    [Fact]
    public void Writer_DoesNotWriteThroughASymbolicLink()
    {
        var outside = Path.Combine(directory, "outside");
        var link = Path.Combine(directory, "approved", "link");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        Rejected(() => new ReportWriter(Path.Combine(directory, "approved")).Write(ReportFormat.Markdown, "x", 0, Path.Combine("link", "r.md")));
        Assert.Empty(Directory.GetFiles(outside));
    }

    [Fact]
    public void Renderer_ProducesMarkdownAndParsableJson()
    {
        var markdown = ReportRenderer.Render(ReportFormat.Markdown, Status, [Finding], "workspace incomplete");
        var json = JsonDocument.Parse(ReportRenderer.Render(ReportFormat.Json, Status, [Finding], null));

        Assert.Contains("## ASYNC001: Blocking task result", markdown);
        Assert.Contains("Incomplete workspace", markdown);
        Assert.Equal(1, json.RootElement.GetProperty("findingCount").GetInt32());
        Assert.Equal("ASYNC001:a.cs:3:5", json.RootElement.GetProperty("findings")[0].GetProperty("findingId").GetString());
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
