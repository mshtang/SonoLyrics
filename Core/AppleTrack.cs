using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace SonoLyrics;

public static class AppleTrack
{
    internal const string Prefix = "applemusic:";

    public static string? StableId(string? uri)
    {
        if (string.IsNullOrEmpty(uri)) return null;
        var match = Regex.Match(uri,
            @"^x-(?:sonos-http|sonosapi-hls-static):song(?:%3[aA]|:)([1-9][0-9]{0,18})(?:\.[a-z0-9]+)?\?(.+)$");
        return match.Success && match.Groups[2].Value.Split('&').Contains("sid=204")
            ? Prefix + match.Groups[1].Value : null;
    }
}

public sealed partial class NetEaseProvider
{
    private static readonly HttpClient Shared = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false });
    private readonly HttpClient catalog;
    private readonly string songRegion;
    public NetEaseProvider(string? songRegion = null) : this(Shared, songRegion) { }
    internal NetEaseProvider(HttpClient catalog, string? songRegion = null)
    {
        this.catalog = catalog;
        var code = string.IsNullOrWhiteSpace(songRegion)
            ? System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName
            : songRegion.Trim();
        this.songRegion = code.Length == 2 ? code.ToLowerInvariant() : "us";
    }

    private record Lookup(Recording[]? Results);
    private record Recording(long TrackId, string TrackName, string ArtistName, string? CollectionName, int TrackTimeMillis);
    private record Search(int Code, Results? Result);
    private record Results(Song[]? Songs, int? SongCount);
    private record Song(long Id, string Name, Artist[] Artists, Album? Album, int Duration);
    private record Artist(string Name);
    private record Album(string Name);

    internal override Task<Candidate[]> RankedAsync(Track track, CancellationToken token) =>
        RankCachedAsync(track, null, 0, token);

    internal static string QueryKey(Track song) =>
        "query:5:" + Matcher.Simplify($"{song.Title} {song.Artist}".Trim()).ToUpperInvariant() + "|" + song.Album + "|" + song.DurationMs;

    private static IEnumerable<string> Queries(Track song)
    {
        var bareTitle = Matcher.StripParensForQuery(song.Title);
        var bareAlbum = Matcher.StripParensForQuery(song.Album);
        yield return $"{bareTitle} {song.Artist}".Trim();
        yield return bareTitle;
        if (bareTitle.Length > 0 && bareAlbum.Length > 0 && Matcher.Key(bareTitle) != Matcher.AlbumKey(bareAlbum))
            yield return $"{bareTitle} {bareAlbum}";
    }

    internal async Task<Candidate[]> RankCachedAsync(Track original, LyricsCache? cache, long epoch, CancellationToken token,
        Action? onResponse = null)
    {
        long id = 0;
        bool apple = original.StableId?.StartsWith(AppleTrack.Prefix, StringComparison.Ordinal) == true &&
            long.TryParse(original.StableId.AsSpan(AppleTrack.Prefix.Length), out id) && id > 0;
        // A query is fetched once. Each target only scores candidates it hasn't seen yet.
        var fetched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pool = new List<Candidate>();
        var evaluated = new Dictionary<Track, int>();
        Candidate[] RankNew(Track target)
        {
            int start = evaluated.GetValueOrDefault(target);
            evaluated[target] = pool.Count;
            return Matcher.Rank(target, pool.Skip(start));
        }

        Track? localized = null;
        async Task<Candidate[]> SearchOnce(Track song, bool primaryOnly = false)
        {
            if (string.IsNullOrWhiteSpace(song.Title)) { LookupLog.Step("empty-title"); return []; }
            if (pool.Count > evaluated.GetValueOrDefault(song))
            {
                LookupLog.Step("rerank", LookupLog.Song(song));
                var previous = RankNew(song);
                if (previous.Length > 0) return previous;
            }
            var key = QueryKey(song);
            if (cache?.Miss(key) == true) { LookupLog.Step("cached-query-miss", LookupLog.Song(song)); return []; }
            foreach (var query in Queries(song).Select(Matcher.Simplify))
            {
                token.ThrowIfCancellationRequested();
                if (fetched.Contains(query)) continue;
                LookupLog.Step("search", query);
                pool.AddRange(await SearchCatalogAsync(query, token));
                onResponse?.Invoke();
                fetched.Add(query);
                // With warm iTunes metadata the original query can still be the only one
                // that returns the right recording. Try both identities on its results.
                if (song == original && localized != null && localized != original)
                {
                    var translated = RankNew(localized);
                    if (translated.Length > 0) return translated;
                }
                var ranked = RankNew(song);
                if (primaryOnly || ranked.Length > 0) return ranked;
            }
            cache?.SaveMiss(key, 12, epoch);
            return [];
        }

        var knownEntry = cache?.Title(original.Key);
        var known = knownEntry?.Song;
        if (knownEntry != null)
        {
            LookupLog.RecordCachedMetadata(knownEntry.Region, knownEntry.Song);
        }
        bool title = Chinese(original.Title), artist = Matcher.AllPartsHan(original.Artist);
        bool canSearch = string.IsNullOrWhiteSpace(original.StableId) && original.DurationMs > 0 &&
            !string.IsNullOrWhiteSpace(original.Title) && !string.IsNullOrWhiteSpace(original.Artist);
        if (known == null && (title && artist || !apple && !canSearch)) return await SearchOnce(original);
        Candidate[] first = [];
        if (known == null && (!apple || !title && !artist && !Chinese(original.Album)))
        {
            try { first = await SearchOnce(original, primaryOnly: true); }
            catch (Exception e) when (apple && e is (HttpRequestException or System.Text.Json.JsonException))
            { LookupLog.Step("search-error", LookupLog.Error(e)); }
            if (first.Length > 0 && first[0].Score >= 88) return first;
        }
        var local = known ?? await LocalizedAsync(original, id, cache, epoch, token);
        if (local?.DurationMs is int duration && (original.DurationMs == null || Math.Abs((long)duration - original.DurationMs.Value) <= 5000))
        {
            try
            {
                localized = local with { DurationMs = original.DurationMs ?? local.DurationMs };
                var hits = await SearchOnce(localized);
                if (hits.Length > 0) return hits;
            }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException)
            { LookupLog.Step("localized-search-error", LookupLog.Error(e)); }
        }
        return first.Length > 0 ? first : await SearchOnce(original);
    }

    private static bool Chinese(string text) => Matcher.HasHan(text);

    private static Track? LocalTrack(Recording item, bool simplify)
    {
        if (item.TrackId <= 0 || string.IsNullOrWhiteSpace(item.TrackName) ||
            string.IsNullOrWhiteSpace(item.ArtistName) || item.TrackTimeMillis <= 0) return null;
        if (!simplify) return new(item.TrackName, item.ArtistName, item.CollectionName ?? "",
            item.TrackTimeMillis, AppleTrack.Prefix + item.TrackId);
        var title = Matcher.StripBenignTitle(item.TrackName);
        return string.IsNullOrWhiteSpace(title) ? null : new Track(title, Matcher.Simplify(item.ArtistName),
            Matcher.Simplify(item.CollectionName ?? ""), item.TrackTimeMillis, AppleTrack.Prefix + item.TrackId);
    }

    private static Track? SelectRecording(Track original, Recording[] items, bool simplify, out object? rejection)
    {
        rejection = null;
        var title = Matcher.TitleKeys(original.Title);
        var artist = Matcher.ArtistKeys(original.Artist);
        var album = Matcher.AlbumKey(original.Album);
        var version = Matcher.Version(original.Title);
        var choices = new List<(Track Song, int Score, int Delta)>();
        var rejected = new Dictionary<string, int>();
        var examples = new List<(int Delta, object Entry)>();
        void Reject(string reason, Recording? item, Track? song, int delta)
        {
            rejected[reason] = rejected.GetValueOrDefault(reason) + 1;
            if (examples.Count < 3 || delta < examples[^1].Delta)
            {
                examples.Add((delta, new
                {
                    reason,
                    song = song == null ? (item == null ? null : new { item.TrackId, item.TrackName, item.ArtistName, item.CollectionName, item.TrackTimeMillis }) : LookupLog.Song(song)
                }));
                examples.Sort((x, y) => x.Delta.CompareTo(y.Delta));
                if (examples.Count > 3) examples.RemoveAt(3);
            }
        }
        foreach (var item in items)
        {
            if (item == null || LocalTrack(item, simplify) is not { } song)
            {
                Reject("invalid-item", item, null, int.MaxValue);
                continue;
            }
            if (Matcher.Version(song.Title) != version)
            {
                Reject("version-mismatch", item, song, Math.Abs((original.DurationMs - song.DurationMs) ?? int.MaxValue));
                continue;
            }
            int delta = Math.Abs(original.DurationMs!.Value - song.DurationMs!.Value);
            bool sameTitle = title.Overlaps(Matcher.TitleKeys(song.Title));
            bool sameArtist = artist.Overlaps(Matcher.ArtistKeys(song.Artist));
            bool sameAlbum = album.Length > 0 && album == Matcher.AlbumKey(song.Album);
            if (delta > 5000) { Reject("duration-over-5s", item, song, delta); continue; }
            if (Chinese(original.Title) && !sameTitle) { Reject("title-mismatch", item, song, delta); continue; }
            if (Matcher.AllPartsHan(original.Artist) && !sameArtist) { Reject("artist-mismatch", item, song, delta); continue; }
            // A fully translated hit has no shared text. Require a unique close recording.
            if (!sameAlbum && delta > (sameTitle || sameArtist ? 2000 : 1000))
            {
                Reject("no-album-and-duration-gap", item, song, delta);
                continue;
            }
            choices.Add((song, (sameAlbum ? 4 : 0) + (sameTitle ? 2 : 0) + (sameArtist ? 1 : 0), delta));
        }
        if (choices.Count == 0)
        {
            if (items.Length > 0) rejection = new { rejected, examples = examples.Select(x => x.Entry).ToArray() };
            return null;
        }
        var best = choices.OrderByDescending(c => c.Score).ThenBy(c => c.Delta).First();
        if (best.Score == 0 && best.Song.StableId != AppleTrack.Prefix + items[0]?.TrackId)
        {
            rejection = new { reason = "low-score-not-first", best = LookupLog.Song(best.Song) };
            return null;
        }
        var ties = choices.Where(c => c.Score == best.Score &&
            (c.Song.Title != best.Song.Title || c.Song.Artist != best.Song.Artist)).ToArray();
        if (ties.Length > 0)
        {
            rejection = new
            {
                reason = "ambiguous-tie",
                best = new { best.Score, best.Delta, song = LookupLog.Song(best.Song) },
                ties = ties.Take(3).Select(t => new { t.Score, t.Delta, song = LookupLog.Song(t.Song) }).ToArray()
            };
            return null;
        }
        return best.Song;
    }

    private async Task<Track?> LocalizedAsync(Track original, long id, LyricsCache? cache, long epoch, CancellationToken token,
        LyricLanguage? display = null)
    {
        bool simplify = display is null or LyricLanguage.Chinese;
        var key = display == null ? original.Key : DisplayKey(original, display.Value);
        var searchTitle = Matcher.StripParensForQuery(original.Title);
        var searchPath = "search?term=" + Uri.EscapeDataString($"{searchTitle} {original.Artist}".Trim()) + "&entity=song&limit=20";

        // When no Apple Music ID is known yet, first resolve it in the configured storefront
        // (matching the metadata Sonos displays). Reuse that hit directly if it already has Chinese.
        if (id <= 0 && display == null && songRegion is not ("cn" or "hk" or "tw"))
        {
            var resolved = await QueryRegionAsync(original, 0, songRegion, searchPath, simplify, cache, epoch, token, allowNonChinese: true);
            if (resolved is { StableId: not null } found)
            {
                if (Chinese(found.Title + found.Artist) &&
                    QueryKey(found with { DurationMs = original.DurationMs }) != QueryKey(original) &&
                    (original.DurationMs == null || Math.Abs((long)original.DurationMs.Value - found.DurationMs!.Value) <= 5000))
                {
                    token.ThrowIfCancellationRequested();
                    cache?.SaveTitle(key, new(songRegion, found), epoch);
                    return found;
                }
                if (found.StableId.StartsWith(AppleTrack.Prefix, StringComparison.Ordinal))
                    long.TryParse(found.StableId.AsSpan(AppleTrack.Prefix.Length), out id);
            }
        }

        bool search = id <= 0;
        string[] regions = display switch
        {
            LyricLanguage.Japanese => ["jp"],
            LyricLanguage.Korean => ["kr"],
            LyricLanguage.Chinese => ["cn", "hk", "tw"],
            _ => search ? ["hk", "tw", "cn"] : ["cn", "hk", "tw"]
        };
        var path = search ? searchPath : $"lookup?id={id}";
        foreach (var country in regions)
        {
            var target = await QueryRegionAsync(original, id, country, path, simplify, cache, epoch, token,
                display: display);
            if (target == null) continue;
            token.ThrowIfCancellationRequested();
            cache?.SaveTitle(key, new(country, target), epoch);
            return target;
        }
        return null;
    }

    private async Task<Track?> QueryRegionAsync(Track original, long id, string country, string path, bool simplify,
        LyricsCache? cache, long epoch, CancellationToken token, LyricLanguage? display = null, bool allowNonChinese = false)
    {
        bool search = id <= 0;
        string method = search ? "search" : "lookup";
        token.ThrowIfCancellationRequested();
        var miss = $"{original.Key}|{method}|{country}";
        if (cache?.Miss(miss) == true)
        {
            LookupLog.RecordItunesReturn(country, method, null, "cached-miss");
            return null;
        }
        var url = $"https://itunes.apple.com/{path}&country={country}";
        if (allowNonChinese) LookupLog.RecordItunesRegionQuery(url);
        using var region = CancellationTokenSource.CreateLinkedTokenSource(token);
        region.CancelAfter(1000);
        Lookup? lookup;
        try
        {
            Requests.Count("itunes." + country);
            lookup = await catalog.GetFromJsonAsync<Lookup>(url, region.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            LookupLog.RecordItunesReturn(country, method, url, "error", error: ex);
            return null;
        }
        if (lookup?.Results is not { } items)
        {
            LookupLog.RecordItunesReturn(country, method, url, "invalid-response");
            return null;
        }
        object? selectRejection = null;
        var target = search ? SelectRecording(original, items, simplify, out selectRejection) :
            items.FirstOrDefault(r => r?.TrackId == id) is { } item ? LocalTrack(item, simplify) : null;
        if (target == null || !allowNonChinese && (display is { } language
            ? !OriginalCredits.UsesScript(target, language, japaneseCatalog: true)
            : search && Chinese(original.Title) && !Matcher.AllPartsHan(original.Artist)
                ? !Chinese(target.Artist)
                : !Chinese(target.Title + target.Artist) ||
                    search && QueryKey(target with { DurationMs = original.DurationMs }) == QueryKey(original)))
        {
            string outcome = items.Length == 0 ? "empty"
                : target == null ? "no-candidate"
                : search && QueryKey(target with { DurationMs = original.DurationMs }) == QueryKey(original) ? "same-query"
                : "not-chinese";
            LookupLog.RecordItunesReturn(country, method, url, outcome, items.Length, target, detail: selectRejection);
            if (search || items.Length == 0 || target != null) cache?.SaveMiss(miss, search ? 12 : 168, epoch);
            return null;
        }
        if (original.DurationMs is int ms && Math.Abs((long)ms - target.DurationMs!.Value) > 5000)
        {
            LookupLog.RecordItunesReturn(country, method, url, "duration-mismatch", items.Length, target);
            return null;
        }
        LookupLog.RecordItunesReturn(country, method, url, "hit", items.Length, target);
        return target;
    }

    private async Task<Candidate[]> SearchCatalogAsync(string keywords, CancellationToken token)
    {
        Requests.Count("netease.search");
        var query = Uri.EscapeDataString(keywords);
        var url = $"https://music.163.com/api/search/get?s={query}&type=1&limit=20&offset=0";
        LookupLog.RecordNetEaseQuery(keywords, url);
        var result = await catalog.GetFromJsonAsync<Search>(url, token);
        if (result?.Code != 200 || result.Result?.Songs is not { Length: > 0 })
            LookupLog.Step("netease-search-response", new
            {
                query = keywords,
                code = result?.Code,
                songCount = result?.Result?.SongCount,
                returned = result?.Result?.Songs?.Length
            });
        if (result?.Code == 200 && result.Result?.SongCount == 0) return [];
        if (result?.Code != 200 || result.Result?.Songs == null) throw new HttpRequestException();
        return result.Result.Songs
            .Where(s => s.Id > 0 && s.Duration > 0 && s.Artists is { Length: > 0 } && !string.IsNullOrEmpty(s.Name))
            .Select(s => new Candidate(Name, s.Id.ToString(),
                new Track(s.Name, string.Join(", ", s.Artists.Select(a => a.Name)), s.Album?.Name ?? "", s.Duration),
                ct => LoadAsync(s.Id.ToString(), ct))).ToArray();
    }
}
