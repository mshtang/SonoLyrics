namespace SonoLyrics;

// A cancelled caller stops waiting immediately. Keep a request alive for other consumers.
internal sealed class SharedRequests<T>
{
    private sealed class Pending(CancellationTokenSource cancellation, Func<CancellationToken, Task<T>> work)
    {
        public readonly CancellationTokenSource Cancellation = cancellation;
        public readonly Lazy<Task<T>> Work = new(() => work(cancellation.Token));
        public int Waiters;
    }

    private readonly Dictionary<string, Pending> running = [];

    public async Task<T> RunAsync(string key, Func<CancellationToken, Task<T>> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Pending pending;
        lock (running)
        {
            if (!running.TryGetValue(key, out var existing))
            {
                var cancellation = new CancellationTokenSource();
                pending = new Pending(cancellation, work);
                running.Add(key, pending);
            }
            else pending = existing;
            pending.Waiters++;
        }
        try { return await pending.Work.Value.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            bool last;
            lock (running)
            {
                last = --pending.Waiters == 0;
                if (last) running.Remove(key);
            }
            if (last)
            {
                pending.Cancellation.Cancel();
                pending.Cancellation.Dispose();
            }
        }
    }
}
