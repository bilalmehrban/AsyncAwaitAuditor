using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Roslyn;

public class ConcurrencyTests
{
    private const string Header = """
        using System.Collections.Concurrent;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        public interface IClient { Task<string> GetAsync(string url); }
        """;

    private static Task<IReadOnlyList<Finding>> RunAsync(string body) => TestCompilation.AnalyzeAsync(AuditProfile.Concurrency, Header + "\n" + body);

    private static string[] Rules(IReadOnlyList<Finding> findings) => findings.Select(finding => finding.RuleId).ToArray();

    [Fact]
    public async Task TaskRunOverTrivialExpression_IsAsync022()
    {
        var findings = await RunAsync("""
            public class C
            {
                public Task<string> A() => Task.Run(() => Guid.NewGuid().ToString());
                public Task<int> B() => Task.Run(() => 42);
                public Task<int> D(int x) => Task.Run(() => { return x + 1; });
                public Task<int> E(byte[] data) => Task.Run(() => data.Length + 1);
            }
            """);

        Assert.Equal(Enumerable.Repeat(RuleIds.TaskRunTrivialWork, 4).ToArray(), Rules(findings));
        Assert.All(findings, finding => Assert.Equal(Severity.Low, finding.Severity));
    }

    [Fact]
    public async Task TaskRunOverRealWork_IsNotAsync022()
    {
        var findings = await RunAsync("""
            public class Service { public int Compute(int n) => n; public int Prop => 1; }
            public class C(Service service)
            {
                public Task<int> Loop(int n) => Task.Run(() => { var sum = 0; for (var i = 0; i < n; i++) { sum += i; } return sum; });
                public Task<int> Call(int n) => Task.Run(() => service.Compute(n));
                public Task<int> Property() => Task.Run(() => service.Prop);
                public Task<Service> Create() => Task.Run(() => new Service());
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task TaskRunAroundAsyncWorkInController_IsAsync045()
    {
        var findings = await RunAsync("""
            public class Api(IClient client) : ControllerBase
            {
                public async Task<string> Awaited() => await Task.Run(async () => await client.GetAsync("x"));
                public Task<string> Returned() => Task.Run(() => client.GetAsync("x"));
                public async Task<string> Blocking() => await Task.Run(() => client.GetAsync("x").Result);
                public async Task Detached() { _ = Task.Run(async () => await client.GetAsync("x")); await Task.Yield(); }
            }
            public class Plain(IClient client) { public async Task<string> Awaited() => await Task.Run(async () => await client.GetAsync("x")); }
            """);

        Assert.Equal([RuleIds.TaskRunOnRequestPath, RuleIds.TaskRunOnRequestPath], Rules(findings));
    }

    [Fact]
    public async Task TaskRunOverBlockingLoop_IsAsync023_ButCpuLoopAndLongRunningAreNot()
    {
        var findings = await RunAsync("""
            public class C
            {
                public Task A(BlockingCollection<int> queue) => Task.Run(() => { foreach (var item in queue.GetConsumingEnumerable()) { } });
                public Task B() => Task.Run(() => { while (true) { Thread.Sleep(1000); } });
                public Task Cpu(int n) => Task.Run(() => { for (var i = 0; i < n; i++) { Math.Sqrt(i); } });
                public Task LongRunning() => Task.Factory.StartNew(() => { while (true) { Thread.Sleep(1000); } }, TaskCreationOptions.LongRunning);
                public Task Group() => Task.Run(ProcessQueue);
                private void ProcessQueue() { while (true) { Thread.Sleep(1000); } }
                public Task Once() => Task.Run(() => Thread.Sleep(1000));
            }
            """);

        Assert.Equal(Enumerable.Repeat(RuleIds.TaskRunBlockingLoop, 3).ToArray(), Rules(findings));
    }

    [Fact]
    public async Task ContinueWith_IsAsync024_AdvisoryWhenSchedulerOrStateNeeded()
    {
        var findings = await RunAsync("""
            public class C
            {
                public Task A(Task t) => t.ContinueWith(_ => { });
                public Task B(Task t) => t.ContinueWith(_ => { }, TaskScheduler.Default);
            }
            """);

        Assert.Equal([RuleIds.ContinueWithMisuse, RuleIds.ContinueWithMisuse], Rules(findings));
        Assert.Equal([Severity.Medium, Severity.Low], findings.Select(finding => finding.Severity).ToArray());
    }

    [Fact]
    public async Task MonitorOrMutexHeldAcrossAwait_IsAsync038()
    {
        var findings = await RunAsync("""
            public class C
            {
                private readonly object gate = new();
                private readonly Mutex mutex = new();
                public async Task A() { Monitor.Enter(gate); try { await Task.Delay(1); } finally { Monitor.Exit(gate); } }
                public async Task B() { mutex.WaitOne(); await Task.Delay(1); mutex.ReleaseMutex(); }
                public async Task Safe() { Monitor.Enter(gate); Monitor.Exit(gate); await Task.Delay(1); }
                public void Sync() { Monitor.Enter(gate); Monitor.Exit(gate); }
            }
            """);

        Assert.Equal([RuleIds.LockAcrossAwait, RuleIds.LockAcrossAwait], Rules(findings));
    }
}
