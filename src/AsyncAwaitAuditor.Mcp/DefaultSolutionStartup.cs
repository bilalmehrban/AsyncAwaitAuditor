using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Roslyn;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AsyncAwaitAuditor.Mcp;

// Reads the explicit --solution <path> argument (surfaced by the host's command-line configuration); there is no cwd fallback.
public sealed class DefaultSolutionStartup(IConfiguration configuration, SolutionLoader loader, SessionStore sessions, ILogger<DefaultSolutionStartup> logger) : IHostedService
{
    private const string SolutionKey = "solution";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (configuration[SolutionKey] is { Length: > 0 } path)
        {
            sessions.SetDefault(LoadDefaultAsync(path));
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task<string> LoadDefaultAsync(string path)
    {
        try
        {
            var session = await loader.LoadAsync(path, CancellationToken.None);
            sessions.Add(session);
            logger.LogInformation("Default solution loaded: {Path} (session {SessionId})", session.SolutionPath, session.SessionId);
            return session.SessionId;
        } catch (AuditException exception)
        {
            logger.LogError("--solution '{Path}' could not be loaded: {Message}", path, exception.Message);
            throw;
        } catch (Exception exception)
        {
            logger.LogError(exception, "--solution '{Path}' failed to load.", path);
            throw new AuditException(ErrorCode.WorkspaceIncomplete, $"--solution '{path}' failed to load: {exception.Message}");
        }
    }
}
