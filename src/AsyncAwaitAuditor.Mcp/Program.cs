using AsyncAwaitAuditor.Mcp;
using AsyncAwaitAuditor.Roslyn;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton<SolutionLoader>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddHostedService<DefaultSolutionStartup>();
builder.Services
    .AddMcpServer(options => options.ServerInstructions = ServerInstructions.Text)
    .WithStdioServerTransport()
    .WithTools<AuditTools>();

await builder.Build().RunAsync();
