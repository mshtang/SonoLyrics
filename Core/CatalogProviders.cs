using Lyricify.Lyrics.Helpers;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;
using AppleApi = Lyricify.Lyrics.Providers.Web.AppleMusic.Api;
using NeteaseApi = Lyricify.Lyrics.Providers.Web.Netease.Api;

namespace SonoLyrics;

public enum Source { AppleMusic, NetEase, LrcLib }

public record SourceSettings(bool Apple = false, bool NetEase = true, Source First = Source.AppleMusic)
{
    public IProvider[] Create(string? mediaUserToken)
    {
        List<(Source Id, IProvider Provider)> enabled = [];
        if (Apple && AppleMusicProvider.ValidToken(mediaUserToken))
            enabled.Add((Source.AppleMusic, new AppleMusicProvider(mediaUserToken!)));
        if (NetEase) enabled.Add((Source.NetEase, new NetEaseProvider()));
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

public abstract class CatalogProvider : IProvider
{
    static CatalogProvider()
    {
        BaseApi.HttpClient = new(new ProviderTransport(new HttpClientHandler
            { AllowAutoRedirect = false, UseCookies = false }));
    }

    public abstract string Name { get; }
    protected abstract Task<Lyrics> SearchAsync(Track track, CancellationToken token);

    public async Task<Lyrics> FindAsync(Track track, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist))
            return new(Status.Missing, Name);
        var previous = ProviderTransport.RequestToken.Value;
        ProviderTransport.RequestToken.Value = token;
        try
        {
            token.ThrowIfCancellationRequested();
            return await SearchAsync(track, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        // Do not surface exceptions containing provider request details to the UI or logs.
        catch (Exception) { return new(Status.Unavailable, Name); }
        finally { ProviderTransport.RequestToken.Value = previous; }
    }

    internal static T? Best<T>(Track track, IEnumerable<T> hits) where T : class, ISearchResult
    {
        static string Normalize(string s) => s.Trim().Replace(" & ", ", ").ToUpperInvariant();
        var meta = new TrackMetadata { Title = track.Title, Artist = track.Artist,
            Album = track.Album, DurationMs = track.DurationMs };
        return hits.Where(h => Normalize(h.Title) == Normalize(track.Title)
                && Normalize(string.Join(", ", h.Artists)) == Normalize(track.Artist)
                && (string.IsNullOrWhiteSpace(track.Album) || Normalize(h.Album) == Normalize(track.Album))
                && (track.DurationMs is not int ms || h.DurationMs is int d && Math.Abs(d - ms) <= 2500))
            .Select(h => (Hit: h, Score: CompareHelper.CompareTrack(meta, h)))
            .Where(x => x.Score >= CompareHelper.MatchType.High)
            .OrderByDescending(x => x.Score).ThenBy(x => Math.Abs((x.Hit.DurationMs - track.DurationMs) ?? 0))
            .FirstOrDefault().Hit;
    }

    internal Lyrics Parse(string? raw, LyricsRawTypes format, string? translation = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new(Status.Missing, Name);
        const string match = "Title, artist and available album/duration";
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
                return new Line(ms, l.Text, text == l.Text ? null : text);
            }).ToArray();
        if (lines?.Length > 0) return new(Status.Synced, Name, lines, Match: match);
        var plain = format == LyricsRawTypes.Ttml
            ? string.Join("\n", parsed?.Select(l => l.Text) ?? []) : raw.Trim();
        return string.IsNullOrWhiteSpace(plain) ? new(Status.Missing, Name) :
            new(Status.Plain, Name, Text: plain, Match: match);
    }
}

public sealed class NetEaseProvider : CatalogProvider
{
    public override string Name => "网易云音乐";

    protected override async Task<Lyrics> SearchAsync(Track track, CancellationToken token)
    {
        var hits = await new NeteaseSearcher().SearchForResults($"{track.Title} {track.Artist}");
        token.ThrowIfCancellationRequested();
        if (hits == null) return new(Status.Unavailable, Name);
        var hit = Best(track, hits.OfType<NeteaseSearchResult>());
        if (hit == null) return new(Status.Missing, Name);
        var result = await new NeteaseApi().GetLyric(hit.Id);
        if (result?.Code != 200) return new(Status.Unavailable, Name);
        if (result.Nolyric || result.Uncollected) return new(Status.Missing, Name);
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

    protected override async Task<Lyrics> SearchAsync(Track track, CancellationToken token)
    {
        if (!ValidToken(mediaUserToken)) return new(Status.Unavailable, Name);
        await Serial.WaitAsync(token);
        try
        {
            var api = new AppleApi();
            api.SetMediaUserToken(mediaUserToken);
            var results = await api.Search($"{track.Title} {track.Artist}", 20);
            token.ThrowIfCancellationRequested();
            if (results?.Results == null) return new(Status.Unavailable, Name);
            var hit = Best(track, (results.Results.Songs?.Data ?? []).Select(x => new AppleMusicSearchResult(x)));
            if (hit == null) return new(Status.Missing, Name);
            var lyrics = await api.GetLyrics(hit.Id);
            if (lyrics == null) return new(Status.Unavailable, Name);
            var relationships = lyrics.Data?.FirstOrDefault()?.Relationships;
            var attr = relationships?.Lyrics?.Data?.FirstOrDefault()?.Attributes
                ?? relationships?.SyllableLyrics?.Data?.FirstOrDefault()?.Attributes;
            return Parse(lyrics.Ttml ?? attr?.Ttml ?? attr?.TtmlLocalizations, LyricsRawTypes.Ttml);
        }
        finally { Serial.Release(); }
    }
}
