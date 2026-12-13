using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Tests.Roslyn;

public class IoRuleTests
{
    private static Task<IReadOnlyList<Finding>> RunAsync(string source) => TestCompilation.AnalyzeAsync(AuditProfile.Io, source);

    private static string[] Rules(IReadOnlyList<Finding> findings) => findings.Select(finding => finding.RuleId).ToArray();

    [Fact]
    public async Task HttpClientCreatedPerCall_IsAsync036()
    {
        var findings = await RunAsync("""
            public class C
            {
                public async Task<string> A() { var client = new HttpClient(); return await client.GetStringAsync("x"); }
                public async Task<string> B() { using (var client = new HttpClient()) { return await client.GetStringAsync("x"); } }
                public async Task<string> C2() { using var client = new HttpClient(new HttpClientHandler()); return await client.GetStringAsync("x"); }
            }
            """);

        Assert.Equal([RuleIds.HttpClientMisuse, RuleIds.HttpClientMisuse, RuleIds.HttpClientMisuse], Rules(findings));
    }

    [Fact]
    public async Task SharedOrLongLivedHttpClient_IsNotFlagged()
    {
        var findings = await RunAsync("""
            public class C
            {
                private static readonly HttpClient Shared = new HttpClient();
                private readonly Lazy<HttpClient> lazy = new(() => new HttpClient());
                private readonly HttpClient viaCtor;
                private static readonly HttpMessageHandler SharedHandler = new HttpClientHandler();
                public C() { viaCtor = new HttpClient(); }
                public void Register(List<HttpClient> clients) { clients.Add(new HttpClient()); }
                public async Task<string> UsesSharedHandler() { var client = new HttpClient(SharedHandler); return await client.GetStringAsync("x"); }
                public async Task<string> FromFactory(IHttpClientFactory factory) { using var client = factory.CreateClient(); return await client.GetStringAsync("x"); }
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task SyncReadOfRequestBody_IsAsync032()
    {
        var findings = await RunAsync("""
            using Microsoft.AspNetCore.Http;
            using System.Text.Json;
            public class C
            {
                public string A(HttpRequest request) => new StreamReader(request.Body).ReadToEnd();
                public int B(HttpRequest request) => request.Body.Read(new byte[4], 0, 4);
                public object? D(HttpRequest request) => JsonSerializer.Deserialize<object>(request.Body);
                public string E(HttpContext context) { var body = context.Request.Body; var reader = new StreamReader(body); return reader.ReadToEnd(); }
            }
            """);

        Assert.Equal([RuleIds.SyncBodyAccess, RuleIds.SyncBodyAccess, RuleIds.SyncBodyAccess, RuleIds.SyncBodyAccess], Rules(findings));
    }

    [Fact]
    public async Task AsyncReadOfRequestBody_AndSyncReadOfMemoryStream_AreNotFlagged()
    {
        var findings = await RunAsync("""
            using Microsoft.AspNetCore.Http;
            using System.Text.Json;
            public class C
            {
                public async Task<string> A(HttpRequest request) => await new StreamReader(request.Body).ReadToEndAsync();
                public async Task<object?> B(HttpRequest request) => await JsonSerializer.DeserializeAsync<object>(request.Body);
                public string D() => new StreamReader(new MemoryStream(new byte[] { 65 })).ReadToEnd();
                public int E(Stream stream) => stream.Read(new byte[4], 0, 4);
            }
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task SyncReadOverResponseHeadersReadStream_IsAsync043()
    {
        var findings = await RunAsync("""
            public class C(HttpClient client)
            {
                public async Task<string> A()
                {
                    using var response = await client.GetAsync("x", HttpCompletionOption.ResponseHeadersRead);
                    var stream = await response.Content.ReadAsStreamAsync();
                    return new StreamReader(stream).ReadToEnd();
                }

                public async Task<int> B()
                {
                    var stream = await client.GetStreamAsync("x");
                    return stream.Read(new byte[4], 0, 4);
                }
            }
            """);

        Assert.Equal([RuleIds.SyncIo, RuleIds.SyncIo], Rules(findings));
    }

    [Fact]
    public async Task SyncReadOverBufferedResponse_IsNotFlagged()
    {
        var findings = await RunAsync("""
            public class C(HttpClient client)
            {
                public async Task<string> A()
                {
                    using var response = await client.GetAsync("x");
                    var stream = await response.Content.ReadAsStreamAsync();
                    return new StreamReader(stream).ReadToEnd();
                }
            }
            """);

        Assert.Empty(findings);
    }
}
