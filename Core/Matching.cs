using Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter;
using System.Text;
using System.Text.RegularExpressions;

namespace SonoLyrics;

public sealed record Candidate(string Source, string Id, Track Song, Func<CancellationToken, Task<Lyrics>> Load,
    int Score = 0, bool Timed = false);

public abstract class SearchProvider : IProvider
{
    public virtual bool CacheAllowed => false;
    internal virtual async Task<Lyrics> ReloadAsync(string id, Track song, CancellationToken token)
    {
        var items = await SearchAsync($"{song.Title} {song.Artist}", song, token);
        var found = items.FirstOrDefault(c => c.Id == id);
        return found == null ? new(Status.Missing, Name) : await found.Load(token);
    }

    public abstract string Name { get; }
    // A null track indicates a free-text search. Keep all versions for explicit selection.
    public abstract Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token);

    internal virtual async Task<Candidate[]> RankedAsync(Track track, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(track.Title)) return [];
        var query = $"{track.Title} {track.Artist}".Trim();
        MatchLog.Step("search", query);
        var hits = await SearchAsync(query, track, token);
        return Matcher.Rank(track, hits);
    }

    public async Task<Lyrics> FindAsync(Track track, CancellationToken token)
    {
        try
        {
            var hits = await RankedAsync(track, token);
            return hits.Length == 0 ? new(Status.Missing, Name) : await hits[0].Load(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new(Status.Unavailable, Name); }
    }
}

internal static class Matcher
{
    internal const int CloseGap = 5;

    internal static string Simplify(string text) => text.Any(c => c is >= '\u4e00' and <= '\u9fff')
        ? ChineseConverter.Convert(text, ChineseConversionDirection.TraditionalToSimplified) : text;

    internal static string Version(string name) => Regex.Match(Simplify(name),
        @"\b(live|acoustic|remix|remaster(?:ed)?|instrumental|karaoke|piano|cover|demo)\b|现场|伴奏|纯音乐|翻唱|重制",
        RegexOptions.IgnoreCase).Value.ToLowerInvariant();

    internal static string Key(string value) =>
        new(Simplify(value.Normalize(NormalizationForm.FormKC)).ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    internal static string AlbumKey(string value) =>
        Key(Regex.Replace(value, @"\s*(?:[(（][国國][)）]|-\s*Single)\s*$", "", RegexOptions.IgnoreCase));

    private static HashSet<string> Artists(string names) =>
        Regex.Split(names, @"\s*(?:[,，、;；]|\s&\s|\sfeat\.\s)\s*", RegexOptions.IgnoreCase)
            .Select(Key).Where(n => n.Length > 0).ToHashSet();

    // Do not infer identity from duration alone. For localized ensemble credits require
    // both the same program and episode plus a near-identical running time.
    private static bool SameEpisode(string a, string b)
    {
        static (string Name, string Number) Episode(string title)
        {
            var m = Regex.Match(title, @"第([0-9一二三四五六七八九十]+)期");
            if (!m.Success) return ("", "");
            string n = m.Groups[1].Value;
            int digit = "零一二三四五六七八九十".IndexOf(n, StringComparison.Ordinal);
            return (title[..m.Index], digit >= 0 ? digit.ToString() : n);
        }
        var x = Episode(a);
        var y = Episode(b);
        return x.Name.Length >= 4 && y.Name.Length >= 4 && x.Number == y.Number &&
            (x.Name.StartsWith(y.Name, StringComparison.Ordinal) || y.Name.StartsWith(x.Name, StringComparison.Ordinal));
    }

    public static int Score(Track target, Track hit) => Score(target, hit, out _);

    private static int Score(Track target, Track hit, out string? rejection)
    {
        rejection = "title-or-version";
        // Keep version words such as Live, Remix, acoustic and remaster in the title key.
        string title = Key(target.Title);
        if (title.Length == 0 || title != Key(hit.Title)) return 0;
        var a = Artists(target.Artist);
        var b = Artists(hit.Artist);
        var album = AlbumKey(target.Album);
        var other = AlbumKey(hit.Album);
        bool sameAlbum = album.Length > 0 && album == other;
        bool episode = SameEpisode(album, other);
        int? delta = target.DurationMs is > 0 && hit.DurationMs is > 0
            ? Math.Abs(target.DurationMs.Value - hit.DurationMs.Value) : null;
        rejection = "duration-over-5s";
        if (delta > 5000) return 0;
        int common = a.Intersect(b).Count();
        bool exact = common > 0 && a.SetEquals(b);
        bool ensemble = a.Count >= 2 && b.Count >= 2 && episode && delta <= 1500;
        rejection = "artist";
        if (common == 0 && !ensemble) return 0;
        rejection = "partial-artist-without-album-or-close-duration";
        if (!exact && !sameAlbum && !episode && !(delta <= 2000 && common >= 1)) return 0;
        rejection = "duration-over-3s-without-exact-artist-and-album";
        if (delta > 3000 && !(exact && sameAlbum)) return 0;
        rejection = null;
        return 40 + (exact ? 30 : common > 0 ? 23 : 15)
            + (sameAlbum ? 10 : episode ? 8 : 0)
            + (delta switch { <= 1000 => 20, <= 2000 => 18, <= 3000 => 15, null => 0, _ => 10 });
    }

    public static Candidate[] Rank(Track target, IEnumerable<Candidate> hits)
    {
        List<Candidate> accepted = [];
        Dictionary<string, int> rejected = [];
        List<object> examples = [];
        int total = 0;
        foreach (var hit in hits)
        {
            total++;
            var score = Score(target, hit.Song, out var reason);
            if (reason == null) accepted.Add(hit with { Score = score });
            else
            {
                if (!rejected.ContainsKey(reason))
                    examples.Add(new { reason, hit.Id, song = MatchLog.Song(hit.Song) });
                rejected[reason] = rejected.GetValueOrDefault(reason) + 1;
            }
        }
        MatchLog.Step("rank", new { target = MatchLog.Song(target), total, accepted = accepted.Count, rejected, examples });
        return accepted.OrderByDescending(h => h.Score).ThenByDescending(h => h.Timed)
            .ThenBy(h => Math.Abs((target.DurationMs - h.Song.DurationMs) ?? int.MaxValue))
            .DistinctBy(h => (h.Source, h.Id)).ToArray();
    }
}
