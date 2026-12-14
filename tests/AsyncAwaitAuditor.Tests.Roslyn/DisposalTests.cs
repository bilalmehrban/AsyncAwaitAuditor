using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Roslyn;

public class DisposalTests
{
    private const string Header = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        public class Operation : IDisposable { public Task RunAsync() => Task.CompletedTask; public void Dispose() { } }
        public class AsyncOperation : IAsyncDisposable { public ValueTask DisposeAsync() => default; }
        public sealed class Holder { public Operation? Stored; }
        """;

    private static Task<IReadOnlyList<Finding>> RunAsync(string body) => TestCompilation.AnalyzeAsync(AuditProfile.Lifetime, Header + "\n" + body);

    private static string[] Rules(IReadOnlyList<Finding> findings) => findings.Select(finding => finding.RuleId).ToArray();

    [Fact]
    public async Task UndisposedLocalsInAsyncMethodOrController_AreAsync041()
    {
        var findings = await RunAsync("""
            public class C(HttpClient client)
            {
                public async Task A() { var op = new Operation(); await op.RunAsync(); }
                public async Task B() { var op = new AsyncOperation(); await Task.Delay(1); }
                public async Task<int> D() { var response = await client.GetAsync("x"); return (int)response.StatusCode; }
                public async Task E(CancellationToken ct) { var registration = ct.Register(() => { }); await Task.Delay(1); }
                public async Task F(CancellationToken ct) { ct.Register(() => { }); await Task.Delay(1); }
                public Task<string> TaskReturning(CancellationToken ct) { ct.Register(() => { }); return Task.FromResult("x"); }
            }
            public class Api : ControllerBase { public IActionResult G() { var op = new Operation(); return Ok(); } }
            """);

        Assert.Equal(Enumerable.Repeat(RuleIds.DisposableLeak, 7).ToArray(), Rules(findings));
    }

    [Fact]
    public async Task ReleasedReturnedStoredOrHandedOverLocals_AreNotFlagged()
    {
        var findings = await RunAsync("""
            public class C(HttpClient client, IServiceProvider services)
            {
                private Operation? field;
                private readonly Holder holder = new();
                public async Task A() { using var op = new Operation(); await op.RunAsync(); }
                public async Task B() { using (var op = new Operation()) { await op.RunAsync(); } }
                public async Task D() { await using var op = new AsyncOperation(); await Task.Delay(1); }
                public async Task E() { var op = new Operation(); try { await op.RunAsync(); } finally { op.Dispose(); } }
                public async Task<Operation> F() { var op = new Operation(); await op.RunAsync(); return op; }
                public async Task G() { var op = new Operation(); field = op; await op.RunAsync(); }
                public async Task H() { var op = new Operation(); holder.Stored = op; await op.RunAsync(); }
                public async Task I(List<Operation> owner) { var op = new Operation(); owner.Add(op); await op.RunAsync(); }
                public async Task J() { var op = new AsyncOperation(); try { await Task.Delay(1); } finally { await op.DisposeAsync(); } }
                public async Task K() { using var response = await client.GetAsync("x"); }
                public async Task L() { var op = services.GetService(typeof(Operation)); await Task.Delay(1); }
                public async Task M() { using var op = new Operation(); await op.RunAsync(); }
                public async Task N(CancellationToken ct) { using var registration = ct.Register(() => { }); await Task.Delay(1); }
                public async Task O() { var op = new Operation(); await using var d = new AsyncOperation(); Cleanup(op); await Task.Delay(1); }
                public async Task P() { var op = new Operation(); await Task.Run(() => op.Dispose()); }
                public async Task Q() { var stream = new MemoryStream(); var reader = new StringReader("x"); var tcs = new TaskCompletionSource<int>(); await Task.Delay(1); }
                public void SyncNotOnRequestPath() { var op = new Operation(); }
                private static void Cleanup(Operation op) => op.Dispose();
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task AccessorHttpContextInsideDetachedWork_IsAsync034()
    {
        var findings = await RunAsync("""
            public class Api(IHttpContextAccessor accessor) : ControllerBase
            {
                public IActionResult A()
                {
                    Task.Run(() => Console.WriteLine(accessor.HttpContext!.TraceIdentifier));
                    return Ok();
                }

                public async Task<IActionResult> B()
                {
                    var id = accessor.HttpContext!.TraceIdentifier;
                    await Task.Run(() => Console.WriteLine(accessor.HttpContext));
                    return Ok(id);
                }
            }
            """);

        var finding = Assert.Single(findings);
        Assert.Equal(RuleIds.HttpContextCapture, finding.RuleId);
        Assert.Equal(Confidence.Medium, finding.Confidence);
    }
}
