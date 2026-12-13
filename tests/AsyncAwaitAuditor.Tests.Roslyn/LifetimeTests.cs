using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Roslyn;

public class LifetimeTests
{
    private const string Header = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        namespace Microsoft.EntityFrameworkCore { public class DbContext : IDisposable { public void Dispose() { } } }
        public class AppDb : Microsoft.EntityFrameworkCore.DbContext { public Task SaveAsync() => Task.CompletedTask; }
        public class Res : IDisposable { public Task WorkAsync() => Task.CompletedTask; public void Dispose() { } }
        """;

    private static Task<IReadOnlyList<Finding>> RunAsync(string body) => TestCompilation.AnalyzeAsync(AuditProfile.Lifetime, Header + "\n" + body);

    private static string[] Rules(IReadOnlyList<Finding> findings) => findings.Select(finding => finding.RuleId).ToArray();

    [Fact]
    public async Task DetachedWorkCapturingHttpContextAndDbContext_IsFlagged()
    {
        var findings = await RunAsync("""
            public class Api(AppDb db) : ControllerBase
            {
                public IActionResult A()
                {
                    Task.Run(async () => { var id = HttpContext.TraceIdentifier; await db.SaveAsync(); });
                    return Ok();
                }

                public IActionResult B(HttpContext context)
                {
                    ThreadPool.QueueUserWorkItem(_ => Console.WriteLine(context.Request.Path));
                    _ = Task.Run(() => Request.Path);
                    return Ok();
                }
            }
            """);

        Assert.Equal(
            [RuleIds.HttpContextCapture, RuleIds.DetachedScopedCapture, RuleIds.HttpContextCapture, RuleIds.HttpContextCapture],
            Rules(findings));
    }

    [Fact]
    public async Task AwaitedWorkOrValuesCopiedBeforehand_IsNotFlagged()
    {
        var findings = await RunAsync("""
            public class Api(AppDb db) : ControllerBase
            {
                public async Task<IActionResult> A()
                {
                    await Task.Run(() => HttpContext.TraceIdentifier);
                    var id = HttpContext.TraceIdentifier;
                    Task.Run(() => Console.WriteLine(id));
                    Task.Run(async () => { await using var scoped = new AppDb(); await scoped.SaveAsync(); });
                    return Ok();
                }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task ReturningTaskInsideUsing_IsAsync009()
    {
        var findings = await RunAsync("""
            public class C
            {
                public Task A() { using var r = new Res(); return r.WorkAsync(); }
                public Task B() { using (var r = new Res()) { return r.WorkAsync(); } }
            }
            """);

        Assert.Equal([RuleIds.OperationOutlivesResource, RuleIds.OperationOutlivesResource], Rules(findings));
    }

    [Fact]
    public async Task AwaitedInsideUsingOrUnrelatedReturn_IsNotFlagged()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task A() { using var r = new Res(); await r.WorkAsync(); }
                public async Task B() { using (var r = new Res()) { return; } }
                public Task D() { using var r = new Res(); return Task.CompletedTask; }
                public Task E(Res shared) { return shared.WorkAsync(); }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task SemaphoreReleaseOutsideFinally_IsAsync037()
    {
        var findings = await RunAsync("""
            public class C
            {
                private readonly SemaphoreSlim gate = new(1);
                public async Task Bad() { await gate.WaitAsync(); await Task.Delay(1); gate.Release(); }
                public async Task Good() { await gate.WaitAsync(); try { await Task.Delay(1); } finally { gate.Release(); } }
                public async Task<bool> Timed() { if (!await gate.WaitAsync(10)) { return false; } gate.Release(); return true; }
                public Task AcquireOnly() => gate.WaitAsync();
                public async Task AcquireElsewhereReleased() { await gate.WaitAsync(); }
            }
            """);

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.SemaphoreNotReleasedInFinally, finding.RuleId);
        Assert.Equal(Confidence.Medium, finding.Confidence);
    }
}
