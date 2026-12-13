namespace Sample;

public sealed class Blocking
{
    public int ResultBlock(Task<int> work) => work.Result;

    public void WaitBlock(Task work) => work.Wait();

    public void AwaiterBlock(Task work) => work.GetAwaiter().GetResult();

    public async Task<int> Correct(Task<int> work) => await work;
}
