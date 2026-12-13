using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Roslyn;

public class TaskConsumptionTests
{
    private const string Header = """
        public interface IWork { Task RunAsync(); Task<int> CountAsync(); }
        """;

    private static Task<IReadOnlyList<Finding>> RunAsync(string body) =>
        TestCompilation.AnalyzeAsync(AuditProfile.TaskConsumption, Header + "\n" + body);

    private static string[] Rules(IReadOnlyList<Finding> findings) => findings.Select(finding => finding.RuleId).ToArray();

    [Fact]
    public async Task AsyncVoidMethod_IsAsync005_WithSignatureSnippet()
    {
        var findings = await RunAsync("public class C { public async void Run(IWork w) { await w.RunAsync(); } }");

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.AsyncVoid, finding.RuleId);
        Assert.Equal("public async void Run(IWork w)", finding.Evidence.Snippet);
        Assert.Null(finding.Confidence);
    }

    [Fact]
    public async Task AsyncVoidEventHandlerShape_IsNotFlagged() =>
        Assert.Empty(await RunAsync("public class C { public async void OnClick(object? sender, EventArgs e) { await Task.Delay(1); } }"));

    [Fact]
    public async Task AsyncVoidLocalFunction_IsFlagged()
    {
        var findings = await RunAsync("public class C { public void M() { async void Local() { await Task.Delay(1); } Local(); } }");

        Assert.Equal([RuleIds.AsyncVoid], Rules(findings));
    }

    [Fact]
    public async Task AsyncVoidOverride_IsMediumConfidence()
    {
        var findings = await RunAsync("""
            public abstract class B { public abstract void Go(); }
            public class C : B { public override async void Go() { await Task.Delay(1); } }
            """);

        var finding = Assert.Single(findings);
        Assert.Equal(Confidence.Medium, finding.Confidence);
    }

    [Fact]
    public async Task AsyncTaskMethod_IsNotFlagged() =>
        Assert.Empty(await RunAsync("public class C { public async Task Run() { await Task.Delay(1); } }"));

    [Fact]
    public async Task AsyncLambdaOverActionAndWaitCallback_IsAsync021()
    {
        var findings = await RunAsync("""
            public class C
            {
                public void M(List<int> ids)
                {
                    Action a = async () => await Task.Delay(1);
                    ThreadPool.QueueUserWorkItem(async state => await Task.Delay(1));
                    ids.ForEach(async id => await Task.Delay(id));
                    a();
                }
            }
            """);

        Assert.Equal([RuleIds.AsyncLambdaVoidDelegate, RuleIds.AsyncLambdaVoidDelegate, RuleIds.AsyncLambdaVoidDelegate], Rules(findings));
        Assert.Equal("async () =>", findings[0].Evidence.Snippet);
    }

    [Fact]
    public async Task AsyncLambdaOverFuncTaskOrEventHandler_IsNotFlagged()
    {
        var findings = await RunAsync("""
            public class C
            {
                public event EventHandler? Changed;
                public async Task M(IWork w)
                {
                    Func<Task> f = async () => await Task.Delay(1);
                    await Task.Run(async () => await Task.Delay(1));
                    Changed += async (s, e) => await Task.Delay(1);
                    await f();
                }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task DroppedTaskCall_IsAsync004()
    {
        var findings = await RunAsync("public class C { public async Task M(IWork w) { w.RunAsync(); await Task.Delay(1); } }");

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.DiscardedTask, finding.RuleId);
        Assert.Equal("w.RunAsync()", finding.Evidence.Snippet);
    }

    [Fact]
    public async Task ConsumedTasks_AreNotFlagged()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task A(IWork w) { await w.RunAsync(); }
                public Task B(IWork w) { return w.RunAsync(); }
                public Task C2(IWork w) => w.RunAsync();
                public async Task D(IWork w) { var t = w.RunAsync(); await t; }
                public async Task E(IWork w) { var a = w.RunAsync(); var b = w.CountAsync(); await Task.WhenAll(a, b); }
                public void F(List<int> xs) { xs.Add(1); }
                public Task<int> G(IWork w) { var t = w.CountAsync(); return t; }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task TaskAssignedToLocalButNeverUsed_IsAsync004()
    {
        var findings = await RunAsync("public class C { public async Task M(IWork w) { var t = w.RunAsync(); await Task.Delay(1); } }");

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.DiscardedTask, finding.RuleId);
        Assert.Contains("never awaited", finding.Evidence.Reason);
    }

    [Fact]
    public async Task VoidLambdaAndArrowBodyDroppingATask_AreAsync004()
    {
        var findings = await RunAsync("""
            public class C
            {
                public void A(List<int> ids, IWork w) { ids.ForEach(id => w.RunAsync()); }
                public void B(IWork w) => w.RunAsync();
            }
            """);

        Assert.Equal([RuleIds.DiscardedTask, RuleIds.DiscardedTask], Rules(findings));
    }

    [Fact]
    public async Task DroppedTaskRun_IsAsync016()
    {
        var findings = await RunAsync("public class C { public void M(IWork w) { Task.Run(async () => await w.RunAsync()); Task.Factory.StartNew(() => 1); } }");

        Assert.Equal([RuleIds.FireAndForget, RuleIds.FireAndForget], Rules(findings));
        Assert.All(findings, finding => Assert.Null(finding.Confidence));
    }

    [Fact]
    public async Task DiscardedTask_IsAsync016_AndSupervisedBodyLowersConfidence()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task Echo() => await Task.Delay(1);
                public void M()
                {
                    _ = Echo();
                    _ = Task.Run(async () => { try { await Echo(); } catch (Exception) { } });
                }
            }
            """);

        Assert.Equal([RuleIds.FireAndForget, RuleIds.FireAndForget], Rules(findings));
        Assert.Null(findings[0].Confidence);
        Assert.Equal(Confidence.Medium, findings[1].Confidence);
    }

    [Fact]
    public async Task StoredTaskRun_IsNotFlagged_AndDiscardOfNonTaskIsNotFlagged()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task M()
                {
                    var t = Task.Run(() => 1);
                    _ = int.Parse("1");
                    await t;
                }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task DroppedWhenAll_IsAsync020()
    {
        var findings = await RunAsync("public class C { public void M(Task a, Task b) { Task.WhenAll(a, b); _ = Task.WhenAny(a, b); } }");

        Assert.Equal([RuleIds.AggregateNotObserved, RuleIds.AggregateNotObserved], Rules(findings));
    }

    [Fact]
    public async Task TestProject_FindingsAreInformationalAndHiddenByDefault()
    {
        const string source = "public class C { public async void Run() { await Task.Delay(1); } }";

        Assert.Empty(await TestCompilation.AnalyzeAsync(AuditProfile.TaskConsumption, source, extraReferenceAssemblies: "xunit.core"));
        var finding = Assert.Single(await TestCompilation.AnalyzeAsync(AuditProfile.TaskConsumption, source, includeTestCode: true, extraReferenceAssemblies: "xunit.core"));
        Assert.Equal(Severity.Informational, finding.Severity);
    }
}
