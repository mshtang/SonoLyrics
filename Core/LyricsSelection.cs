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

    internal bool Confirmed { get; private set; }
    public bool Select(Candidate option) => Remaining > 0 && Options.Contains(option) && completion.TrySetResult(option);

    internal async Task<Candidate> WaitAsync(CancellationToken token)
    {
        try
        {
            var delay = TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64));
            var selected = await completion.Task.WaitAsync(delay, token);
            Confirmed = true;
            return selected;
        }
        catch (TimeoutException) { return Options[0]; }
        finally { completion.TrySetCanceled(); }
    }
}

public sealed record SearchResults(long Revision, Candidate[] Items, bool Failed);

public sealed partial class LyricsSession
{
    private readonly SharedRequests<Lyrics> loads = new();
    private readonly SharedRequests<Candidate[]> searches = new();
    private volatile MatchChoice? pending;

    private Task<Lyrics> LoadOnceAsync(string source, string id, Func<CancellationToken, Task<Lyrics>> load, CancellationToken token)
        => TimedAsync(ct => loads.RunAsync($"{Cache.Generation}|{source}|{id}", load, ct), token);
    public MatchChoice? Pending => pending;
    public long Revision => Interlocked.Read(ref revision);

    private async Task<T> TimedAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(timeoutMs);
        return await work(timeout.Token).WaitAsync(timeout.Token);
    }

    private async Task<Lyrics> ResolveAsync(SearchProvider provider, Track track, Binding? selected,
        long epoch, CancellationToken token, Action? onResponse = null, bool background = false,
        Action<string, string?, int?>? onOutcome = null)
    {
        var key = MapKey(provider.Name, track);
        var missKey = MissKey(provider.Name, track);
        var autoMatch = selected == null && provider.CacheAllowed ? Cache.Match(key) : null;
        var cached = selected ?? autoMatch;
        string? exclude = null;
        if (cached != null && cached.Source == provider.Name)
        {
            var incompat = CompatibleReason(track, cached, selected != null);
            if (incompat == null)
            {
                var known = await FromBindingAsync(provider, cached, epoch, token, selected != null, onOutcome);
                if (known.Status != Status.Missing) return known;
                if (selected != null)
                {
                    lock (gate) if (epoch == Cache.Generation) MatchWarning = "已选版本暂时没有歌词，请重新搜索。";
                    return known;
                }
                exclude = cached.Id;
                Cache.Remove(Bucket.Matches, key, epoch);
            }
            else
            {
                LookupLog.RecordCacheMiss(provider.Name,
                    $"{(selected != null ? "selection" : "match")}-incompatible:{incompat}", cached.Id);
            }
        }
        else if (!provider.CacheAllowed)
        {
            LookupLog.RecordCacheMiss(provider.Name, "provider-cache-not-allowed");
        }
        else if (!Cache.Enabled)
        {
            LookupLog.RecordCacheMiss(provider.Name, "cache-disabled");
        }
        else
        {
            LookupLog.RecordCacheMiss(provider.Name, "no-cached-match");
        }
        if (provider.CacheAllowed && Cache.Miss(missKey))
        {
            LookupLog.RecordCacheMiss(provider.Name, "cached-match-miss");
            return new(Status.Missing, provider.Name);
        }
        var ranked = await TimedAsync(ct => provider switch
        {
            NetEaseProvider net => net.RankCachedAsync(track, Cache, epoch, ct, onResponse),
            LrcLib lrc => lrc.RankedWithAliasAsync(track, Cache.Title(track.Key)?.Song, ct),
            _ => provider.RankedAsync(track, ct)
        }, token);
        if (ranked.Length == 0 && provider.CacheAllowed && provider is not NetEaseProvider)
            Cache.SaveMiss(missKey, 12, epoch);
        int before = ranked.Length;
        ranked = ranked.Where(c => c.Id != exclude && (!provider.CacheAllowed || !Cache.Miss("body|" + c.Source + "|" + c.Id))).ToArray();
        if (before != ranked.Length) LookupLog.Step("excluded-missing-lyrics", before - ranked.Length);
        if (ranked.Length == 0) return new(Status.Missing, provider.Name);
        var best = ranked[0];
        bool confirmed = false;
        long? selectionEpoch = null;
        int? gap = ranked.Length > 1 ? best.Score - ranked[1].Score : null;
        var close = ranked.TakeWhile(c => best.Score - c.Score <= Matcher.CloseGap).ToArray();
        if (background && (close.Length > 1 || best.Score < 88)) return new(Status.Missing, provider.Name);
        if (close.Length > 1)
        {
            var choice = new MatchChoice(close);
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                pending = choice;
            }
            try
            {
                best = await choice.WaitAsync(token);
                confirmed = choice.Confirmed;
                if (confirmed) selectionEpoch = Cache.SelectionGeneration;
            }
            finally
            {
                lock (gate) if (pending == choice) pending = null;
            }
        }
        token.ThrowIfCancellationRequested();
        const int maxAttempts = 5;
        var candidates = new List<Candidate> { best };
        foreach (var item in ranked)
            if (item.Id != best.Id && candidates.Count < maxAttempts)
                candidates.Add(item);
        Lyrics? instrumental = null;
        Lyrics result = new(Status.Missing, provider.Name);
        Candidate chosen = best;
        bool fellThrough = false;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            bool isConfirmed = confirmed && i == 0;
            LookupLog.Step("load-lyrics", new { candidate.Id, candidate.Score, confirmed = isConfirmed, song = LookupLog.Song(candidate.Song) });
            var loaded = await LoadOnceAsync(candidate.Source, candidate.Id, candidate.Load, token);
            token.ThrowIfCancellationRequested();
            loaded = loaded with { Match = $"{candidate.Id} · {candidate.Score}/100", Recording = candidate.Song };
            if (loaded.Status == Status.Missing && provider.CacheAllowed)
                Cache.SaveMiss("body|" + candidate.Source + "|" + candidate.Id, 24, epoch);
            if (loaded.Status == Status.Instrumental) instrumental ??= loaded;
            if (Valid(loaded) || loaded.Status == Status.Unavailable)
            {
                result = loaded;
                chosen = candidate;
                break;
            }
            result = instrumental ?? loaded;
            chosen = candidate;
            fellThrough = true;
            LookupLog.Step("skipped-non-lyric-candidate", new { candidate.Id, status = loaded.Status.ToString() });
        }
        bool saveConfirmed = confirmed && !fellThrough;
        if (provider.CacheAllowed && Valid(result) && (saveConfirmed || chosen.Score >= 88 || !fellThrough && close.Length > 1))
            Remember(track, chosen, result, saveConfirmed, gap, epoch, saveConfirmed ? selectionEpoch : null);
        if (Valid(result))
        {
            var mode = saveConfirmed ? "choice-confirmed" : !fellThrough && close.Length > 1 ? "choice-timeout" : "auto-match";
            onOutcome?.Invoke(mode, chosen.Id, chosen.Score);
        }
        return result;
    }

    public async Task<SearchResults> SearchAsync(string query, CancellationToken token)
    {
        var ticket = Revision;
        query = query.Trim();
        if (query.Length == 0) return new(ticket, [], false);

        async Task<Candidate[]?> SearchOne(SearchProvider source)
        {
            try
            {
                var hits = await TimedAsync(ct => searches.RunAsync($"{ticket}|{source.Name}|{query}",
                    shared => source.SearchAsync(query, null, shared), ct), token);
                if (hits.Length == 0 && !token.IsCancellationRequested)
                    LookupLog.RecordManualSearchFailure(cachePath, source.Name, playing, "empty");
                return hits;
            }
            catch (Exception error)
            {
                token.ThrowIfCancellationRequested();
                LookupLog.RecordManualSearchFailure(cachePath, source.Name, playing, "exception", error);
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
        var epoch = Cache.Generation;
        var selectionEpoch = Cache.SelectionGeneration;
        using var lookup = new LookupLog(cachePath, playing, playing == null ? null : Identity(playing), "manual-apply");
        LookupLog.Step("load-lyrics", new { selected.Id, song = LookupLog.Song(selected.Song) });
        Lyrics result;
        try { result = await LoadOnceAsync(selected.Source, selected.Id, selected.Load, token); }
        catch (Exception error)
        {
            token.ThrowIfCancellationRequested();
            LookupLog.RecordError(selected.Source, error);
            lookup.SetResult("fail", "Unavailable", selected.Source, "manual-selection", selected.Id, selected.Score, reason: error.GetType().Name);
            return Status.Unavailable;
        }
        if (!Valid(result))
        {
            lookup.SetResult("fail", result.Status.ToString(), selected.Source, "manual-selection", selected.Id, selected.Score, reason: "invalid-or-missing-lyrics");
            return result.Status is Status.Missing or Status.Instrumental ? Status.Missing : Status.Unavailable;
        }
        Track? song;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (revision != results.Revision)
            {
                lookup.SetResult("fail", "Cancelled", selected.Source, "manual-selection", selected.Id, selected.Score, reason: "revision-changed");
                return Status.Missing;
            }
            revision++;
            pending = null;
            active?.Cancel();
            song = playing;
            Current = result = result with { Match = "Manual · " + selected.Id, Recording = selected.Song };
            MatchWarning = null;
            Cache.Invalidate();
            epoch = Cache.Generation;
        }
        if (song != null) await Task.Run(() => Remember(song, selected, result, true, null, epoch, selectionEpoch));
        lookup.SetResult("success", result.Status.ToString(), selected.Source, "manual-selection", selected.Id, selected.Score, result.Match);
        return result.Status;
    }
}
