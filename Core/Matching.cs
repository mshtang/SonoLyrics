using Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter;
using System.Globalization;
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
        LookupLog.Step("search", query);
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
        @"\s*(?:[(（](?:album\s+version|single\s+version|original\s+(?:version|mix)|official\s+(?:audio|video|music\s+video|mv)|audio|官方正式版|正式版|原版|录音室版)[)）]|[(（](?![^()（）]*(?:live|acoustic|remix|remaster|instrumental|karaoke|piano|cover|demo|现场|伴奏|纯音乐|翻唱|重制))[^()（）]*(?:《[^()（）]+》|监制)[^()（）]*[)）])\s*$",
        RegexOptions.IgnoreCase);

    private static readonly Regex LeadingThe = new(@"^the\s+", RegexOptions.IgnoreCase);

    private static readonly Regex FeatInTitle = new(
        @"\s*(?:[(（\[]\s*(?:feat|ft)\.?\s*([^()（）\[\]]+?)\s*[)）\]]|(?:[-–—]\s*)?(?:feat|ft)\.\s+([^()（）\[\]]+?))\s*$",
        RegexOptions.IgnoreCase);

    private static readonly Regex AnyParens = new(@"\s*(?:\([^()]*\)|（[^（）]*）|\[[^\[\]]*\]|【[^【】]*】)\s*");

    private static readonly Regex BilingualHanFirst = new(@"^([\u3400-\u9fff0-9·\s]+?)\s+([A-Za-z\u00c0-\u024f0-9'’\s.\-]+)$");
    private static readonly Regex BilingualLatinFirst = new(@"^([A-Za-z\u00c0-\u024f0-9'’\s.\-]+?)\s+([\u3400-\u9fff0-9·\s]+)$");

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

    internal static bool HasLatin(string text) =>
        text.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '\u00c0' and <= '\u024f');

    internal static bool AllPartsHan(string artist)
    {
        var parts = RawArtists(artist);
        return parts.Length > 0 && parts.All(p => HasHan(p) || !HasLatin(p));
    }

    internal static string Simplify(string text) => HasHan(text)
        ? ChineseConverter.Convert(text, ChineseConversionDirection.TraditionalToSimplified) : text;

    // Fold ambiguous/variant Traditional characters and common Latin ligatures.
    // Use strictly for comparison keys, never for display or outbound search text.
    private static string FoldVariants(string text)
    {
        StringBuilder? buffer = null;
        for (int i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is 'œ' or 'Œ')
            {
                buffer ??= new StringBuilder(text, 0, i, text.Length + 2);
                buffer.Append("oe");
            }
            else if (ch is 'æ' or 'Æ')
            {
                buffer ??= new StringBuilder(text, 0, i, text.Length + 2);
                buffer.Append("ae");
            }
            else if (VariantMap.TryGetValue(ch, out var mapped))
            {
                buffer ??= new StringBuilder(text, 0, i, text.Length);
                buffer.Append(mapped);
            }
            else buffer?.Append(ch);
        }
        return buffer == null ? text : buffer.ToString();
    }

    internal static string Version(string name) => VersionPattern.Match(Simplify(name)).Value.ToLowerInvariant();

    internal static (string[] Feats, string Clean) ExtractFeat(string name)
    {
        var current = Simplify(name).Trim();
        List<string> feats = [];
        while (true)
        {
            var m = FeatInTitle.Match(current);
            if (!m.Success) break;
            var rawFeat = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            feats.AddRange(RawArtists(rawFeat));
            current = current[..m.Index].Trim();
        }
        return (feats.ToArray(), current);
    }

    internal static string StripBenignTitle(string name)
    {
        var (_, current) = ExtractFeat(name);
        while (true)
        {
            var next = BenignTitleSuffix.Replace(current, "").Trim();
            if (next.Length == 0 || next == current) return current;
            current = next;
        }
    }

    internal static string StripParensForQuery(string name)
    {
        var current = Simplify(name).Trim();
        var stripped = Regex.Replace(AnyParens.Replace(current, " "), @"\s+", " ").Trim();
        return stripped.Length > 0 ? stripped : current;
    }

    internal static string BaseQueryTitle(string name)
    {
        var current = StripBenignTitle(name);
        return QueryVersionSuffix.Replace(current, "").Trim();
    }

    // Strip combining diacritics attached to ASCII Latin base letters only, so
    // non-Latin marks (e.g., Japanese dakuten/handakuten in が/ぱ) remain intact.
    private static string FoldLatinMarks(string text)
    {
        if (!text.Any(c => c is >= '\u00c0' and <= '\u024f' or >= '\u1e00' and <= '\u1eff' or >= '\u0300' and <= '\u036f'))
            return text;
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var buffer = new StringBuilder(decomposed.Length);
        bool latinBase = false;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                if (!latinBase) buffer.Append(ch);
                continue;
            }
            latinBase = ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
            buffer.Append(ch);
        }
        return buffer.ToString().Normalize(NormalizationForm.FormC);
    }

    internal static string Key(string value) =>
        new(FoldLatinMarks(FoldVariants(Simplify(value.Normalize(NormalizationForm.FormKC)))).ToUpperInvariant()
            .Where(char.IsLetterOrDigit).ToArray());

    internal static string TitleKey(string value) => Key(StripBenignTitle(value));

    internal readonly record struct TitleParts(string Full, string? Han = null, string? Latin = null)
    {
        public bool IsBilingual => Han != null && Latin != null;
    }

    internal static TitleParts SplitTitle(string value)
    {
        var clean = StripBenignTitle(value);
        var full = Key(clean);
        var m = BilingualHanFirst.Match(clean);
        if (!m.Success) m = BilingualLatinFirst.Match(clean);
        if (!m.Success) return new(full);
        var a = m.Groups[1].Value.Trim();
        var b = m.Groups[2].Value.Trim();
        // Require actual Han on one side and actual Latin letters on the other so
        // numbered titles like "Miss You 3000" or "序曲 2024" are never split.
        string? han = HasHan(a) && !HasLatin(a) && HasLatin(b) && !HasHan(b) ? a
            : HasHan(b) && !HasLatin(b) && HasLatin(a) && !HasHan(a) ? b
            : null;
        if (han == null) return new(full);
        var latin = han == a ? b : a;
        var hanKey = Key(han);
        var latinKey = Key(latin);
        return hanKey.Length >= 2 && latinKey.Length >= 4
            ? new(full, hanKey, latinKey)
            : new(full);
    }

    internal static bool TitlesMatch(TitleParts a, TitleParts b, out bool exactFull, out string matched)
    {
        exactFull = false;
        matched = "";
        if (a.Full.Length == 0 || b.Full.Length == 0) return false;
        if (a.Full == b.Full)
        {
            exactFull = true;
            matched = a.Full;
            return true;
        }
        // When both titles are bilingual, never match on just one shared fragment.
        if (a.IsBilingual && b.IsBilingual) return false;
        var single = a.IsBilingual ? b : b.IsBilingual ? a : default;
        var bi = a.IsBilingual ? a : b.IsBilingual ? b : default;
        if (bi.Full == null || single.Full == null) return false;
        if (single.Full == bi.Han || single.Full == bi.Latin)
        {
            matched = single.Full;
            return true;
        }
        return false;
    }

    internal static HashSet<string> TitleKeys(string value)
    {
        var parts = SplitTitle(value);
        HashSet<string> keys = [];
        if (parts.Full.Length > 0) keys.Add(parts.Full);
        if (parts.Han != null) keys.Add(parts.Han);
        if (parts.Latin != null) keys.Add(parts.Latin);
        return keys;
    }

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
            var stripped = LeadingThe.Replace(raw, "");
            var full = Key(stripped.Length >= 2 ? stripped : raw);
            if (full.Length > 0) result.Add(full);
            bool hasHan = HasHan(raw);
            bool hasLatin = HasLatin(raw);
            if (!hasHan || !hasLatin) continue;
            foreach (Match part in Regex.Matches(raw, @"[\p{L}\p{N}-[\u3400-\u9fff]]+(?:[\s.'’-]+[\p{L}\p{N}-[\u3400-\u9fff]]+)*|[\u3400-\u9fff]+"))
            {
                var partStripped = LeadingThe.Replace(part.Value, "");
                var token = Key(partStripped.Length >= 2 ? partStripped : part.Value);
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
        static IEnumerable<string> Segments(string name)
        {
            yield return name;
            foreach (Match m in Regex.Matches(name, @"[(（]([^()（）]+)[)）]"))
                yield return m.Groups[1].Value;
        }
        static bool Prefix(string[] shorter, string[] longer)
        {
            if (shorter.Length == 0 || shorter.Length >= longer.Length) return false;
            var joined = string.Concat(shorter);
            if (joined.Length < (HasHan(joined) ? 2 : 4)) return false;
            for (int i = 0; i < shorter.Length; i++)
                if (shorter[i] != longer[i]) return false;
            return true;
        }
        foreach (var x in a.SelectMany(Segments))
        {
            var wx = Words(x);
            foreach (var y in b.SelectMany(Segments))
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
        var (tFeat, _) = ExtractFeat(target.Title);
        var (hFeat, _) = ExtractFeat(hit.Title);
        var tParts = SplitTitle(target.Title);
        var hParts = SplitTitle(hit.Title);
        if (!TitlesMatch(tParts, hParts, out bool exactFullTitle, out var matchedTitle)) return 0;
        var rawA = RawArtists(target.Artist);
        var rawB = RawArtists(hit.Artist);
        var primaryA = ArtistKeys(target.Artist);
        var primaryB = ArtistKeys(hit.Artist);
        var featA = tFeat.SelectMany(ArtistKeys).ToHashSet();
        var featB = hFeat.SelectMany(ArtistKeys).ToHashSet();
        var allA = new HashSet<string>(primaryA);
        allA.UnionWith(featA);
        var allB = new HashSet<string>(primaryB);
        allB.UnionWith(featB);
        var album = AlbumKey(target.Album);
        var other = AlbumKey(hit.Album);
        bool sameAlbum = album.Length > 0 && album == other;
        bool episode = SameEpisode(album, other);
        int? delta = target.DurationMs is > 0 && hit.DurationMs is > 0
            ? Math.Abs(target.DurationMs.Value - hit.DurationMs.Value) : null;
        rejection = "duration-over-5s";
        if (delta > 5000) return 0;
        rejection = "artist";
        // Explicit featured artists must appear on the other recording (either as feat or in artist credits).
        // When the target has no feat tag (e.g. a localized title dropped it), allow a hit with feat on the
        // exact same album within 1s so solo vs collab mismatches on other releases still stay blocked.
        if (featA.Count > 0 && !featA.IsSubsetOf(allB)
            || featB.Count > 0 && !featB.IsSubsetOf(allA) && !(featA.Count == 0 && sameAlbum && delta <= 1000)) return 0;
        int primaryCommon = primaryA.Intersect(primaryB).Count();
        int common = allA.Intersect(allB).Count();
        bool exact = primaryCommon > 0 && allA.SetEquals(allB);
        bool ensemble = rawA.Length >= 2 && rawB.Length >= 2 && episode && delta <= 1500;
        bool prefix = primaryCommon == 0 && !ensemble && sameAlbum && delta <= 1000 && PrefixArtistMatch(rawA, rawB);
        bool crossScriptAlbum = primaryCommon == 0 && !ensemble && !prefix && sameAlbum && delta <= 1000
            && rawA.Length == 1 && rawB.Length == 1
            && matchedTitle.Length >= 3 && HasHan(matchedTitle)
            && HasHan(rawA[0]) != HasHan(rawB[0]);
        if (crossScriptAlbum)
        {
            rejection = null;
            return 75;
        }
        rejection = "artist";
        if (primaryCommon == 0 && !ensemble && !prefix) return 0;
        rejection = "partial-artist-without-album-or-close-duration";
        if (!exact && !sameAlbum && !episode && !(delta <= 2000 && primaryCommon >= 1)) return 0;
        rejection = "duration-over-3s-without-exact-artist-and-album";
        if (delta > 3000 && !(exact && sameAlbum)) return 0;
        if (!exactFullTitle && !(exact || common > 0 || sameAlbum && delta <= 1000)) return 0;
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
                    list.Add((delta, new { reason, hit.Id, song = LookupLog.Song(hit.Song) }));
                    list.Sort((x, y) => x.Delta.CompareTo(y.Delta));
                    if (list.Count > 3) list.RemoveAt(3);
                }
            }
        }
        var sampleEntries = examples.Values.SelectMany(list => list.Select(x => x.Entry)).ToArray();
        var ranked = accepted.OrderByDescending(h => h.Score).ThenByDescending(h => h.Timed)
            .ThenBy(h => Math.Abs((target.DurationMs - h.Song.DurationMs) ?? int.MaxValue))
            .DistinctBy(h => (h.Source, h.Id)).ToArray();
        var best = ranked.Length > 0 ? ranked[0] : null;
        int? gap = ranked.Length > 1 ? ranked[0].Score - ranked[1].Score : null;
        var (tFeat, _) = ExtractFeat(target.Title);
        var artistKeys = ArtistKeys(target.Artist);
        foreach (var f in tFeat) { var k = Key(f); if (k.Length > 0) artistKeys.Add(k); }
        LookupLog.RecordMatch(target, TitleKeys(target.Title).ToArray(), Version(target.Title),
            artistKeys.ToArray(), AlbumKey(target.Album), total, ranked.Length, best, gap, rejected, sampleEntries);
        return ranked;
    }
}
