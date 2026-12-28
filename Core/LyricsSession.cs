namespace SonoLyrics;

public sealed partial class LyricsSession(IEnumerable<IProvider> providers, string cachePath, int timeoutMs = 4500)
{
    internal readonly LyricsCache Cache = new(cachePath);
    internal LyricsSession(IEnumerable<IProvider> providers, string folder, TimeProvider clock)
        : this(providers, folder) => Cache = new(folder, clock);

    private readonly object gate = new();
    private CancellationTokenSource? active;
    private long revision;
    private Track? playing;
    private Task? inflight;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> outages = new();
    private IProvider[] sources = providers.ToArray();
    public void SetSources(IProvider[] next)
    {
        lock (gate)
        {
            active?.Cancel();
            Cache.Invalidate();
            Cache.ResetMemory();
            outages.Clear();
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
        Lyrics? instrumental = null;
        var selected = Cache.Match(Identity(track), true);
        if (selected != null && !Compatible(track, selected, true)) selected = null;
        var order = Volatile.Read(ref sources);
        // Following a transient failure, show a cached backup without waiting on the same network again.
        if (selected == null && order.FirstOrDefault() is SearchProvider { CacheAllowed: true } first
            && outages.TryGetValue(first.Name, out var until) && until > DateTimeOffset.UtcNow
            && Cache.Match(MapKey(first.Name, track)) == null)
        {
            foreach (var backup in order.Skip(1).OfType<SearchProvider>().Where(p => p.CacheAllowed))
            {
                var saved = Cache.Match(MapKey(backup.Name, track));
                if (saved == null || !Compatible(track, saved, false) || Cache.Body(saved.BodyKey, out _) == null) continue;
                var ready = await FromBindingAsync(backup, saved, epoch, token);
                _ = Task.Run(() => RetryPreferredAsync(first, track, epoch));
                return ready;
            }
        }
        foreach (var provider in order.OrderByDescending(p => p.Name == selected?.Source))
        {
            token.ThrowIfCancellationRequested();
            using var log = new MatchLog(cachePath, provider.Name, track);
            bool responded = false;
            try
            {
                var result = provider is SearchProvider catalog
                    ? await ResolveAsync(catalog, track, selected?.Source == catalog.Name ? selected : null, epoch, token, () => responded = true)
                    : await SimpleAsync(provider, track, epoch, token);
                token.ThrowIfCancellationRequested();
                if (result.Status != Status.Unavailable) outages.TryRemove(provider.Name, out _);
                if (result.Status == Status.Missing) { log.Fail("missing"); continue; }
                // Keep looking for actual lyrics before accepting an instrumental flag.
                if (result.Status == Status.Instrumental)
                {
                    instrumental ??= result;
                    continue;
                }
                if (Valid(result)) return result;
                log.Fail(result.Status == Status.Unavailable ? "unavailable" : "invalid-lyrics");
                outages[provider.Name] = DateTimeOffset.UtcNow.AddMinutes(1);
                failed = true;
            }
            catch (Exception error)
            {
                token.ThrowIfCancellationRequested();
                log.Fail("exception", error);
                if (!responded || error is not OperationCanceledException)
                    outages[provider.Name] = DateTimeOffset.UtcNow.AddMinutes(1);
                failed = true;
            }
        }
        return instrumental ?? new(failed ? Status.Unavailable : Status.Missing);
    }

    private async Task RetryPreferredAsync(SearchProvider provider, Track track, long epoch)
    {
        if (epoch != Cache.Generation) return;
        try
        {
            var result = await ResolveAsync(provider, track, null, epoch, default, background: true);
            if (Valid(result) && epoch == Cache.Generation) outages.TryRemove(provider.Name, out _);
        }
        catch (Exception) { /* Already showing cached lyrics. Do not disturb current playback. */ }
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
