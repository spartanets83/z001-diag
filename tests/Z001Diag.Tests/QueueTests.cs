using Z001Diag.Protocols;
namespace Z001Diag.Tests;

public sealed class QueueTests
{
    [Fact]
    public async Task PrioritiesAreFifoAndCancellationReleasesTheSlot()
    {
        RequestQueue queue = new();
        var token = TestContext.Current.CancellationToken;
        await queue.EnterAsync(RequestPriority.User, token);
        var scan = queue.EnterAsync(RequestPriority.ModuleScan, token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var gone = queue.EnterAsync(RequestPriority.User, cancelled.Token);
        var one = queue.EnterAsync(RequestPriority.Live, token);
        var two = queue.EnterAsync(RequestPriority.Live, token);
        cancelled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gone);
        queue.Leave(); await one.WaitAsync(TimeSpan.FromSeconds(1), token);
        Assert.False(two.IsCompleted); Assert.False(scan.IsCompleted);
        queue.Leave(); await two; queue.Leave(); await scan; queue.Leave();
    }
}
