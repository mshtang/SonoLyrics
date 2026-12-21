using Lyricify.Lyrics.Helpers;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.LRCLIB;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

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
    public string Name => "LRCLIB";

    public async Task<Lyrics> FindAsync(Track track, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist))
            return new(Status.Missing, Name);
        var results = await new Api().Search(track.Title, track.Artist, track.Album).WaitAsync(token);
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
            var score = CompareHelper.CompareTrack(meta, new LRCLIBSearchResult(item));
            if (score < CompareHelper.MatchType.High || !Same(track.Title, item.TrackName)
                || !Same(track.Artist, item.ArtistName)
                || (track.Album.Length > 0 && !Same(track.Album, item.AlbumName))
                || (track.DurationMs is int ms && Math.Abs(ms - item.Duration * 1000) > 2000)) continue;
            if (!string.IsNullOrWhiteSpace(item.SyncedLyrics))
            {
                var parsed = ParseHelper.ParseLyrics(item.SyncedLyrics, LyricsRawTypes.Lrc);
                var lines = parsed?.Lines?.Where(l => l.StartTime >= 0)
                    .Select(l => new Line(l.StartTime!.Value, l.Text)).OrderBy(l => l.StartMs).ToArray();
                if (lines?.Length > 0) return new(Status.Synced, Name, lines, Match: score.ToString());
            }
            if (!string.IsNullOrWhiteSpace(item.PlainLyrics))
                best = new(Status.Plain, Name, Text: item.PlainLyrics, Match: score.ToString());
        }
        return best;
    }
}

