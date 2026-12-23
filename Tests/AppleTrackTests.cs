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
    public async Task LookupFailureFallsBackToOriginalEmptyTitle()
    {
        using var client = new HttpClient(new Stub(_ => new(HttpStatusCode.ServiceUnavailable)));
        var hits = await new NetEaseProvider(client).RankedAsync(new("", "", "", null, "applemusic:123"), default);
        Assert.Empty(hits);
    }
}
