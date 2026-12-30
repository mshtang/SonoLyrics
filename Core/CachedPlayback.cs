using System.Text.Json;

namespace SonoLyrics;

public sealed partial class LyricsSession
{
    private static string Identity(Track track)
    {
        if (!string.IsNullOrWhiteSpace(track.StableId)) return track.Key;
        var title = Matcher.TitleKey(track.Title);
        var version = Matcher.Version(track.Title);
        var artist = string.Join(",", Matcher.ArtistKeys(track.Artist).OrderBy(x => x, StringComparer.Ordinal));
        var (feats, _) = Matcher.ExtractFeat(track.Title);
        var feat = string.Join(",", feats.SelectMany(Matcher.ArtistKeys).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal));
        var album = Matcher.AlbumKey(track.Album);
        return JsonSerializer.Serialize(new { Title = title, Version = version, Artist = artist, Feat = feat, Album = album });
    }

    private static string MapKey(string source, Track track) => "match:3|" + source + "|" + Identity(track);

    private static string MissKey(string source, Track track) => "miss:3|" + source + "|" + Identity(track) + "|" + track.DurationMs;

    private static bool Compatible(Track current, Binding saved, bool manual) =>
        CompatibleReason(current, saved, manual) == null;

    private static string? CompatibleReason(Track current, Binding saved, bool manual)
    {
        if (!manual && saved.Rules != 1) return "rules-mismatch";
        var original = saved.Original;
        if (current.DurationMs is int a && original.DurationMs is int b && Math.Abs((long)a - b) > 5000)
            return $"duration-mismatch:{a}vs{b}";
        if (current.Title.Length > 0 && original.Title.Length > 0 && Matcher.Version(current.Title) != Matcher.Version(original.Title))
            return $"version-mismatch:{Matcher.Version(current.Title)}vs{Matcher.Version(original.Title)}";
        return null;
    }

    private void Remember(Track original, Candidate hit, Lyrics result, bool manual, int? gap, long epoch, long? selectionEpoch = null)
    {
        var bucket = manual ? nameof(Bucket.Selections) : nameof(Bucket.Matches);
        var targetKey = manual ? Identity(original) : MapKey(hit.Source, original);
        if (result.Source != hit.Source)
        {
            LookupLog.RecordCacheWriteFailure(cachePath, bucket, targetKey, $"source-mismatch:{result.Source}vs{hit.Source}");
            return;
        }
        if (!manual && epoch != Cache.Generation)
        {
            LookupLog.RecordCacheWriteFailure(cachePath, bucket, targetKey, "stale-epoch");
            return;
        }
        long choiceEpoch = selectionEpoch ?? Cache.SelectionGeneration;
        if (manual && choiceEpoch != Cache.SelectionGeneration)
        {
            LookupLog.RecordCacheWriteFailure(cachePath, bucket, targetKey, "stale-selection-epoch");
            return;
        }
        bool missingKey = string.IsNullOrWhiteSpace(original.StableId) && (manual
            ? string.IsNullOrWhiteSpace(original.Title)
            : string.IsNullOrWhiteSpace(original.Artist) || string.IsNullOrWhiteSpace(original.Title)
                || original.DurationMs == null && string.IsNullOrWhiteSpace(original.Album));
        if (missingKey)
        {
            LookupLog.RecordCacheWriteFailure(cachePath, bucket, targetKey, "unkeyable-track");
            return;
        }
        Binding match = new(hit.Source, hit.Id, original, hit.Song, hit.Score, gap);
        Cache.ActiveBody = match.BodyKey;
        if (epoch == Cache.Generation) Cache.SaveBody(match.BodyKey, result, epoch);
        else LookupLog.RecordCacheWriteFailure(cachePath, nameof(Bucket.Lyrics), match.BodyKey, "stale-epoch");
        Cache.SaveMatch(targetKey, match, manual, manual ? choiceEpoch : epoch);
        if (manual && choiceEpoch == Cache.SelectionGeneration)
        {
            if (Cache.Warning != null) lock (gate) MatchWarning = Cache.Warning;
            Cache.Remove(Bucket.Misses, "body|" + match.BodyKey, epoch);
        }
    }

    private async Task<Lyrics> FromBindingAsync(SearchProvider source, Binding match, long epoch, CancellationToken token,
        bool manual = false, Action<string, string?, int?>? onOutcome = null)
    {
        var key = match.BodyKey;
        Cache.ActiveBody = key;
        if (Cache.Body(key, out var stale, out var bodyReason, out var fromMemory) is { } hit)
        {
            LookupLog.RecordCacheHit($"{(manual ? "selection" : "match")}:{(fromMemory ? "memory" : "disk")}",
                stale, source.Name, match.Id);
            if (stale && !Cache.Miss("refresh|" + key))
                _ = Task.Run(() => RefreshAsync(source, match, hit, epoch));
            onOutcome?.Invoke(manual ? "cached-selection" : "cached-match", match.Id, match.Score);
            return hit with { Recording = match.Song };
        }
        if (Cache.Miss("body|" + key))
        {
            LookupLog.RecordCacheMiss(source.Name, "cached-body-miss", match.Id);
            return new(Status.Missing, source.Name);
        }
        LookupLog.RecordCacheMiss(source.Name, $"body-{bodyReason ?? "missing"}", match.Id);
        LookupLog.Step("reload-lyrics", match.Id);
        var result = await LoadOnceAsync(source.Name, match.Id, ct => source.ReloadAsync(match.Id, match.Song, ct), token);
        token.ThrowIfCancellationRequested();
        if (Valid(result) && result.Source == source.Name)
        {
            Cache.SaveBody(key, result, epoch);
            onOutcome?.Invoke(manual ? "selection-reload" : "match-reload", match.Id, match.Score);
        }
        if (result.Status == Status.Missing) Cache.SaveMiss("body|" + key, 24, epoch);
        return result with { Recording = match.Song };
    }

    private async Task RefreshAsync(SearchProvider source, Binding match, Lyrics previous, long epoch)
    {
        try
        {
            var next = await LoadOnceAsync(source.Name, match.Id, ct => source.ReloadAsync(match.Id, match.Song, ct), default);
            if (Valid(next) && next.Source == source.Name &&
                (previous.Status != Status.Synced || next.Status == Status.Synced))
            {
                Cache.SaveBody(match.BodyKey, next, epoch);
                return;
            }
        }
        catch (Exception) { /* Keep the last good lyrics during a provider outage. */ }
        Cache.SaveMiss("refresh|" + match.BodyKey, 1, epoch);
    }

    public Task<CacheStats> CacheInfoAsync() => Task.Run(Cache.Stats);

    // Validate cached and downloaded images with the same decoder and source swatches.
    public async Task LoadLargeCoverAsync(string key, Func<CancellationToken, Task<byte[]?>> download,
        Func<byte[], CancellationToken, Task<bool>> display, CancellationToken token)
    {
        long epoch = Cache.Generation;
        var cached = await Task.Run(() => Cache.Cover(key), token);
        token.ThrowIfCancellationRequested();
        if (cached != null)
        {
            try { if (await display(cached, token)) return; }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or
                System.Runtime.InteropServices.COMException or IOException) { }
            token.ThrowIfCancellationRequested();
            await Task.Run(() => Cache.Remove(Bucket.Covers, key, epoch), token);
        }
        var bytes = await download(token);
        token.ThrowIfCancellationRequested();
        if (bytes != null && await display(bytes, token))
            await Task.Run(() => Cache.SaveCover(key, bytes, epoch), token);
    }
    public Task ClearCacheAsync(bool includeChoices = false, bool? enabled = null) =>
        Task.Run(() => Cache.Clear(includeChoices, enabled));

    public Task ForgetAsync()
    {
        lock (gate)
        {
            if (playing is not { } track) return Task.CompletedTask;
            Cache.Invalidate();
            var names = sources.Select(x => x.Name).Concat(["网易云音乐", "LRCLIB", "Apple Music"]).Distinct().ToArray();
            return Task.Run(() =>
            {
                var choiceKey = Identity(track);
                void ForgetMiss(Binding? match)
                {
                    if (match != null) Cache.Remove(Bucket.Misses, "body|" + match.BodyKey);
                }
                ForgetMiss(Cache.Match(choiceKey, true));
                Cache.Remove(Bucket.Selections, choiceKey);
                foreach (var name in names)
                {
                    var key = MapKey(name, track);
                    ForgetMiss(Cache.Match(key));
                    Cache.Remove(Bucket.Matches, key);
                    Cache.Remove(Bucket.Misses, MissKey(name, track));
                }
                foreach (var region in new[] { "cn", "hk", "tw", "jp", "kr" })
                    Cache.Remove(Bucket.Misses, track.Key + "|" + region);
                Cache.Remove(Bucket.Misses, NetEaseProvider.QueryKey(track));
                if (Cache.Title(track.Key)?.Song is { } local)
                    Cache.Remove(Bucket.Misses, NetEaseProvider.QueryKey(local with { DurationMs = track.DurationMs ?? local.DurationMs }));
            });
        }
    }

    public async Task MaintainAsync(CancellationToken token)
    {
        using var daily = new PeriodicTimer(TimeSpan.FromDays(1));
        try
        {
            // Let the first lookup read its two files before a full maintenance scan.
            await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            do { await Task.Run(Cache.Clean, token).ConfigureAwait(false); }
            while (await daily.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
