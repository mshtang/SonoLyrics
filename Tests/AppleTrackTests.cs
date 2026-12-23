using SonoLyrics;
using System.Net;
using System.Net.Http.Json;

public class AppleTrackTests
{
    [Theory]
    [InlineData("x-sonos-http:song%3a1707509162.mp4?sid=204&sn=9", "applemusic:1707509162")]
    [InlineData("x-sonosapi-hls-static:song%3A1738418148?flags=0&sid=204", "applemusic:1738418148")]
    [InlineData("x-sonos-http:song:123?sid=2040", null)]
    [InlineData("x-sonos-http:album%3a123?sid=204", null)]
    [InlineData("https://example.com/song:123?sid=204", null)]
    [InlineData(null, null)]
    public void Parse(string? uri, string? expected) => Assert.Equal(expected, AppleTrack.StableId(uri));

    private sealed class Stub(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(respond(request.RequestUri!));
    }

    [Fact]
    public async Task ArtworkMatchesLibraryCompilationsAndRejectsOtherServices()
    {
        int calls = 0;
        using var client = new HttpClient(new Stub(uri =>
        {
            calls++;
            Assert.Contains("term=Soundtrack&", uri.Query);
            return new() { Content = JsonContent.Create(new { results = new[] {
                new { artistName = "Various Artists", collectionName = "Soundtrack - EP",
                    artworkUrl100 = "https://is1-ssl.mzstatic.com/image/100x100bb.jpg" }
            } }) };
        }));
        var track = new Track("Title", "Singer", "Soundtrack - EP", 100000);
        Assert.Null(await AppleArtwork.FindAsync(client, track, new("http://speaker/getaa?u=a%3Fsid%3D2040"), default));
        var cover = await AppleArtwork.FindAsync(client, track, new("http://speaker/getaa?u=a%3Fsid%3D204"), default);
        Assert.Equal("https://is1-ssl.mzstatic.com/image/1200x1200bb.jpg", cover?.AbsoluteUri);
        Assert.Equal(1, calls);
        Assert.True(AppleArtwork.Similar(new byte[36], Enumerable.Repeat((byte)4, 36).ToArray()));
        Assert.False(AppleArtwork.Similar(new byte[36], Enumerable.Repeat((byte)120, 36).ToArray()));
    }

    [Fact]
    public async Task UsesLocalizedTitleForBothSearchAndRanking()
    {
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
            {
                Assert.Equal("/lookup?id=1707509162&country=cn", uri.PathAndQuery);
                return new() { Content = JsonContent.Create(new { results = new[] {
                    new { trackId = 1707509162, trackName = "真人真事 (TVBS ORIGINALS影集《有生之年》插曲)",
                        artistName = "知更", trackTimeMillis = 218182 } } }) };
            }
            Assert.Equal("music.163.com", uri.Host);
            if (uri.Query.Contains("True")) return new() { Content = JsonContent.Create(new { code = 200, result = new { songs = Array.Empty<object>() } }) };
            Assert.Contains("s=真人真事 知更&", Uri.UnescapeDataString(uri.Query));
            var songs = new[] { "真人真事", "真人真事 (Live)", "真人真事" }.Select((name, i) =>
                new { id = i + 1, name, artists = new[] { new { name = "知更" } }, duration = 218181 });
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var track = new Track("True Stroy", "John Stoniae", "", 218000, "applemusic:1707509162");
        var hits = await new NetEaseProvider(client).RankedAsync(track, default);
        Assert.Equal(new[] { "1", "3" }, hits.Select(h => h.Id));
    }

    [Fact]
    public async Task ReusesRegionalMissesButRetriesTransportFailures()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new LyricsCache(dir.FullName);
            List<string> requests = [];
            using var client = new HttpClient(new Stub(uri =>
            {
                if (uri.Host == "itunes.apple.com")
                {
                    var country = uri.Query.Split('=').Last();
                    requests.Add(country);
                    if (country == "hk") return new(HttpStatusCode.ServiceUnavailable);
                    return new() { Content = JsonContent.Create(new { results = Array.Empty<object>() }) };
                }
                requests.Add("search");
                return new() { Content = JsonContent.Create(new { code = 200, result = new { songs = Array.Empty<object>() } }) };
            }));
            var provider = new NetEaseProvider(client);
            for (int i = 0; i < 2; i++)
                await provider.RankCachedAsync(new("River", "Test", "", 200000, "applemusic:42"), cache, 0, default);
            Assert.Equal(["search", "cn", "hk", "tw", "hk"], requests);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("hk", "cn,hk")]
    [InlineData("tw", "cn,hk,tw")]
    [InlineData("", "cn,hk,tw")]
    public async Task StopsAtFirstUsableRegionAndSearchesInSimplifiedChinese(string hit, string expected)
    {
        List<string> regions = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
            {
                var country = uri.Query.Split('=').Last();
                regions.Add(country);
                if (country == hit)
                    return new() { Content = JsonContent.Create(new { results = new[] {
                        new { trackId = 123, trackName = "聽見 (《電影》主題曲)", artistName = "張學友", trackTimeMillis = 200000 }
                    } }) };
                if (country == "hk") return new(HttpStatusCode.ServiceUnavailable);
                return new() { Content = JsonContent.Create(new { results = Array.Empty<object>() }) };
            }
            Assert.Equal("music.163.com", uri.Host);
            Assert.Contains("s=听见 张学友&", Uri.UnescapeDataString(uri.Query));
            var songs = new[] { new { id = 42, name = "听见", artists = new[] { new { name = "张学友" } }, duration = 200000 } };
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client).RankedAsync(new("", "", "", null, "applemusic:123"), default);
        Assert.Equal(expected, string.Join(",", regions));
        if (hit == "") Assert.Empty(hits);
        else Assert.Equal("42", Assert.Single(hits).Id);
    }
}
