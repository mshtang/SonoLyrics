using Lyricify.Lyrics.Models;
using SonoLyrics;

public class ProviderTests
{
    static readonly Track Song = new("River", "Test", "Water", 210000);

    [Fact]
    public async Task InstrumentalIsDistinctFromMissingButDoesNotBlockLyrics()
    {
        var music = new Stub(_ => Task.FromResult(new Lyrics(Status.Instrumental)));
        var miss = new Stub(_ => Task.FromResult(new Lyrics(Status.Missing)));
        var text = new Stub(_ => Task.FromResult(new Lyrics(Status.Plain, Text: "River")));
        var session = new LyricsSession([miss, music], ".");
        await session.ChangeAsync(Song);
        Assert.Equal(Status.Instrumental, session.Current?.Status);
        session.SetSources([music, text]);
        await session.ChangeAsync(Song);
        Assert.Equal(Status.Plain, session.Current?.Status);
    }

    [Fact]
    public void RegistrationRespectsOptInAndPriority()
    {
        Assert.Equal(["网易云音乐", "LRCLIB"], new SourceSettings().Create(null).Select(p => p.Name));
        var settings = new SourceSettings(true, true, Source.LrcLib);
        Assert.Equal(["LRCLIB", "Apple Music", "网易云音乐"], settings.Create("fixture").Select(p => p.Name));
        Assert.DoesNotContain(settings.Create(null), p => p is AppleMusicProvider);
        Assert.DoesNotContain(settings.Create("bad\r\nvalue"), p => p is AppleMusicProvider);
        Assert.IsType<LrcLib>(Assert.Single(new SourceSettings(false, false).Create("ignored")));
    }

    [Fact]
    public async Task ReconfigurationRestartsTheCurrentTrackAndIgnoresOldResults()
    {
        var old = new TaskCompletionSource<Lyrics>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new LyricsSession([new Stub(t => { started.SetResult(); return old.Task; })], ".");
        var path = Path.GetTempFileName();
        try
        {
            var service = new Playback(new StaticSource(), path, session);
            service.Select("a");
            await service.PollAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var prior = service.PendingLyrics;
            service.ConfigureSources([
                new Stub(_ => Task.FromResult(new Lyrics(Status.Missing))),
                new Stub(t => Task.FromResult(new Lyrics(Status.Plain, "new", Text: t.Title)))]);
            await service.PendingLyrics;
            old.SetResult(new(Status.Plain, "old", Text: "obsolete"));
            await prior;
            Assert.Equal("new", session.Current?.Source);
            Assert.Equal(Song.Title, session.Current?.Text);
        }
        finally { File.Delete(path); }
    }

    private sealed class Stub(Func<Track, Task<Lyrics>> lookup) : IProvider
    {
        public string Name => "fixture";
        public Task<Lyrics> FindAsync(Track track, CancellationToken token) => lookup(track);
    }

    private sealed class StaticSource : IPlaybackSource
    {
        public Task<Room[]> DiscoverAsync(CancellationToken token) => Task.FromResult<Room[]>([new("a", "a", "a")]);
        public Task<Snapshot> ReadAsync(Room room, CancellationToken token) =>
            Task.FromResult(new Snapshot(room, Song, Transport.Playing, 0, 0));
    }

    [Fact]
    public void CatalogRequiresConsistentVersions()
    {
        var hit = Song with { DurationMs = 211000 };
        Assert.True(Matcher.Score(Song, hit) > 0);
        Assert.Equal(0, Matcher.Score(Song with { Title = "River (Live)" }, hit));
        Assert.Equal(0, Matcher.Score(Song with { Artist = "Other" }, hit));
        Assert.Equal(0, Matcher.Score(Song with { DurationMs = 180000 }, hit));
    }

    [Fact]
    public void AppleTtmlKeepsWordTimingAtLineLevel()
    {
        const string ttml = """
            <tt xmlns="http://www.w3.org/ns/ttml" xml:lang="en">
              <body><div>
                <p begin="00:00:01.200" end="00:00:05.000"><span begin="00:00:01.200" end="00:00:02.000">Small</span> <span begin="00:00:02.000" end="00:00:05.000">river</span></p>
                <p begin="00:00:06.000" end="00:00:08.000">Wide sea</p>
              </div></body>
            </tt>
            """;
        var lyrics = new AppleMusicProvider("fixture").Parse(ttml, LyricsRawTypes.Ttml);
        Assert.Equal(Status.Synced, lyrics.Status);
        Assert.Equal(2, lyrics.Lines!.Length);
        Assert.Equal(1200, lyrics.Lines[0].StartMs);
        Assert.Contains("river", lyrics.Lines[0].Text);
        var parts = lyrics.Lines[0].Syllables!;
        Assert.NotNull(parts);
        Assert.Equal([1200, 2000], parts.Select(p => p.StartMs));
        Assert.Equal("river", lyrics.Lines[0].Text.Substring(parts[1].Offset, parts[1].Length));
        Assert.Null(lyrics.Lines[1].Syllables);
    }

    [Fact]
    public void NetEaseAlignsByTimeNotByIndex()
    {
        var provider = new NetEaseProvider();
        var lyrics = provider.Parse("[00:01.00]River\n[00:02.00]Sea", LyricsRawTypes.Lrc,
            "[00:02.00]大海");
        Assert.Null(lyrics.Lines![0].Translation);
        Assert.Equal("大海", lyrics.Lines[1].Translation);
        Assert.Equal(Status.Missing, provider.Parse(null, LyricsRawTypes.Lrc).Status);
    }

    sealed class Capture : HttpMessageHandler
    {
        public bool HadToken;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            HadToken = request.Headers.Contains("media-user-token");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    [Theory]
    [InlineData("https://amp-api.music.apple.com/v1/me/storefront", true)]
    [InlineData("https://music.apple.com/us/browse", false)]
    [InlineData("https://music.163.com/", false)]
    [InlineData("http://amp-api.music.apple.com/", false)]
    public async Task TokenConfinedToAppleApi(string url, bool expected)
    {
        var capture = new Capture();
        using var client = new HttpClient(new ProviderTransport(capture));
        client.DefaultRequestHeaders.Add("media-user-token", "fixture");
        using var response = await client.GetAsync(url);
        Assert.Equal(expected, capture.HadToken);
    }
}
