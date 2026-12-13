namespace AsyncAwaitAuditor.Contracts;

public sealed class AuditException(ErrorCode error, string message) : Exception(message)
{
    public ErrorCode Error { get; } = error;

    public ToolError ToToolError() => new(Error, Message);
}
