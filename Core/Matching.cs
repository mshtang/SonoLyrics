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

    private static readonly Dictionary<char, char> VariantMap = new()
    {
        ['後'] = '后', ['麼'] = '么', ['麽'] = '么', ['裏'] = '里', ['裡'] = '里',
        ['臺'] = '台', ['檯'] = '台', ['颱'] = '台', ['發'] = '发', ['髮'] = '发',
        ['乾'] = '干', ['幹'] = '干', ['著'] = '着', ['隻'] = '只', ['準'] = '准',
        ['於'] = '于', ['範'] = '范', ['複'] = '复', ['覆'] = '复', ['劃'] = '划',
        ['歷'] = '历', ['曆'] = '历', ['採'] = '采', ['衝'] = '冲', ['彙'] = '汇',
        ['鬆'] = '松', ['遊'] = '游', ['製'] = '制', ['鍾'] = '钟', ['鐘'] = '钟',
        ['緻'] = '致', ['證'] = '证', ['薑'] = '姜', ['麵'] = '面', ['穀'] = '谷',
        ['捲'] = '卷', ['餘'] = '余', ['迴'] = '回', ['噁'] = '恶', ['繫'] = '系',
        ['係'] = '系', ['佈'] = '布', ['儘'] = '尽', ['藉'] = '借', ['疊'] = '叠',
        ['佔'] = '占', ['託'] = '托', ['鬥'] = '斗', ['昇'] = '升', ['註'] = '注',
        ['夥'] = '伙', ['週'] = '周', ['徵'] = '征', ['臟'] = '脏', ['髒'] = '脏',
        ['並'] = '并', ['併'] = '并', ['慄'] = '栗', ['祕'] = '秘', ['嚐'] = '尝',
        ['嘆'] = '叹', ['歎'] = '叹', ['恆'] = '恒', ['羣'] = '群', ['眾'] = '众',
        ['啓'] = '启', ['峯'] = '峰', ['爲'] = '为', ['衛'] = '卫', ['溫'] = '温'
    };

    private static readonly Regex VersionPattern = new(
        @"\b(live|acoustic|remix|remaster(?:ed)?|instrumental|karaoke|piano|cover|demo)\b|现场|伴奏|纯音乐|翻唱|重制",
        RegexOptions.IgnoreCase);

    private static readonly Regex BenignTitleSuffix = new(
        @"\s*(?:[(（](?:album\s+version|single\s+version|original\s+(?:version|mix)|official\s+(?:audio|video|music\s+video|mv)|audio|官方正式版|正式版|原版|录音室版|[^()（）]*《[^()（）]+》(?:插曲|主题曲|片尾曲|片头曲))[)）]|[(（](?![^()（）]*(?:live|acoustic|remix|remaster|instrumental|karaoke|piano|cover|demo|现场|伴奏|纯音乐|翻唱|重制))[^()（）]*监制[^()（）]*[)）])\s*$",
        RegexOptions.IgnoreCase);

    private static readonly Regex AlbumSuffix = new(
        @"\s*(?:-\s*(?:single|ep)|[(（](?:single|ep|[国國粤粵]|deluxe(?:\s+edition)?|expanded(?:\s+edition)?|special(?:\s+edition)?|standard(?:\s+edition)?|bonus\s+track(?:\s+version)?)[)）])\s*$",
        RegexOptions.IgnoreCase);

    private static readonly Regex QueryVersionSuffix = new(
        @"\s*[(（](?:live|现场|現場|acoustic|remix|remaster(?:ed)?)[)）]\s*$",
        RegexOptions.IgnoreCase);

    private static readonly Regex ArtistSplit = new(
        @"\s*(?:[,，、;；]|\s&\s|\s(?:feat|ft)\.\s)\s*",
        RegexOptions.IgnoreCase);

    internal static bool HasHan(string text) => text.Any(c => c is >= '\u3400' and <= '\u9fff');

    internal static string Simplify(string text) => HasHan(text)
        ? ChineseConverter.Convert(text, ChineseConversionDirection.TraditionalToSimplified) : text;

    // Fold ambiguous/variant Traditional characters that Windows NLS leaves unconverted.
    // Use strictly for comparison keys, never for display or outbound search text.
    private static string FoldVariants(string text)
    {
        char[]? buffer = null;
        for (int i = 0; i < text.Length; i++)
        {
            if (!VariantMap.TryGetValue(text[i], out var mapped)) continue;
            buffer ??= text.ToCharArray();
            buffer[i] = mapped;
        }
        return buffer == null ? text : new string(buffer);
    }

    internal static string Version(string name) => VersionPattern.Match(Simplify(name)).Value.ToLowerInvariant();

    internal static string StripBenignTitle(string name)
    {
        var current = Simplify(name).Trim();
        while (true)
        {
            var next = BenignTitleSuffix.Replace(current, "").Trim();
            if (next.Length == 0 || next == current) return current;
            current = next;
        }
    }

    internal static string BaseQueryTitle(string name)
    {
        var current = StripBenignTitle(name);
        return QueryVersionSuffix.Replace(current, "").Trim();
    }

    internal static string Key(string value) =>
        new(FoldVariants(Simplify(value.Normalize(NormalizationForm.FormKC))).ToUpperInvariant()
            .Where(char.IsLetterOrDigit).ToArray());

    internal static string TitleKey(string value) => Key(StripBenignTitle(value));

    internal static string AlbumKey(string value)
    {
        var current = Simplify(value).Trim();
        while (true)
        {
            var next = AlbumSuffix.Replace(current, "").Trim();
            if (next == current) return Key(StripBenignTitle(current));
            current = next;
        }
    }

    private static string[] RawArtists(string names) =>
        ArtistSplit.Split(names).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();

    internal static HashSet<string> ArtistKeys(string names)
    {
        HashSet<string> result = [];
        foreach (var raw in RawArtists(names))
        {
            var full = Key(raw);
            if (full.Length > 0) result.Add(full);
            bool hasHan = HasHan(raw);
            bool hasLatin = raw.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
            if (!hasHan || !hasLatin) continue;
            foreach (Match part in Regex.Matches(raw, @"[A-Za-z0-9]+(?:[\s.'’-]+[A-Za-z0-9]+)*|[\u3400-\u9fff]+"))
            {
                var token = Key(part.Value);
                if (token.Length >= 2) result.Add(token);
            }
        }
        return result;
    }

    private static bool PrefixArtistMatch(string[] a, string[] b)
    {
        static string[] Words(string name) =>
            Regex.Split(name.Normalize(NormalizationForm.FormKC), @"[\s·.]+")
                .Select(Key).Where(w => w.Length > 0).ToArray();
        static bool Prefix(string[] shorter, string[] longer)
        {
            if (shorter.Length == 0 || shorter.Length >= longer.Length) return false;
            var joined = string.Concat(shorter);
            if (joined.Length < (HasHan(joined) ? 2 : 4)) return false;
            for (int i = 0; i < shorter.Length; i++)
                if (shorter[i] != longer[i]) return false;
            return true;
        }
        foreach (var x in a)
        {
            var wx = Words(x);
            foreach (var y in b)
            {
                var wy = Words(y);
                if (Prefix(wx, wy) || Prefix(wy, wx)) return true;
            }
        }
        return false;
    }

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
        if (Version(target.Title) != Version(hit.Title)) return 0;
        string title = TitleKey(target.Title);
        if (title.Length == 0 || title != TitleKey(hit.Title)) return 0;
        var rawA = RawArtists(target.Artist);
        var rawB = RawArtists(hit.Artist);
        var a = ArtistKeys(target.Artist);
        var b = ArtistKeys(hit.Artist);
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
        bool ensemble = rawA.Length >= 2 && rawB.Length >= 2 && episode && delta <= 1500;
        bool prefix = common == 0 && !ensemble && sameAlbum && delta <= 1000 && PrefixArtistMatch(rawA, rawB);
        bool crossScriptAlbum = common == 0 && !ensemble && !prefix && sameAlbum && delta <= 1000
            && rawA.Length == 1 && rawB.Length == 1
            && title.Length >= 3 && HasHan(title)
            && HasHan(rawA[0]) != HasHan(rawB[0]);
        if (crossScriptAlbum)
        {
            rejection = null;
            return 75;
        }
        rejection = "artist";
        if (common == 0 && !ensemble && !prefix) return 0;
        rejection = "partial-artist-without-album-or-close-duration";
        if (!exact && !sameAlbum && !episode && !(delta <= 2000 && common >= 1)) return 0;
        rejection = "duration-over-3s-without-exact-artist-and-album";
        if (delta > 3000 && !(exact && sameAlbum)) return 0;
        rejection = null;
        return 40 + (exact ? 30 : common > 0 ? 23 : prefix ? 18 : 15)
            + (sameAlbum ? 10 : episode ? 8 : 0)
            + (delta switch { <= 1000 => 20, <= 2000 => 18, <= 3000 => 15, null => 0, _ => 10 });
    }

    public static Candidate[] Rank(Track target, IEnumerable<Candidate> hits)
    {
        List<Candidate> accepted = [];
        Dictionary<string, int> rejected = [];
        Dictionary<string, List<(int Delta, object Entry)>> examples = [];
        int total = 0;
        foreach (var hit in hits)
        {
            total++;
            var score = Score(target, hit.Song, out var reason);
            if (reason == null) accepted.Add(hit with { Score = score });
            else
            {
                rejected[reason] = rejected.GetValueOrDefault(reason) + 1;
                if (!examples.TryGetValue(reason, out var list)) examples[reason] = list = [];
                int delta = Math.Abs((target.DurationMs - hit.Song.DurationMs) ?? int.MaxValue);
                if (list.Count < 3 || delta < list[^1].Delta)
                {
                    list.Add((delta, new { reason, hit.Id, song = MatchLog.Song(hit.Song) }));
                    list.Sort((x, y) => x.Delta.CompareTo(y.Delta));
                    if (list.Count > 3) list.RemoveAt(3);
                }
            }
        }
        var sampleEntries = examples.Values.SelectMany(list => list.Select(x => x.Entry)).ToArray();
        MatchLog.Step("rank", new { target = MatchLog.Song(target), total, accepted = accepted.Count, rejected, examples = sampleEntries });
        return accepted.OrderByDescending(h => h.Score).ThenByDescending(h => h.Timed)
            .ThenBy(h => Math.Abs((target.DurationMs - h.Song.DurationMs) ?? int.MaxValue))
            .DistinctBy(h => (h.Source, h.Id)).ToArray();
    }
}
