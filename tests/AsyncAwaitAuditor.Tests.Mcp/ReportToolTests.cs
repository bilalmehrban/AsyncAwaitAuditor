using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Mcp;

public sealed class ReportToolTests : McpTestBase
{
    private readonly string reportDirectory = Path.Combine(Path.GetTempPath(), $"aaa-reports-{Guid.NewGuid():N}");

    protected override string[] ExtraServerArguments => ["--report-dir", reportDirectory];

    [Fact]
    public async Task Report_IsWrittenInsideTheApprovedDirectory_AndNothingElseChanges()
    {
        var sessionId = await LoadAsync();
        var before = Sample.Snapshot();

        var written = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = "audit.md" })).RootElement;
        var overwrite = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = "audit.md" }, expectError: true)).RootElement;
        var escape = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = Path.Combine(Sample.Directory, "audit.md") }, expectError: true)).RootElement;

        Assert.Equal(Path.Combine(reportDirectory, "audit.md"), written.GetProperty("path").GetString());
        Assert.Contains("ASYNC001", File.ReadAllText(Path.Combine(reportDirectory, "audit.md")));
        Assert.Equal(nameof(ErrorCode.InvalidArgument), overwrite.GetProperty("error").GetString());
        Assert.Equal(nameof(ErrorCode.InvalidArgument), escape.GetProperty("error").GetString());
        Assert.Equal(before, Sample.Snapshot());
    }

    protected override void Cleanup()
    {
        if (Directory.Exists(reportDirectory))
        {
            Directory.Delete(reportDirectory, recursive: true);
        }
    }
}

public sealed class ReportDisabledTests : McpTestBase
{
    [Fact]
    public async Task WithoutReportDir_ReportWritingIsDisabled()
    {
        var sessionId = await LoadAsync();

        var error = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = Path.Combine(Path.GetTempPath(), "x.md") }, expectError: true)).RootElement;

        Assert.Equal(nameof(ErrorCode.InvalidArgument), error.GetProperty("error").GetString());
        Assert.Contains("--report-dir", error.GetProperty("message").GetString());
    }
}
