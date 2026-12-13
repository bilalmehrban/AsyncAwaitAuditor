using AsyncAwaitAuditor.Contracts;
using ModelContextProtocol.Protocol;

namespace AsyncAwaitAuditor.Mcp;

public static class ToolResponse
{
    private static readonly TimeSpan AnalysisTimeout = TimeSpan.FromMinutes(5);

    public static async Task<CallToolResult> RunAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AnalysisTimeout);
        try
        {
            return Ok(await operation(timeout.Token));
        } catch (AuditException exception)
        {
            return Fail(exception.ToToolError());
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Fail(new ToolError(ErrorCode.AnalysisTimeout, $"Analysis exceeded {AnalysisTimeout}."));
        }
    }

    private static CallToolResult Ok<T>(T value) => Result(ToolJson.Serialize(value), isError: false);

    private static CallToolResult Fail(ToolError error) => Result(ToolJson.Serialize(error), isError: true);

    private static CallToolResult Result(string json, bool isError) => new()
    {
        Content = [new TextContentBlock { Text = json }],
        IsError = isError,
    };
}
