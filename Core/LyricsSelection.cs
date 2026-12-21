namespace SonoLyrics;

public sealed class MatchChoice
{
    internal const int WaitSeconds = 10;
    private readonly TaskCompletionSource<Candidate> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long deadline = Environment.TickCount64 + WaitSeconds * 1000;
    public MatchChoice(Candidate[] options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Length, 2);
        Options = Array.AsReadOnly(options);
    }
    public IReadOnlyList<Candidate> Options { get; }
    public int Remaining => (int)Math.Max(0, (deadline - Environment.TickCount64 + 999) / 1000);

    public bool Select(Candidate option) => Remaining > 0 && Options.Contains(option) && completion.TrySetResult(option);

    internal async Task<Candidate> WaitAsync(CancellationToken token)
    {
        try
        {
            var delay = TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64));
            return await completion.Task.WaitAsync(delay, token);
        }
        catch (TimeoutException) { return Options[0]; }
        finally { completion.TrySetCanceled(); }
    }
}

public sealed record SearchResults(long Revision, Candidate[] Items, bool Failed);

public sealed partial class LyricsSession
{
    private volatile MatchChoice? pending;
    public MatchChoice? Pending => pending;
    public long Revision => Interlocked.Read(ref revision);

    private async Task<T> TimedAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(timeoutMs);
        return await work(timeout.Token).WaitAsync(timeout.Token);
    }

    private async Task<Lyrics> ResolveAsync(SearchProvider provider, Track track, CancellationToken token)
    {
        var ranked = await TimedAsync(ct => provider.RankedAsync(track, ct), token);
        if (ranked.Length == 0) return new(Status.Missing, provider.Name);
        var best = ranked[0];
        var close = ranked.TakeWhile(c => best.Score - c.Score <= Matcher.CloseGap).ToArray();
        if (close.Length > 1)
        {
            var choice = new MatchChoice(close);
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                pending = choice;
            }
            try { best = await choice.WaitAsync(token); }
            finally
            {
                lock (gate) if (pending == choice) pending = null;
            }
        }
        token.ThrowIfCancellationRequested();
        var result = await TimedAsync(best.Load, token);
        return result with { Match = $"{best.Id} · {best.Score}/100" };
    }

    public async Task<SearchResults> SearchAsync(string query, CancellationToken token)
    {
        var ticket = Revision;
        query = query.Trim();
        if (query.Length == 0) return new(ticket, [], false);

        async Task<Candidate[]?> SearchOne(SearchProvider source)
        {
            try { return await TimedAsync(ct => source.SearchAsync(query, null, ct), token); }
            catch (Exception)
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
        }

        var batches = await Task.WhenAll(Volatile.Read(ref sources).OfType<SearchProvider>().Select(SearchOne));
        token.ThrowIfCancellationRequested();
        var items = batches.SelectMany(b => b ?? []).DistinctBy(c => (c.Source, c.Id)).ToArray();
        return new(ticket, items, batches.Any(b => b == null));
    }

    // Only replace the displayed lyrics once a manual selection has actually loaded.
    public async Task<Status> ApplyAsync(SearchResults results, Candidate selected, CancellationToken token)
    {
        if (Revision != results.Revision || !results.Items.Contains(selected)) return Status.Missing;
        Lyrics result;
        try { result = await TimedAsync(selected.Load, token); }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return Status.Unavailable;
        }
        if (!Valid(result)) return result.Status == Status.Missing ? Status.Missing : Status.Unavailable;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (revision != results.Revision) return Status.Missing;
            revision++;
            pending = null;
            active?.Cancel();
            Current = result with { Match = "Manual · " + selected.Id };
            return result.Status;
        }
    }
}
