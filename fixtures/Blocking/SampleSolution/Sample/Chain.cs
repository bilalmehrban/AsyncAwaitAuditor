namespace Sample;

public sealed class Chain
{
    public async Task<int> EntryAsync(CancellationToken cancellationToken) => await MiddleAsync(cancellationToken);

    private async Task<int> MiddleAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(1, cancellationToken);
        return await LeafAsync();
    }

    private Task<int> LeafAsync() => Task.FromResult(1);
}
