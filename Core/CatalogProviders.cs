using Lyricify.Lyrics.Helpers;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web;
using Lyricify.Lyrics.Searchers;
using AppleApi = Lyricify.Lyrics.Providers.Web.AppleMusic.Api;
using NeteaseApi = Lyricify.Lyrics.Providers.Web.Netease.Api;

namespace SonoLyrics;

public enum Source { AppleMusic, NetEase, LrcLib }

public record SourceSettings(bool Apple = false, bool NetEase = true, Source First = Source.AppleMusic)
{
    public IProvider[] Create(string? mediaUserToken, string? songRegion = null)
    {
        List<(Source Id, IProvider Provider)> enabled = [];
        if (Apple && AppleMusicProvider.ValidToken(mediaUserToken))
            enabled.Add((Source.AppleMusic, new AppleMusicProvider(mediaUserToken!)));
        if (NetEase) enabled.Add((Source.NetEase, new NetEaseProvider(songRegion: songRegion)));
        enabled.Add((Source.LrcLib, new LrcLib()));
        return enabled.OrderByDescending(x => x.Id == First).Select(x => x.Provider).ToArray();
    }
}

// Lyricify 0.2.1 uses one shared transport and exposes no per-request cancellation parameter.
internal sealed class ProviderTransport(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    internal static readonly AsyncLocal<CancellationToken> RequestToken = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri is not { Scheme: "https", Host: "amp-api.music.apple.com", IsDefaultPort: true })
        {
            request.Headers.Remove("media-user-token");
            request.Headers.Remove("Music-User-Token");
            request.Headers.Authorization = null;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, RequestToken.Value);
        return await base.SendAsync(request, linked.Token);
    }
}

public abstract class CatalogProvider : SearchProvider
{
    public override bool CacheAllowed => true;
    static CatalogProvider()
    {
        BaseApi.HttpClient = new(new ProviderTransport(new HttpClientHandler
            { AllowAutoRedirect = false, UseCookies = false }));
    }

    protected static async Task<T> Call<T>(Func<Task<T>> action, CancellationToken token)
    {
        var previous = ProviderTransport.RequestToken.Value;
        ProviderTransport.RequestToken.Value = token;
        try
        {
            token.ThrowIfCancellationRequested();
            return await action();
        }
        finally { ProviderTransport.RequestToken.Value = previous; }
    }

    protected Candidate Result(string id, ISearchResult hit, Func<CancellationToken, Task<Lyrics>> load) =>
        new(Name, id, new Track(hit.Title, string.Join(", ", hit.Artists), hit.Album ?? "", hit.DurationMs), load);
    internal static Syllable[]? Timings(ILineInfo line)
    {
        if (line is not SyllableLineInfo { Syllables: { Count: > 1 } parts }) return null;
        List<Syllable> result = [];
        int offset = 0;
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part.Text)) continue;
            int start = part.StartTime;
            if (start < line.StartTime ||
                result.Count > 0 && start < result[^1].StartMs) return null;
            int index = line.Text.IndexOf(part.Text, offset, StringComparison.Ordinal);
            if (index < 0) return null;
            result.Add(new(start, index, part.Text.Length));
            offset = index + part.Text.Length;
        }
        return result.Count > 1 && result[^1].StartMs > result[0].StartMs ? result.ToArray() : null;
    }

    internal Lyrics Parse(string? raw, LyricsRawTypes format, string? translation = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new(Status.Missing, Name);
        const string match = "Catalog selection";
        var parsed = ParseHelper.ParseLyrics(raw, format)?.Lines;
        var translated = new Dictionary<int, string>();
        if (!string.IsNullOrWhiteSpace(translation))
        {
            foreach (var line in ParseHelper.ParseLyrics(translation, LyricsRawTypes.Lrc)?.Lines ?? [])
                if (line.StartTime is int start && !string.IsNullOrWhiteSpace(line.Text))
                    translated.TryAdd(start, line.Text);
        }
        var lines = parsed?.Where(l => l.StartTime is >= 0 and < int.MaxValue && !string.IsNullOrWhiteSpace(l.Text))
            .OrderBy(l => l.StartTime).Select(l =>
            {
                var ms = l.StartTime!.Value;
                var text = (l as IFullLineInfo)?.ChineseTranslation ?? translated.GetValueOrDefault(ms);
                return new Line(ms, l.Text, text == l.Text ? null : text, Timings(l), l.EndTime);
            }).ToArray();
        if (lines?.Length > 0)
        {
            var synced = new Lyrics(Status.Synced, Name, lines, Match: match);
            return OriginalCredits.NonLyricStatus(synced) is { } nonLyric ? new(nonLyric, Name) : synced;
        }
        var plain = format == LyricsRawTypes.Ttml
            ? string.Join("\n", parsed?.Select(l => l.Text) ?? []) : raw.Trim();
        if (string.IsNullOrWhiteSpace(plain)) return new(Status.Missing, Name);
        var plainLyrics = new Lyrics(Status.Plain, Name, Text: plain, Match: match);
        return OriginalCredits.NonLyricStatus(plainLyrics) is { } plainNonLyric ? new(plainNonLyric, Name) : plainLyrics;
    }
}

