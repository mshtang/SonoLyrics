using Lyricify.Lyrics.Helpers;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.LRCLIB;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;
using System.Net.Http.Json;

namespace SonoLyrics;

public record Line(int StartMs, string Text, string? Translation = null);
public enum Status { Missing, Unavailable, Plain, Synced }
public record Lyrics(Status Status, string Source = "", Line[]? Lines = null, string? Text = null,
    string? Match = null);

public interface IProvider
{
    string Name { get; }
    bool CacheAllowed => false;
    Task<Lyrics> FindAsync(Track track, CancellationToken token);
}

public sealed class LrcLib : IProvider
{
    private static readonly HttpClient Client = new() { BaseAddress = new Uri("https://lrclib.net/api/") };
    public string Name => "LRCLIB";

    public async Task<Lyrics> FindAsync(Track track, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist))
            return new(Status.Missing, Name);
        // The helper's Search cannot cancel an in-flight request. Keep its DTOs, matcher and parser.
        var query = $"search?track_name={Uri.EscapeDataString(track.Title)}&artist_name={Uri.EscapeDataString(track.Artist)}";
        if (!string.IsNullOrWhiteSpace(track.Album)) query += "&album_name=" + Uri.EscapeDataString(track.Album);
        using var request = new HttpRequestMessage(HttpMethod.Get, query);
        request.Headers.UserAgent.ParseAdd("SonoLyrics/0.1 (Windows desktop)");
        using var response = await Client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<List<SearchResultItem>>(token);
        return results is null ? new(Status.Unavailable, Name) : Match(track, results);
    }

    public Lyrics Match(Track track, IEnumerable<SearchResultItem> items)
    {
        static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        var meta = new TrackMetadata { Title = track.Title, Artist = track.Artist,
            Album = track.Album, DurationMs = track.DurationMs };
        Lyrics best = new(Status.Missing, Name);
        foreach (var item in items)
        {
            if (item?.TrackName is null || item.ArtistName is null || item.AlbumName is null) continue;
            var score = CompareHelper.CompareTrack(meta, new LRCLIBSearchResult(item));
            if (score < CompareHelper.MatchType.High || !Same(track.Title, item.TrackName)
                || !Same(track.Artist, item.ArtistName)
                || (track.Album.Length > 0 && !Same(track.Album, item.AlbumName))
                || (track.DurationMs is int ms && Math.Abs(ms - item.Duration * 1000) > 2000)) continue;
            if (!string.IsNullOrWhiteSpace(item.SyncedLyrics))
            {
                var parsed = ParseHelper.ParseLyrics(item.SyncedLyrics, LyricsRawTypes.Lrc);
                var lines = parsed?.Lines?.Where(l => l.StartTime >= 0 && !string.IsNullOrWhiteSpace(l.Text))
                    .GroupBy(l => l.StartTime!.Value).OrderBy(g => g.Key)
                    .Select(g => Combine(g.Key, g.Select(l => l.Text).Distinct().ToArray())).ToArray();
                if (lines?.Length > 0)
                {
                    best = new(Status.Synced, Name, lines, Match: score.ToString());
                    if (lines.Any(l => l.Translation != null)) return best;
                }
            }
            if (best.Status != Status.Synced && !string.IsNullOrWhiteSpace(item.PlainLyrics))
                best = new(Status.Plain, Name, Text: item.PlainLyrics, Match: score.ToString());
        }
        return best;
    }

    private static Line Combine(int ms, string[] texts)
    {
        static bool Han(string text) => text.Any(c => c is >= '\u4e00' and <= '\u9fff');
        if (texts.Length == 2 && Han(texts[0]) != Han(texts[1]))
            return new(ms, texts.First(t => !Han(t)), texts.First(Han));
        return new(ms, string.Join("\n", texts));
    }
}

