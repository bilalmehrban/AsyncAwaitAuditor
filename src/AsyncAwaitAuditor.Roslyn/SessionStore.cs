using System.Collections.Concurrent;
using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class SessionStore : IDisposable
{
    private readonly ConcurrentDictionary<string, WorkspaceSession> sessions = new();

    public void Add(WorkspaceSession session) => sessions[session.SessionId] = session;

    public WorkspaceSession GetFresh(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new AuditException(ErrorCode.InvalidArgument, "sessionId is required.");
        }

        if (!sessions.TryGetValue(sessionId, out var session))
        {
            throw new AuditException(ErrorCode.StaleSession, $"Unknown session '{sessionId}'. Call load_solution.");
        }

        var changed = session.LoadedFileTimestamps.FirstOrDefault(entry => !File.Exists(entry.Key) || File.GetLastWriteTimeUtc(entry.Key) != entry.Value);
        return changed.Key is null
            ? session
            : throw new AuditException(ErrorCode.StaleSession, $"Source changed since load: {Path.GetRelativePath(session.SolutionDirectory, changed.Key)}. Call load_solution again.");
    }

    public void Dispose()
    {
        foreach (var session in sessions.Values)
        {
            session.Workspace.Dispose();
        }
    }
}
