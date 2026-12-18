namespace Frelis.SPO.Security.Passwords;

// Holds a slot until Argon2 releases its working memory, even when the caller cancels an in-progress hash.
internal sealed class HashGuard : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim running;
    private readonly int maxWaiting;
    private readonly TimeProvider clock;
    private int waiting;

    internal HashGuard(int concurrency, TimeProvider? clock = null)
    {
        running = new SemaphoreSlim(concurrency, concurrency);
        maxWaiting = checked(concurrency * 4);
        this.clock = clock ?? TimeProvider.System;
    }

    internal async ValueTask<(bool Accepted, T Value)> RunAsync<T>(Func<T> compute, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!running.Wait(0) && !await EnterQueueAsync(cancellationToken).ConfigureAwait(false))
            return (false, default!);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (true, await Task.Run(compute, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            running.Release();
        }
    }

    private async ValueTask<bool> EnterQueueAsync(CancellationToken cancellationToken)
    {
        var count = Interlocked.Increment(ref waiting);
        try
        {
            if (count > maxWaiting)
                return false;

            using var timeout = new CancellationTokenSource(WaitLimit, clock);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
            try
            {
                await running.WaitAsync(wait.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }
        finally
        {
            Interlocked.Decrement(ref waiting);
        }
    }

    public void Dispose() => running.Dispose();
}
