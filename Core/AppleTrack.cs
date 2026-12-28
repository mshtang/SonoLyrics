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
    public NetEaseProvider() : this(Shared) { }
    internal NetEaseProvider(HttpClient catalog) => this.catalog = catalog;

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
        "query:4:" + Matcher.Simplify($"{song.Title} {song.Artist}".Trim()).ToUpperInvariant() + "|" + song.Album + "|" + song.DurationMs;

    private static IEnumerable<string> Queries(Track song)
    {
        yield return $"{song.Title} {song.Artist}".Trim();
        var cleanTitle = Matcher.StripBenignTitle(song.Title);
        yield return cleanTitle.Length > 0 ? cleanTitle : song.Title.Trim();
        // Strip benign and version suffixes only for discovery. Ranking always sees the full version.
        string title = Matcher.BaseQueryTitle(song.Title), album = Matcher.BaseQueryTitle(song.Album);
        if (title.Length > 0 && album.Length > 0 && Matcher.Key(title) != Matcher.AlbumKey(album))
            yield return $"{title} {album}";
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
            if (string.IsNullOrWhiteSpace(song.Title)) { MatchLog.Step("empty-title"); return []; }
            if (pool.Count > evaluated.GetValueOrDefault(song))
            {
                MatchLog.Step("rerank", MatchLog.Song(song));
                var previous = RankNew(song);
                if (previous.Length > 0) return previous;
            }
            var key = QueryKey(song);
            if (cache?.Miss(key) == true) { MatchLog.Step("cached-query-miss", MatchLog.Song(song)); return []; }
            foreach (var query in Queries(song).Select(Matcher.Simplify))
            {
                token.ThrowIfCancellationRequested();
                if (fetched.Contains(query)) continue;
                MatchLog.Step("search", query);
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

        var known = cache?.Title(original.Key)?.Song;
        if (known != null) MatchLog.Step("cached-metadata", MatchLog.Song(known));
        bool title = Chinese(original.Title), artist = Chinese(original.Artist);
        bool canSearch = string.IsNullOrWhiteSpace(original.StableId) && original.DurationMs > 0 &&
            !string.IsNullOrWhiteSpace(original.Title) && !string.IsNullOrWhiteSpace(original.Artist);
        if (known == null && (title && artist || !apple && !canSearch)) return await SearchOnce(original);
        Candidate[] first = [];
        if (known == null && (!apple || !title && !artist && !Chinese(original.Album)))
        {
            try { first = await SearchOnce(original, primaryOnly: true); }
            catch (Exception e) when (apple && e is (HttpRequestException or System.Text.Json.JsonException))
            { MatchLog.Step("search-error", MatchLog.Error(e)); }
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
            { MatchLog.Step("localized-search-error", MatchLog.Error(e)); }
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

    private static Track? SelectRecording(Track original, Recording[] items, bool simplify)
    {
        var title = Matcher.TitleKey(original.Title);
        var artist = Matcher.Key(original.Artist);
        var album = Matcher.AlbumKey(original.Album);
        var version = Matcher.Version(original.Title);
        var choices = new List<(Track Song, int Score, int Delta)>();
        foreach (var item in items)
        {
            if (item == null || LocalTrack(item, simplify) is not { } song || Matcher.Version(song.Title) != version) continue;
            int delta = Math.Abs(original.DurationMs!.Value - song.DurationMs!.Value);
            bool sameTitle = title == Matcher.TitleKey(song.Title), sameArtist = artist == Matcher.Key(song.Artist);
            bool sameAlbum = album.Length > 0 && album == Matcher.AlbumKey(song.Album);
            if (delta > 5000 || Chinese(original.Title) && !sameTitle || Chinese(original.Artist) && !sameArtist) continue;
            // A fully translated hit has no shared text. Require a unique close recording.
            if (!sameAlbum && delta > (sameTitle || sameArtist ? 2000 : 1000)) continue;
            choices.Add((song, (sameAlbum ? 4 : 0) + (sameTitle ? 2 : 0) + (sameArtist ? 1 : 0), delta));
        }
        if (choices.Count == 0) return null;
        var best = choices.OrderByDescending(c => c.Score).ThenBy(c => c.Delta).First();
        if (best.Score == 0 && best.Song.StableId != AppleTrack.Prefix + items[0]?.TrackId) return null;
        if (choices.Any(c => c.Score == best.Score &&
            (c.Song.Title != best.Song.Title || c.Song.Artist != best.Song.Artist))) return null;
        return best.Song;
    }

    private async Task<Track?> LocalizedAsync(Track original, long id, LyricsCache? cache, long epoch, CancellationToken token,
        LyricLanguage? display = null)
    {
        bool search = id <= 0;
        bool simplify = display is null or LyricLanguage.Chinese;
        string[] regions = display switch
        {
            LyricLanguage.Japanese => ["jp"],
            LyricLanguage.Korean => ["kr"],
            LyricLanguage.Chinese => ["cn", "hk", "tw"],
            _ => search ? ["hk", "tw", "cn"] : ["cn", "hk", "tw"]
        };
        var key = display == null ? original.Key : DisplayKey(original, display.Value);
        var searchTitle = Matcher.StripBenignTitle(original.Title);
        var path = search
            ? "search?term=" + Uri.EscapeDataString($"{searchTitle} {original.Artist}".Trim()) + "&entity=song&limit=20"
            : $"lookup?id={id}";
        foreach (var country in regions)
        {
            token.ThrowIfCancellationRequested();
            var miss = $"{original.Key}|{country}";
            if (cache?.Miss(miss) == true) { MatchLog.Step("itunes-cached-miss", country); continue; }
            MatchLog.Step("itunes", new { country, method = search ? "search" : "lookup" });
            using var region = CancellationTokenSource.CreateLinkedTokenSource(token);
            region.CancelAfter(1000);
            Lookup? lookup;
            try
            {
                Requests.Count("itunes." + country);
                lookup = await catalog.GetFromJsonAsync<Lookup>(
                    $"https://itunes.apple.com/{path}&country={country}", region.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                MatchLog.Step("itunes-error", MatchLog.Error(ex));
                continue;
            }
            if (lookup?.Results is not { } items) { MatchLog.Step("itunes-invalid-response"); continue; }
            var target = search ? SelectRecording(original, items, simplify) :
                items.FirstOrDefault(r => r?.TrackId == id) is { } item ? LocalTrack(item, simplify) : null;
            MatchLog.Step("itunes-results", new { count = items.Length, candidate = target == null ? null : MatchLog.Song(target) });
            if (target == null || (display is { } language
                ? !OriginalCredits.UsesScript(target, language, japaneseCatalog: true)
                : search && Chinese(original.Title) && !Chinese(original.Artist)
                    ? !Chinese(target.Artist)
                    : !Chinese(target.Title + target.Artist) ||
                        search && QueryKey(target with { DurationMs = original.DurationMs }) == QueryKey(original)))
            {
                if (search || items.Length == 0 || target != null) cache?.SaveMiss(miss, search ? 12 : 168, epoch);
                continue;
            }
            if (original.DurationMs is int ms && Math.Abs((long)ms - target.DurationMs!.Value) > 5000)
            { MatchLog.Step("itunes-duration-mismatch"); continue; }
            token.ThrowIfCancellationRequested();
            cache?.SaveTitle(key, new(country, target), epoch);
            return target;
        }
        return null;
    }

    private async Task<Candidate[]> SearchCatalogAsync(string keywords, CancellationToken token)
    {
        Requests.Count("netease.search");
        var query = Uri.EscapeDataString(keywords);
        var result = await catalog.GetFromJsonAsync<Search>(
            $"https://music.163.com/api/search/get?s={query}&type=1&limit=20&offset=0", token);
        if (result?.Code == 200 && result.Result?.SongCount == 0) return [];
        if (result?.Code != 200 || result.Result?.Songs == null) throw new HttpRequestException();
        return result.Result.Songs
            .Where(s => s.Id > 0 && s.Duration > 0 && s.Artists is { Length: > 0 } && !string.IsNullOrEmpty(s.Name))
            .Select(s => new Candidate(Name, s.Id.ToString(),
                new Track(s.Name, string.Join(", ", s.Artists.Select(a => a.Name)), s.Album?.Name ?? "", s.Duration),
                ct => LoadAsync(s.Id.ToString(), ct))).ToArray();
    }
}
