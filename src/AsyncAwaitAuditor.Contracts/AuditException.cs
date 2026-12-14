namespace AsyncAwaitAuditor.Contracts;

public sealed class AuditException(ErrorCode error, string message, IReadOnlyList<string>? didYouMean = null, IReadOnlyList<string>? candidates = null) : Exception(message)
{
    public ErrorCode Error { get; } = error;

    public ToolError ToToolError() => new(Error, Message, didYouMean, candidates);
}
