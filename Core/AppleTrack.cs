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
    private record Results(Song[]? Songs);
    private record Song(long Id, string Name, Artist[] Artists, Album? Album, int Duration);
    private record Artist(string Name);
    private record Album(string Name);

    internal override Task<Candidate[]> RankedAsync(Track track, CancellationToken token) =>
        RankCachedAsync(track, null, 0, token);

    internal static string QueryKey(Track song) =>
        "query:1:" + Matcher.Simplify($"{song.Title} {song.Artist}".Trim()).ToUpperInvariant() + "|" + song.Album + "|" + song.DurationMs;

    internal async Task<Candidate[]> RankCachedAsync(Track original, LyricsCache? cache, long epoch, CancellationToken token)
    {
        if (original.StableId?.StartsWith(AppleTrack.Prefix, StringComparison.Ordinal) != true ||
            !long.TryParse(original.StableId.AsSpan(AppleTrack.Prefix.Length), out var id) || id <= 0)
        {
            var key = QueryKey(original);
            if (cache?.Miss(key) == true) return [];
            var hits = await base.RankedAsync(original, token);
            if (hits.Length == 0 && !string.IsNullOrWhiteSpace(original.Title)) cache?.SaveMiss(key, 12, epoch);
            return hits;
        }

        var tried = new HashSet<string>();
        async Task<Candidate[]> SearchOnce(Track song)
        {
            var key = QueryKey(song);
            if (string.IsNullOrWhiteSpace(song.Title) || !tried.Add(Matcher.Simplify($"{song.Title} {song.Artist}").ToUpperInvariant()) || cache?.Miss(key) == true) return [];
            var ranked = await SearchLocalizedAsync(song, token);
            if (ranked.Length == 0) cache?.SaveMiss(key, 12, epoch);
            return ranked;
        }

        static bool Chinese(string text) => Regex.IsMatch(text, @"[\u4e00-\u9fff]");
        var known = cache?.Title(original.Key)?.Song;
        bool title = Chinese(original.Title), artist = Chinese(original.Artist);
        if (known == null && title && artist) return await SearchOnce(original);
        Candidate[] first = [];
        if (known == null && !title && !artist && !Chinese(original.Album))
        {
            try { first = await SearchOnce(original); }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException) { }
            if (first.FirstOrDefault()?.Score >= 88) return first;
        }
        var local = known ?? await LocalizedAsync(original, id, cache, epoch, token);
        if (local?.DurationMs is int duration && (original.DurationMs == null || Math.Abs((long)duration - original.DurationMs.Value) <= 5000))
        {
            try
            {
                var hits = await SearchOnce(local with { DurationMs = original.DurationMs ?? local.DurationMs });
                if (hits.Length > 0) return hits;
            }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException) { }
        }
        return first.Length > 0 ? first : await SearchOnce(original);
    }

    private async Task<Track?> LocalizedAsync(Track original, long id, LyricsCache? cache, long epoch, CancellationToken token)
    {
        foreach (var country in new[] { "cn", "hk", "tw" })
        {
            token.ThrowIfCancellationRequested();
            var miss = $"{original.Key}|{country}";
            if (cache?.Miss(miss) == true) continue;
            using var region = CancellationTokenSource.CreateLinkedTokenSource(token);
            region.CancelAfter(1000);
            Lookup? lookup;
            try
            {
                Requests.Count("itunes." + country);
                lookup = await catalog.GetFromJsonAsync<Lookup>(
                    $"https://itunes.apple.com/lookup?id={id}&country={country}", region.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                continue;
            }
            if (lookup?.Results is { Length: 0 }) cache?.SaveMiss(miss, 168, epoch);
            var item = lookup?.Results?.FirstOrDefault(r => r?.TrackId == id);
            if (item == null || string.IsNullOrWhiteSpace(item.TrackName) || string.IsNullOrWhiteSpace(item.ArtistName)
                || item.TrackTimeMillis <= 0 || original.DurationMs is int ms && Math.Abs((long)ms - item.TrackTimeMillis) > 5000)
                continue;

            var title = Regex.Replace(Matcher.Simplify(item.TrackName),
                @"\s*[(（][^()（）]*《[^()（）]+》(?:插曲|主题曲|片尾曲|片头曲)[)）]$", "");
            var artist = Matcher.Simplify(item.ArtistName);
            if (string.IsNullOrWhiteSpace(title)) continue;
            if (!Regex.IsMatch(title + artist, @"[\u4e00-\u9fff]"))
            {
                cache?.SaveMiss(miss, 168, epoch);
                continue;
            }
            var target = new Track(title, artist, Matcher.Simplify(item.CollectionName ?? ""), item.TrackTimeMillis);
            cache?.SaveTitle(original.Key, new(country, target), epoch);
            return target;
        }
        return null;
    }

    private async Task<Candidate[]> SearchLocalizedAsync(Track target, CancellationToken token)
    {
        Requests.Count("netease.search");
        var query = Uri.EscapeDataString(Matcher.Simplify($"{target.Title} {target.Artist}".Trim()));
        var result = await catalog.GetFromJsonAsync<Search>(
            $"https://music.163.com/api/search/get?s={query}&type=1&limit=20&offset=0", token);
        if (result?.Code != 200 || result.Result?.Songs == null) throw new HttpRequestException();
        return Matcher.Rank(target, result.Result.Songs
            .Where(s => s.Id > 0 && s.Duration > 0 && s.Artists is { Length: > 0 } && !string.IsNullOrEmpty(s.Name))
            .Select(s => new Candidate(Name, s.Id.ToString(),
                new Track(s.Name, string.Join(", ", s.Artists.Select(a => a.Name)), s.Album?.Name ?? "", s.Duration),
                ct => LoadAsync(s.Id.ToString(), ct))));
    }
}
