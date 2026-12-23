namespace SonoLyrics;

public sealed partial class LyricsSession(IEnumerable<IProvider> providers, string cachePath, int timeoutMs = 4500)
{
    internal readonly LyricsCache Cache = new(cachePath);
    private readonly object gate = new();
    private CancellationTokenSource? active;
    private long revision;
    private Track? playing;
    private Task? inflight;
    private IProvider[] sources = providers.ToArray();
    public void SetSources(IProvider[] next)
    {
        lock (gate)
        {
            active?.Cancel();
            Cache.Invalidate();
            Cache.ResetMemory();
            Volatile.Write(ref sources, next);
        }
    }
    public Lyrics? Current { get; private set; }
    public string? MatchWarning { get; private set; }

    public Task ChangeAsync(Track? track)
    {
        lock (gate)
        {
            if (track != null && playing == track && active is { IsCancellationRequested: false }
                && inflight is { IsCompleted: false }) return inflight;
            active?.Cancel();
            Cache.Invalidate();
            Cache.ActiveBody = null;
            playing = track;
            MatchWarning = null;
            Current = null;
            pending = null;
            revision++;
            if (track == null) { active = null; return Task.CompletedTask; }
            active = new();
            return inflight = RunAsync(track, revision, Cache.Generation, active);
        }
    }

    private async Task RunAsync(Track track, long ticket, long epoch, CancellationTokenSource request)
    {
        try
        {
            var result = await Task.Run(() => LookupAsync(track, epoch, request.Token), request.Token).ConfigureAwait(false);
            lock (gate) if (ticket == revision) Current = result;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            lock (gate) if (active == request) active = null;
            request.Dispose();
        }
    }

    private async Task<Lyrics> LookupAsync(Track track, long epoch, CancellationToken token)
    {
        bool failed = false;
        var selected = Cache.Match(Identity(track), true);
        var order = Volatile.Read(ref sources);
        foreach (var provider in order.OrderByDescending(p => p.Name == selected?.Source))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var result = provider is SearchProvider catalog
                    ? await ResolveAsync(catalog, track, selected?.Source == catalog.Name ? selected : null, epoch, token)
                    : await SimpleAsync(provider, track, epoch, token);
                token.ThrowIfCancellationRequested();
                if (result.Status == Status.Missing) continue;
                if (Valid(result)) return result;
                failed = true;
            }
            catch (Exception)
            {
                token.ThrowIfCancellationRequested();
                failed = true;
            }
        }
        return new(failed ? Status.Unavailable : Status.Missing);
    }

    private async Task<Lyrics> SimpleAsync(IProvider provider, Track track, long epoch, CancellationToken token)
    {
        var key = provider.Name + "|" + Identity(track);
        if (provider.CacheAllowed && Cache.Body(key, out _) is { } hit) return hit;
        var result = await TimedAsync(ct => provider.FindAsync(track, ct), token);
        if (provider.CacheAllowed && Valid(result)) Cache.SaveBody(key, result, epoch);
        return result;
    }

    internal static bool Valid(Lyrics result) => result.Status switch
    {
        Status.Plain => !string.IsNullOrWhiteSpace(result.Text),
        Status.Synced => result.Lines is { Length: > 0 } lines
            && lines.All(l => l is { StartMs: >= 0, Text: not null })
            && lines.SequenceEqual(lines.OrderBy(l => l.StartMs)),
        _ => false
    };
}

