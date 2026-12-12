namespace Z001Diag.Protocols;

public enum RequestPriority { User, Live, ModuleScan, Research }

internal sealed class RequestQueue
{
    private readonly PriorityQueue<TaskCompletionSource, (RequestPriority, long)> waiting = new();
    private long sequence;
    private bool busy;

    internal async Task EnterAsync(RequestPriority priority, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TaskCompletionSource waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => waiter.TrySetCanceled(token));
        lock (waiting)
        {
            if (!busy)
            {
                token.ThrowIfCancellationRequested();
                busy = true;
                return;
            }
            waiting.Enqueue(waiter, (priority, sequence++));
        }
        await waiter.Task;
    }

    internal void Leave()
    {
        lock (waiting)
        {
            while (waiting.TryDequeue(out var next, out _))
                if (next.TrySetResult()) return;
            busy = false;
        }
    }
}
