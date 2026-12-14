using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Roslyn;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Mcp;

public static class ToolArgs
{
    public static IReadOnlyCollection<AuditProfile> ParseProfiles(string[]? names) =>
        names is null or { Length: 0 } ? Enum.GetValues<AuditProfile>().ToHashSet() : names.Select(name => Parse<AuditProfile>(name, "profile")).ToHashSet();

    public static T Parse<T>(string? name, string argument, T fallback = default) where T : struct, Enum =>
        string.IsNullOrWhiteSpace(name)
            ? fallback
            : Enum.TryParse<T>(name, ignoreCase: true, out var value) && Enum.IsDefined(value)
                ? value
                : throw new AuditException(ErrorCode.InvalidArgument, $"Unknown {argument} '{name}'. Valid: {string.Join(", ", Enum.GetNames<T>())}.");

    public static Task<CallToolResult> FindAsync(SessionStore sessions, string? sessionId, IReadOnlyCollection<AuditProfile> profiles, FindingsOptions options, CancellationToken cancellationToken) =>
        ToolResponse.RunAsync(async token => await AuditService.FindAsync(await sessions.ResolveAsync(sessionId), profiles, options, token), cancellationToken);
}