public sealed partial class NetEaseProvider : CatalogProvider
{
    public override string Name => "网易云音乐";

    public override async Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
    {
        var simplified = Matcher.Simplify(query);
        Requests.Count("netease.search");
        LookupLog.RecordNetEaseQuery(simplified, $"Lyricify:NeteaseSearcher?s={Uri.EscapeDataString(simplified)}");
        var hits = await Call(() => new NeteaseSearcher().SearchForResults(simplified), token);
        token.ThrowIfCancellationRequested();
        if (hits == null) throw new HttpRequestException();
        return hits.OfType<NeteaseSearchResult>().Select(hit =>
            Result(hit.Id, hit, ct => LoadAsync(hit.Id, ct))).ToArray();
    }

    internal override Task<Lyrics> ReloadAsync(string id, Track song, CancellationToken token) => LoadAsync(id, token);

    private async Task<Lyrics> LoadAsync(string id, CancellationToken token)
    {
        Requests.Count("netease.lyric");
        var result = await Call(() => new NeteaseApi().GetLyric(id), token);
        if (result == null)
        {
            LookupLog.Step("netease-lyric-response", new { id, nullResponse = true });
            return new(Status.Unavailable, Name);
        }
        bool hasLrc = !string.IsNullOrWhiteSpace(result.Lrc?.Lyric);
        if (result.Code != 200 || result.Nolyric || result.Uncollected || !hasLrc)
            LookupLog.Step("netease-lyric-response", new { id, code = result.Code, nolyric = result.Nolyric, uncollected = result.Uncollected, hasLrc });
        if (result.Code != 200) return new(Status.Unavailable, Name);
        if (result.Nolyric) return new(Status.Instrumental, Name);
        if (result.Uncollected) return new(Status.Missing, Name);
        return Parse(result.Lrc?.Lyric, LyricsRawTypes.Lrc, result.Tlyric?.Lyric);
    }
}

public sealed class AppleMusicProvider(string mediaUserToken) : CatalogProvider
{
    // Storefront and authentication state are process-wide in the helper.
    private static readonly SemaphoreSlim Serial = new(1);
    public override string Name => "Apple Music";
    public static bool ValidToken(string? value) =>
        value is { Length: > 0 and <= 8192 } && value.All(c => c is >= '!' and <= '~');

    private async Task<T> WithApi<T>(Func<AppleApi, Task<T>> action, CancellationToken token)
    {
        if (!ValidToken(mediaUserToken)) throw new InvalidOperationException();
        await Serial.WaitAsync(token);
        try
        {
            var api = new AppleApi();
            api.SetMediaUserToken(mediaUserToken);
            return await Call(() => action(api), token);
        }
        finally { Serial.Release(); }
    }

    public override async Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
    {
        Requests.Count("apple.search");
        var results = await WithApi(api => api.Search(query, 20), token);
        if (results?.Results == null) throw new HttpRequestException();
        return (results.Results.Songs?.Data ?? []).Select(x => new AppleMusicSearchResult(x))
            .Select(hit => Result(hit.Id, hit, ct => LoadAsync(hit.Id, ct))).ToArray();
    }

    internal override Task<Lyrics> ReloadAsync(string id, Track song, CancellationToken token) => LoadAsync(id, token);

    private async Task<Lyrics> LoadAsync(string id, CancellationToken token)
    {
        Requests.Count("apple.lyric");
        var lyrics = await WithApi(api => api.GetLyrics(id), token);
        if (lyrics == null) return new(Status.Unavailable, Name);
        var relationships = lyrics.Data?.FirstOrDefault()?.Relationships;
        var attr = relationships?.Lyrics?.Data?.FirstOrDefault()?.Attributes;
        var timed = relationships?.SyllableLyrics?.Data?.FirstOrDefault()?.Attributes?.Ttml;
        if (!string.IsNullOrWhiteSpace(timed))
        {
            var rich = Parse(timed, LyricsRawTypes.Ttml);
            if (rich.Status == Status.Synced || lyrics.Ttml == null && attr == null) return rich;
        }
        return Parse(lyrics.Ttml ?? attr?.Ttml ?? attr?.TtmlLocalizations, LyricsRawTypes.Ttml);
    }
}
