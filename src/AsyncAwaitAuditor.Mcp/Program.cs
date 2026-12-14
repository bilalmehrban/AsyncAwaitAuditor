using AsyncAwaitAuditor.Mcp;
using AsyncAwaitAuditor.Roslyn;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton<SolutionLoader>();
builder.Services.AddSingleton<SessionStore>();
// Command line only: the merged host configuration also reads environment variables and appsettings, which must not trigger a solution load.
builder.Services.AddSingleton(new DefaultSolutionOptions(new ConfigurationBuilder().AddCommandLine(args).Build()["solution"]));
builder.Services.AddHostedService<DefaultSolutionStartup>();
builder.Services.AddSingleton(new ReportWriter(new ConfigurationBuilder().AddCommandLine(args).Build()["report-dir"]));
builder.Services
    .AddMcpServer(options => options.ServerInstructions = ServerInstructions.Text)
    .WithStdioServerTransport()
    .WithTools<AuditTools>()
    .WithTools<AnalysisTools>();

await builder.Build().RunAsync();
