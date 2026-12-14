using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Roslyn;

public class CancellationTests
{
    private const string Header = """
        using Microsoft.AspNetCore.Mvc;
        public interface IClient
        {
            Task<string> GetAsync(string url);
            Task<string> GetAsync(string url, CancellationToken ct);
            Task OptionalAsync(CancellationToken ct = default);
            Task NoTokenAsync();
        }
        """;

    private static readonly int HeaderLines = Header.Count(character => character == '\n') + 1;

    private static Task<IReadOnlyList<Finding>> RunAsync(string body, AuditProfile profile = AuditProfile.Cancellation) =>
        TestCompilation.AnalyzeAsync(profile, Header + "\n" + body);

    private static string[] Rules(IReadOnlyList<Finding> findings) => findings.Select(finding => finding.RuleId).ToArray();

    [Fact]
    public async Task TokenInScopeButNotForwarded_IsAsync006()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task A(IClient c, CancellationToken ct) { await c.GetAsync("x"); await c.OptionalAsync(); await Task.Delay(1); }
            }
            """);

        Assert.Equal([RuleIds.MissingCancellationForwarding, RuleIds.MissingCancellationForwarding, RuleIds.MissingCancellationForwarding], Rules(findings));
        Assert.Contains("'ct'", findings[0].Evidence.Reason);
    }

    [Fact]
    public async Task ForwardedOrUncancellable_IsNotFlagged()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task A(IClient c, CancellationToken ct) { await c.GetAsync("x", ct); await c.OptionalAsync(ct); await c.NoTokenAsync(); await Task.Delay(1, ct); }
                public async Task B(IClient c) { await c.GetAsync("x"); }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task TokenInOuterMethodReachesLambda()
    {
        var findings = await RunAsync("public class C { public Task A(IClient c, CancellationToken ct) => Task.Run(async () => await c.GetAsync(\"x\")); }");

        Assert.Equal([RuleIds.MissingCancellationForwarding], Rules(findings));
    }

    [Fact]
    public async Task ControllerActionsWithoutToken_AreOneAsync007PerController_ButPlainClassIsNot()
    {
        var findings = await RunAsync("""
            public class Api : ControllerBase
            {
                public async Task<string> Get(IClient c) => await c.GetAsync("x");
                public async Task<string> Other(IClient c) => await c.GetAsync("y");
                public async Task Uncancellable(IClient c) => await c.NoTokenAsync();
                public async Task<string> WithToken(IClient c, CancellationToken ct) => await c.GetAsync("z", ct);
            }
            public class Plain { public async Task<string> Get(IClient c) => await c.GetAsync("x"); }
            """);

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.RequestCancellationDropped, finding.RuleId);
        Assert.Contains("Get", finding.Evidence.Reason);
        Assert.Contains("Other", finding.Evidence.Reason);
        Assert.DoesNotContain("Uncancellable", finding.Evidence.Reason);
        Assert.DoesNotContain("WithToken", finding.Evidence.Reason);
    }

    [Fact]
    public async Task ControllerActionCallingOnlyUncancellableApis_IsNotFlagged()
    {
        var findings = await RunAsync("public class Api : ControllerBase { public async Task Run(IClient c) => await c.NoTokenAsync(); }");

        Assert.Empty(findings);
    }

    [Fact]
    public async Task NoneOrDefaultTokenWhileTokenInScope_IsAsync015()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task A(IClient c, CancellationToken ct)
                {
                    await c.GetAsync("x", CancellationToken.None);
                    await c.GetAsync("x", default);
                    await c.GetAsync("x", default(CancellationToken));
                }

                public async Task B(IClient c) { await c.GetAsync("x", CancellationToken.None); }
            }
            """);

        Assert.Equal([RuleIds.CancellationTokenReplaced, RuleIds.CancellationTokenReplaced, RuleIds.CancellationTokenReplaced], Rules(findings));
    }

    [Fact]
    public async Task NoneTokenWithExplanatoryComment_IsNotFlagged() =>
        Assert.Empty(await RunAsync("""
            public class C
            {
                public async Task A(IClient c, CancellationToken ct)
                {
                    // Must complete even if the client disconnects.
                    await c.GetAsync("x", CancellationToken.None);
                }
            }
            """));

    [Fact]
    public async Task UndisposedCancellationTokenSource_IsAsync026()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task A(IClient c, CancellationToken ct)
                {
                    var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(10);
                    await c.GetAsync("x", cts.Token);
                }
            }
            """);

        Assert.Equal([RuleIds.CancellationSourceLeak], Rules(findings));
    }

    [Fact]
    public async Task DisposedOrEscapingSources_AreNotFlagged()
    {
        var findings = await RunAsync("""
            public class C
            {
                private CancellationTokenSource? field;
                public async Task A(IClient c) { using var cts = new CancellationTokenSource(); await c.GetAsync("x", cts.Token); }
                public async Task B(IClient c) { var cts = new CancellationTokenSource(); try { await c.GetAsync("x", cts.Token); } finally { cts.Dispose(); } }
                public async Task D(IClient c) { using (var cts = new CancellationTokenSource()) { await c.GetAsync("x", cts.Token); } }
                public CancellationTokenSource E() { var cts = new CancellationTokenSource(); return cts; }
                public void F() { var cts = new CancellationTokenSource(); field = cts; }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task WhenAnyDelay_FlaggedUnlessCancelledThroughLocalSource()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task NoToken(Task work) { var d = Task.Delay(100); await Task.WhenAny(work, d); }
                public async Task CallerToken(Task work, CancellationToken ct) { var d = Task.Delay(-1, ct); await Task.WhenAny(work, d); }
                public async Task Direct(Task work) { await Task.WhenAny(work, Task.Delay(100)); }
                public async Task NeverCancelled(Task work) { using var cts = new CancellationTokenSource(); await Task.WhenAny(work, Task.Delay(100, cts.Token)); }
                public async Task Cancelled(Task work)
                {
                    using var cts = new CancellationTokenSource();
                    var d = Task.Delay(100, cts.Token);
                    if (await Task.WhenAny(work, d) == work) { cts.Cancel(); }
                }

                public async Task NotRaced(CancellationToken ct) { await Task.Delay(100, ct); }
            }
            """);

        var leaks = findings.Where(finding => finding.RuleId == RuleIds.CancellationSourceLeak).ToList();
        Assert.Equal([3, 4, 5, 6], leaks.Select(finding => finding.Location.StartLine - HeaderLines).ToArray());
    }

    [Fact]
    public async Task NoneTokenInsideController_IsAsync007MediumConfidence_ButNotOutsideOrWhenCommented()
    {
        var findings = await RunAsync("""
            public class Api : ControllerBase
            {
                private async Task Echo(IClient c) { await c.GetAsync("x", CancellationToken.None); }
                private async Task Commented(IClient c)
                {
                    // Cleanup must finish after the client leaves.
                    await c.GetAsync("x", CancellationToken.None);
                }
            }
            public class Plain { public async Task Echo(IClient c) { await c.GetAsync("x", CancellationToken.None); } }
            """);

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.RequestCancellationDropped, finding.RuleId);
        Assert.Equal(Confidence.Medium, finding.Confidence);
    }

    [Fact]
    public async Task TaskCompletionSource_RequiresRunContinuationsAsynchronously()
    {
        var findings = await RunAsync("""
            public class C
            {
                public void A(TaskCreationOptions dynamicOptions)
                {
                    var bad1 = new TaskCompletionSource<int>();
                    var bad2 = new TaskCompletionSource();
                    var bad3 = new TaskCompletionSource<int>(TaskCreationOptions.AttachedToParent);
                    TaskCompletionSource<int> bad4 = new();
                    var ok1 = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var ok2 = new TaskCompletionSource<int>(TaskCreationOptions.AttachedToParent | TaskCreationOptions.RunContinuationsAsynchronously);
                    var unknown = new TaskCompletionSource<int>(dynamicOptions);
                }
            }
            """, AuditProfile.TaskConsumption);

        Assert.Equal([RuleIds.TaskCompletionSourceInline, RuleIds.TaskCompletionSourceInline, RuleIds.TaskCompletionSourceInline, RuleIds.TaskCompletionSourceInline], Rules(findings));
    }
}
