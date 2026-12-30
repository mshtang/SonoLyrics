using Lyricify.Lyrics.Helpers;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.LRCLIB;
using System.Net.Http.Json;

namespace SonoLyrics;

public record Syllable(int StartMs, int Offset, int Length);
public record Line(int StartMs, string Text, string? Translation = null, Syllable[]? Syllables = null, int? EndMs = null);
public enum Status { Missing, Unavailable, Plain, Synced, Instrumental }
public record Lyrics(Status Status, string Source = "", Line[]? Lines = null, string? Text = null,
    string? Match = null)
{
    // The catalog entry belongs to the current selection, not the shared lyric body.
    [System.Text.Json.Serialization.JsonIgnore]
    internal Track? Recording { get; init; }
}

public interface IProvider
{
    string Name { get; }
    bool CacheAllowed => false;
    Task<Lyrics> FindAsync(Track track, CancellationToken token);
}

public sealed class LrcLib : SearchProvider
{
    private static readonly HttpClient Client = new() { BaseAddress = new Uri("https://lrclib.net/api/") };
    public override bool CacheAllowed => true;
    public override string Name => "LRCLIB";

    // Album fallback needs the ranked result, so do not score it again in the base class.
    public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token) =>
        track == null ? Request("q=" + Uri.EscapeDataString(query), null, token) : RankedAsync(track, token);

    internal override async Task<Lyrics> ReloadAsync(string id, Track song, CancellationToken token)
    {
        if (long.TryParse(id, out var numeric) && numeric > 0)
        {
            Requests.Count("lrclib.get");
            var url = $"https://lrclib.net/api/get/{numeric}";
            using var request = new HttpRequestMessage(HttpMethod.Get, $"get/{numeric}");
            request.Headers.UserAgent.ParseAdd($"SonoLyrics/{AppVersion.Current} (Windows desktop)");
            using var response = await Client.SendAsync(request, token);
            LookupLog.Step("lrclib-get", new { id = numeric, url, status = (int)response.StatusCode });
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return new(Status.Missing, Name);
            response.EnsureSuccessStatusCode();
            var item = await response.Content.ReadFromJsonAsync<SearchResultItem>(token);
            return item == null ? new(Status.Missing, Name) : Parse(item);
        }
        var items = await SearchAsync($"{song.Title} {song.Artist}".Trim(), null, token);
        var found = items.FirstOrDefault(c => c.Id == id);
        return found == null ? new(Status.Missing, Name) : await found.Load(token);
    }

    internal async Task<Candidate[]> RankedWithAliasAsync(Track track, Track? localized, CancellationToken token)
    {
        var primary = await RankedAsync(track, token);
        if (primary.Length > 0 || localized == null || string.IsNullOrWhiteSpace(localized.Title)) return primary;
        if (Matcher.TitleKey(localized.Title) == Matcher.TitleKey(track.Title) &&
            Matcher.Key(localized.Artist) == Matcher.Key(track.Artist)) return primary;
        LookupLog.Step("lrclib-localized-fallback", LookupLog.Song(localized));
        return await RankedAsync(localized with { DurationMs = track.DurationMs ?? localized.DurationMs }, token);
    }

    internal override async Task<Candidate[]> RankedAsync(Track track, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(track.Title)) return [];
        var filters = $"track_name={Uri.EscapeDataString(track.Title)}&artist_name={Uri.EscapeDataString(track.Artist)}";
        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            var precise = await Request(filters + "&album_name=" + Uri.EscapeDataString(track.Album), track, token);
            if (precise.Length > 0) return precise;
        }
        return await Request(filters, track, token);
    }

    private async Task<Candidate[]> Request(string query, Track? track, CancellationToken token)
    {
        Requests.Count("lrclib.search");
        if (track != null) LookupLog.Step("lrclib-search", new { withAlbum = query.Contains("&album_name="), url = "https://lrclib.net/api/search?" + query });
        using var request = new HttpRequestMessage(HttpMethod.Get, "search?" + query);
        request.Headers.UserAgent.ParseAdd($"SonoLyrics/{AppVersion.Current} (Windows desktop)");
        using var response = await Client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<List<SearchResultItem>>(token);
        LookupLog.Step("lrclib-results", results?.Count);
        return Candidates(results ?? throw new InvalidDataException(), track);
    }

    private Candidate[] Candidates(IEnumerable<SearchResultItem> items, Track? track)
    {
        List<Candidate> lyrics = [], instrumental = [];
        foreach (var item in items)
        {
            if (item?.TrackName is null || item.ArtistName is null) continue;
            bool timed = !string.IsNullOrWhiteSpace(item.SyncedLyrics);
            if (!timed && string.IsNullOrWhiteSpace(item.PlainLyrics) && item.Instrumental != true) continue;
            var song = new Track(item.TrackName, item.ArtistName, item.AlbumName ?? "",
                item.Duration > 0 ? (int)(item.Duration * 1000) : null);
            var options = !timed && string.IsNullOrWhiteSpace(item.PlainLyrics) ? instrumental : lyrics;
            options.Add(new(Name, item.Id.ToString(), song, _ => Task.FromResult(Parse(item)), Timed: timed));
        }
        // Never offer empty versions for manual selection or alongside matched lyrics.
        if (track == null) return lyrics.ToArray();
        var ranked = Matcher.Rank(track, lyrics);
        if (ranked.Length > 0 || instrumental.Count == 0) return ranked;
        return Matcher.Rank(track, instrumental).Take(1).ToArray();
    }

    internal Lyrics Match(Track track, IEnumerable<SearchResultItem> items)
    {
        var hit = Candidates(items, track).FirstOrDefault();
        return hit == null ? new(Status.Missing, Name) : hit.Load(default).GetAwaiter().GetResult();
    }

    private Lyrics Parse(SearchResultItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.SyncedLyrics))
        {
            var parsed = ParseHelper.ParseLyrics(item.SyncedLyrics, LyricsRawTypes.Lrc);
            var lines = parsed?.Lines?.Where(l => l.StartTime >= 0 && !string.IsNullOrWhiteSpace(l.Text))
                .GroupBy(l => l.StartTime!.Value).OrderBy(g => g.Key)
                .Select(g => Combine(g.Key, g.Select(l => l.Text).Distinct().ToArray())).ToArray();
            if (lines?.Length > 0) return new(Status.Synced, Name, lines, Match: "Catalog selection");
        }
        if (item.Instrumental == true && string.IsNullOrWhiteSpace(item.PlainLyrics)) return new(Status.Instrumental, Name);
        return string.IsNullOrWhiteSpace(item.PlainLyrics) ? new(Status.Missing, Name) :
            new(Status.Plain, Name, Text: item.PlainLyrics, Match: "Catalog selection");
    }
    private static Line Combine(int ms, string[] texts)
    {
        static bool Han(string text) => text.Any(c => c is >= '\u4e00' and <= '\u9fff');
        if (texts.Length == 2 && Han(texts[0]) != Han(texts[1]))
            return new(ms, texts.First(t => !Han(t)), texts.First(Han));
        return new(ms, string.Join("\n", texts));
    }
}
