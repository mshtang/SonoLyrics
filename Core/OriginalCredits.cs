using System.Text;
using System.Text.RegularExpressions;

namespace SonoLyrics;

internal enum LyricLanguage { Other, Japanese, Korean, Chinese }

public sealed record OriginalCredits(string Title, string Artist, string Album)
{
    private static readonly Regex Credit = new(
        @"^\s*(?:\[[\d:.]+\]\s*)*(?:(?:作词|作詞|作曲|填词|填詞|编曲|編曲|詞|词|曲|制作人|製作人|演唱|歌手|작사|작곡|편곡|歌|唄|lyrics|music|composer|arranger|producer)\s*[:：]|(?:written|produced|composed|arranged|lyrics|music)\s+by\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex InstrumentalPlaceholder = new(
        @"^\s*(?:\[[\d:.]+\]\s*)*(?:纯音乐[，,\s]*请欣赏|純音樂[，,\s]*請欣賞|此歌曲为没有填词的纯音乐[，,\s]*请您?欣赏|instrumental)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static Status? NonLyricStatus(IEnumerable<string> lines)
    {
        bool sawInstrumental = false;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (InstrumentalPlaceholder.IsMatch(line)) { sawInstrumental = true; continue; }
            if (Credit.IsMatch(line)) continue;
            return null;
        }
        return sawInstrumental ? Status.Instrumental : Status.Missing;
    }

    internal static Status? NonLyricStatus(Lyrics lyrics) => lyrics.Status switch
    {
        Status.Synced => NonLyricStatus(lyrics.Lines?.Select(line => line.Text) ?? []),
        Status.Plain => NonLyricStatus(lyrics.Text?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries) ?? []),
        _ => null
    };

    private static bool Kana(char c) => c is >= '\u3041' and <= '\u3096' or >= '\u30a1' and <= '\u30fa';
    private static bool Hangul(char c) => c is >= '\uac00' and <= '\ud7a3';
    private static bool Han(char c) => c is >= '\u4e00' and <= '\u9fff' or >= '\u3400' and <= '\u4dbf';

    internal static LyricLanguage Detect(Lyrics lyrics)
    {
        IEnumerable<string> lines = lyrics.Status switch
        {
            Status.Synced => lyrics.Lines?.Select(line => line.Text) ?? [],
            Status.Plain => lyrics.Text?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries) ?? [],
            _ => []
        };
        int kana = 0, hangul = 0, han = 0;
        const int threshold = 10;
        foreach (var line in lines)
        {
            if (Credit.IsMatch(line)) continue;
            foreach (char c in line.Normalize(NormalizationForm.FormKC))
            {
                if (Kana(c)) kana++;
                else if (Hangul(c)) hangul++;
                else if (Han(c)) han++;
            }
            if (kana >= threshold) return LyricLanguage.Japanese;
        }
        if (hangul >= threshold) return LyricLanguage.Korean;
        return han >= threshold ? LyricLanguage.Chinese : LyricLanguage.Other;
    }

    internal static bool UsesScript(Track song, LyricLanguage language, bool japaneseCatalog = false)
    {
        string text = song.Title + song.Artist + song.Album;
        return language switch
        {
            LyricLanguage.Chinese => text.Any(Han) && !text.Any(Kana) && !text.Any(Hangul),
            LyricLanguage.Japanese => text.Any(Kana) || japaneseCatalog && text.Any(Han),
            LyricLanguage.Korean => text.Any(Hangul),
            _ => false
        };
    }

    internal static OriginalCredits From(Track original, Track candidate, LyricLanguage language)
    {
        string Field(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) value = fallback;
            return language == LyricLanguage.Chinese ? Matcher.Simplify(value) : value;
        }
        return new(Field(candidate.Title, original.Title), Field(candidate.Artist, original.Artist),
            Field(candidate.Album, original.Album));
    }
}

public sealed partial class NetEaseProvider
{
    private static string DisplayKey(Track song, LyricLanguage language) => $"display:{language}|{song.Key}";

    internal async Task<OriginalCredits?> CreditsAsync(Track original, Lyrics lyrics, LyricsCache cache,
        long epoch, CancellationToken token)
    {
        var language = OriginalCredits.Detect(lyrics);
        if (language == LyricLanguage.Other) return null;
        var saved = cache.Title(DisplayKey(original, language))?.Song;
        var localized = cache.Title(original.Key)?.Song;
        var matched = lyrics.Recording;
        bool Suitable(Track? song, bool regional = false) => song != null && OriginalCredits.UsesScript(song, language, regional) &&
            (original.DurationMs == null || song.DurationMs == null ||
                Math.Abs((long)original.DurationMs.Value - song.DurationMs.Value) <= 5000);
        // The Chinese lookup normalizes Han characters and cannot supply Japanese spelling.
        if (Suitable(saved, true)) return OriginalCredits.From(original, saved!, language);
        if (language == LyricLanguage.Chinese && Suitable(localized))
            return OriginalCredits.From(original, localized!, language);
        if (Suitable(matched) && (matched!.Artist != original.Artist || matched.Title != original.Title ||
            matched.Album != original.Album && !string.IsNullOrWhiteSpace(matched.Album)))
            return OriginalCredits.From(original, matched, language);
        if (Suitable(original) && (language != LyricLanguage.Chinese ||
            Chinese(original.Title) && Chinese(original.Artist)))
            return OriginalCredits.From(original, original, language);

        long id = 0;
        var stable = original.StableId ?? localized?.StableId;
        if (stable?.StartsWith(AppleTrack.Prefix, StringComparison.Ordinal) == true)
            long.TryParse(stable.AsSpan(AppleTrack.Prefix.Length), out id);
        if (id > 0 || original.DurationMs > 0 && !string.IsNullOrWhiteSpace(original.Title) &&
            !string.IsNullOrWhiteSpace(original.Artist))
        {
            var found = await LocalizedAsync(original, id, cache, epoch, token, language);
            if (found != null) return OriginalCredits.From(original, found, language);
        }
        return Suitable(matched) ? OriginalCredits.From(original, matched!, language) : null;
    }
}

public sealed partial class LyricsSession
{
    // Manual searches can have cached localized metadata even when no lyrics matched.
    public OriginalCredits? CachedSearchCredits(Track song)
    {
        if (Cache.Title(song.Key)?.Song is not { } local) return null;
        return OriginalCredits.From(song, local, LyricLanguage.Chinese);
    }

    public Task<OriginalCredits?> OriginalCreditsAsync(Track song, Lyrics lyrics, CancellationToken token)
    {
        long epoch;
        lock (gate)
        {
            if (playing?.Key != song.Key || !ReferenceEquals(Current, lyrics))
                return Task.FromResult<OriginalCredits?>(null);
            epoch = Cache.Generation;
        }
        return Task.Run(() => new NetEaseProvider().CreditsAsync(song, lyrics, Cache, epoch, token), token);
    }
}
