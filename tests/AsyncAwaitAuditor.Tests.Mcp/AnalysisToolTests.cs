using System.Text.Json;
using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Mcp;

public sealed class AnalysisToolTests : McpTestBase
{
    [Fact]
    public async Task TraceCallChain_FollowsCalleesAndCallers_WithCallStyleAndTokenFlow()
    {
        var sessionId = await LoadAsync();

        var callees = (await CallAsync("trace_async_call_chain", new() { ["sessionId"] = sessionId, ["method"] = "Chain.EntryAsync", ["direction"] = "Callees" })).RootElement;
        var callers = (await CallAsync("trace_async_call_chain", new() { ["sessionId"] = sessionId, ["method"] = "LeafAsync", ["direction"] = "Callers" })).RootElement;

        var edges = callees.GetProperty("edges").EnumerateArray().ToList();
        var entryToMiddle = edges.Single(edge => edge.GetProperty("to").GetString()!.Contains("MiddleAsync"));
        Assert.Equal("awaited", entryToMiddle.GetProperty("style").GetString());
        Assert.True(entryToMiddle.GetProperty("passesCancellationToken").GetBoolean());
        Assert.Contains(edges, edge => edge.GetProperty("to").GetString()!.Contains("LeafAsync"));
        Assert.Contains(callers.GetProperty("edges").EnumerateArray(), edge => edge.GetProperty("from").GetString()!.Contains("MiddleAsync"));
    }

    [Fact]
    public async Task TraceCallChain_UnknownMethod_ReturnsSymbolNotFoundWithSuggestions()
    {
        var sessionId = await LoadAsync();

        var near = (await CallAsync("trace_async_call_chain", new() { ["sessionId"] = sessionId, ["method"] = "Entry" }, expectError: true)).RootElement;
        var missing = (await CallAsync("trace_async_call_chain", new() { ["sessionId"] = sessionId, ["method"] = "Nope" }, expectError: true)).RootElement;

        Assert.Equal(nameof(ErrorCode.SymbolNotFound), near.GetProperty("error").GetString());
        Assert.Contains("Chain.EntryAsync", near.GetProperty("didYouMean").EnumerateArray().Select(item => item.GetString()));
        Assert.False(missing.TryGetProperty("didYouMean", out var none) && none.GetArrayLength() > 0);
    }

    [Fact]
    public async Task FindingsAreFilterableAndExplainable()
    {
        var sessionId = await LoadAsync();

        var page = (await CallAsync("get_findings", new() { ["sessionId"] = sessionId, ["ruleIds"] = new[] { "ASYNC002" } })).RootElement;
        var id = Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("findingId").GetString();
        var details = (await CallAsync("get_finding_details", new() { ["sessionId"] = sessionId, ["findingId"] = id })).RootElement;
        var unknown = (await CallAsync("get_finding_details", new() { ["sessionId"] = sessionId, ["findingId"] = "ASYNC002:nope:1:1" }, expectError: true)).RootElement;

        Assert.Equal(1, page.GetProperty("totalFound").GetInt32());
        Assert.Contains("work.Wait()", string.Join('\n', details.GetProperty("context").GetProperty("lines").EnumerateArray().Select(line => line.GetString())));
        Assert.Equal(nameof(ErrorCode.SymbolNotFound), unknown.GetProperty("error").GetString());
    }

    [Fact]
    public async Task OverviewAndMethodSearch_DescribeTheAsyncSurface()
    {
        var sessionId = await LoadAsync();

        var overview = (await CallAsync("get_solution_overview", new() { ["sessionId"] = sessionId })).RootElement;
        var methods = (await CallAsync("find_async_methods", new() { ["sessionId"] = sessionId, ["acceptsCancellationToken"] = true })).RootElement;

        Assert.Equal(3, overview.GetProperty("totals").GetProperty("asyncMethods").GetInt32());
        Assert.Equal(["EntryAsync", "MiddleAsync"], methods.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task MethodFlow_ListsAsyncStepsWithTokenFlow()
    {
        var sessionId = await LoadAsync();

        var flow = (await CallAsync("analyze_method_async_flow", new() { ["sessionId"] = sessionId, ["method"] = "MiddleAsync" })).RootElement;

        var steps = flow.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(["Delay", "LeafAsync"], steps.Select(step => step.GetProperty("target").GetString()!.Split('.')[^1]));
        Assert.True(steps[0].GetProperty("passesCancellationToken").GetBoolean());
        Assert.False(steps[1].TryGetProperty("passesCancellationToken", out _));
    }

    [Fact]
    public async Task RefreshKeepsSessionId_AndDiagnosticsReportTheSession()
    {
        var sessionId = await LoadAsync();
        await CallAsync("run_async_audit", new() { ["sessionId"] = sessionId });

        var before = (await CallAsync("get_engine_diagnostics", new() { ["sessionId"] = sessionId })).RootElement.GetProperty("sessions")[0];
        var refreshed = (await CallAsync("refresh_solution", new() { ["sessionId"] = sessionId })).RootElement;
        var after = (await CallAsync("get_engine_diagnostics", new())).RootElement.GetProperty("sessions")[0];

        Assert.Equal(sessionId, refreshed.GetProperty("sessionId").GetString());
        Assert.True(before.GetProperty("cachedAnalyses").GetInt32() > 0);
        Assert.Equal(0, after.GetProperty("cachedAnalyses").GetInt32());
    }

    [Fact]
    public async Task Report_IsWrittenOnlyOutsideTheSourceTree_AndNeverOverwritesByDefault()
    {
        var sessionId = await LoadAsync();
        var outside = Path.Combine(Path.GetTempPath(), $"aaa-report-{Guid.NewGuid():N}", "report.md");
        var before = Sample.Snapshot();

        var inside = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = Path.Combine(Sample.Directory, "report.md") }, expectError: true)).RootElement;
        var relative = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = "report.md" }, expectError: true)).RootElement;
        var written = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = outside })).RootElement;
        var again = (await CallAsync("generate_audit_report", new() { ["sessionId"] = sessionId, ["outputPath"] = outside }, expectError: true)).RootElement;

        try
        {
            Assert.Equal(nameof(ErrorCode.InvalidArgument), inside.GetProperty("error").GetString());
            Assert.Equal(nameof(ErrorCode.InvalidArgument), relative.GetProperty("error").GetString());
            Assert.Equal(nameof(ErrorCode.InvalidArgument), again.GetProperty("error").GetString());
            Assert.Contains("ASYNC001", File.ReadAllText(outside));
            Assert.Equal(outside, written.GetProperty("path").GetString());
            Assert.Equal(before, Sample.Snapshot());
        } finally
        {
            Directory.Delete(Path.GetDirectoryName(outside)!, recursive: true);
        }
    }
}
