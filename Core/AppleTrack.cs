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

    internal override async Task<Candidate[]> RankedAsync(Track track, CancellationToken token)
    {
        if (track.StableId?.StartsWith(AppleTrack.Prefix, StringComparison.Ordinal) == true &&
            long.TryParse(track.StableId.AsSpan(AppleTrack.Prefix.Length), out var id) && id > 0)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(3500);
            try
            {
                var hits = await LocalizedAsync(track, id, budget.Token);
                if (hits.Length > 0) return hits;
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
            }
        }
        return await base.RankedAsync(track, token);
    }

    private async Task<Candidate[]> LocalizedAsync(Track original, long id, CancellationToken token)
    {
        foreach (var country in new[] { "cn", "hk", "tw" })
        {
            token.ThrowIfCancellationRequested();
            using var region = CancellationTokenSource.CreateLinkedTokenSource(token);
            region.CancelAfter(1000);
            Lookup? lookup;
            try
            {
                lookup = await catalog.GetFromJsonAsync<Lookup>(
                    $"https://itunes.apple.com/lookup?id={id}&country={country}", region.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                continue;
            }

            var item = lookup?.Results?.FirstOrDefault(r => r.TrackId == id);
            if (item == null || string.IsNullOrWhiteSpace(item.TrackName) || string.IsNullOrWhiteSpace(item.ArtistName)
                || item.TrackTimeMillis <= 0 || original.DurationMs is int ms && Math.Abs((long)ms - item.TrackTimeMillis) > 5000)
                continue;

            // Normalize before stripping soundtrack credits so 主題曲 and 主题曲 match alike.
            var title = Regex.Replace(Matcher.Simplify(item.TrackName),
                @"\s*[(（][^()（）]*《[^()（）]+》(?:插曲|主题曲|片尾曲|片头曲)[)）]$", "");
            var artist = Matcher.Simplify(item.ArtistName);
            if (string.IsNullOrWhiteSpace(title) || !Regex.IsMatch(title + artist, @"[\u4e00-\u9fff]")) continue;
            var target = new Track(title, artist, Matcher.Simplify(item.CollectionName ?? ""),
                original.DurationMs ?? item.TrackTimeMillis);
            return await SearchLocalizedAsync(target, token);
        }
        return [];
    }

    private async Task<Candidate[]> SearchLocalizedAsync(Track target, CancellationToken token)
    {
        var query = Uri.EscapeDataString($"{target.Title} {target.Artist}");
        var result = await catalog.GetFromJsonAsync<Search>(
            $"https://music.163.com/api/search/get?s={query}&type=1&limit=20&offset=0", token);
        if (result?.Code != 200 || result.Result?.Songs == null) return [];
        return Matcher.Rank(target, result.Result.Songs
            .Where(s => s.Id > 0 && s.Duration > 0 && s.Artists is { Length: > 0 } && !string.IsNullOrEmpty(s.Name))
            .Select(s => new Candidate(Name, s.Id.ToString(),
                new Track(s.Name, string.Join(", ", s.Artists.Select(a => a.Name)), s.Album?.Name ?? "", s.Duration),
                ct => LoadAsync(s.Id.ToString(), ct))));
    }
}
