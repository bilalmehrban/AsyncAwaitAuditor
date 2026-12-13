using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Roslyn;

public class BlockingFixtureTests
{
    [Fact]
    public async Task S01_ResultInController_IsAsync001()
    {
        var findings = await TestCompilation.DetectFixtureAsync("S01_BlockingResultController.cs.txt");

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.BlockingResult, finding.RuleId);
        Assert.Equal(Severity.High, finding.Severity);
        Assert.Equal("service.GetAsync(id).Result", finding.Evidence.Snippet);
        Assert.Equal(16, finding.Location.StartLine);
        Assert.Null(finding.Confidence);
        Assert.Null(finding.SourceKind);
    }

    [Fact]
    public async Task S02_WaitInService_IsAsync002()
    {
        var findings = await TestCompilation.DetectFixtureAsync("S02_WaitInService.cs.txt");

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.BlockingWait, finding.RuleId);
        Assert.Equal("task.Wait()", finding.Evidence.Snippet);
    }

    [Fact]
    public async Task S12_CorrectAsync_IsNotFlagged()
    {
        var findings = await TestCompilation.DetectFixtureAsync("S12_CorrectAsync.cs.txt");

        Assert.Empty(findings);
    }

    [Fact]
    public async Task S13_Misc_CoversAllThreeRules()
    {
        var findings = await TestCompilation.DetectFixtureAsync("S13_Misc.cs.txt");

        var snippets = findings.Select(finding => (finding.RuleId, finding.Evidence.Snippet)).ToList();
        Assert.Contains((RuleIds.BlockingResult, "loading.Result"), snippets);
        Assert.Contains((RuleIds.BlockingResult, "work.LoadAsync().Result"), snippets);
        Assert.Contains((RuleIds.BlockingWait, "Task.WaitAll(first, second)"), snippets);
        Assert.Contains((RuleIds.BlockingWait, "work.RunAsync().Wait()"), snippets);
        Assert.Contains((RuleIds.BlockingResult, "Task.FromResult(key.ToString()).Result"), snippets);
    }

    [Fact]
    public async Task S14_WhenAllThenResult_IsNotFlagged_ButWarmupUnwrapIs()
    {
        var findings = await TestCompilation.DetectFixtureAsync("S14_LegitimatePatterns.cs.txt");

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.SyncOverAsyncUnwrap, finding.RuleId);
        Assert.Equal("Task.Run(warmup).GetAwaiter().GetResult()", finding.Evidence.Snippet);
    }
}
