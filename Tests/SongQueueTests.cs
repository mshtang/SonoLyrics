using System.Net;
using System.Net.Http.Json;

namespace SonoLyrics.Tests;

public class SongQueueTests
{
    [Theory]
    [InlineData("x-sonosapi-radio:station", true)]
    [InlineData("x-sonosapi-stream:station", true)]
    [InlineData("x-rincon-mp3radio://station", true)]
    [InlineData("hls-radio://station", true)]
    [InlineData("X-SONOSAPI-HLS:station", true)]
    [InlineData("x-sonosapi-hls-static:song", false)]
    [InlineData("x-rincon-queue:room#0", false)]
    [InlineData("x-rincon-stream:room", false)]
    [InlineData(null, false)]
    public void DetectRadioSource(string? uri, bool radio) =>
        Assert.Equal(radio, SonosSource.ClassifySource(uri, "room") == PlaybackSource.Radio);

    private class Catalog : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Assert.Equal("itunes.apple.com", uri.Host);
            Assert.Contains("country=DE&term=%E6%B5%B7%20%26%20A", uri.Query);
            Assert.Contains("entity=song&limit=20", uri.Query);
            var results = Enumerable.Range(1, 25).Select(i => new CatalogSong(i, "Title", "Artist", null, null))
                .Prepend(new(1, "Duplicate", "Artist", null, null))
                .Prepend(new(100, "Video", "Artist", null, null, "music-video"))
                .Prepend(new(101, "Unavailable", "Artist", null, null, IsStreamable: false));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { results }) });
        }
    }

    [Fact]
    public async Task SearchEscapesQueryFiltersAndCapsInOrder()
    {
        using var client = new HttpClient(new Catalog());
        Assert.Empty(await SongSearch.SearchAsync("  ", "DE", default, client));
        var songs = await SongSearch.SearchAsync(" 海 & A ", "DE", default, client);
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), songs.Select(s => s.TrackId));
    }

    [Theory]
    [InlineData(QueueAction.Now, 5, 6, true)]
    [InlineData(QueueAction.Next, 5, 6, true)]
    [InlineData(QueueAction.Next, 0, 1, true)]
    [InlineData(QueueAction.Last, 5, 0, false)]
    public void QueuePlacement(QueueAction action, uint current, uint index, bool next) =>
        Assert.Equal((index, next), AppleQueue.Placement(action, current));

    [Fact]
    public void MatchesAccountAndEscapesMetadata()
    {
        const string favorites = """
            <DIDL-Lite><item><res>x-sonos-http:album?sid=204&amp;sn=17</res>
            <resMD>&lt;DIDL-Lite&gt;&lt;item&gt;&lt;desc&gt;SA_RINCON52231_example&lt;/desc&gt;&lt;/item&gt;&lt;/DIDL-Lite&gt;</resMD>
            </item></DIDL-Lite>
            """;
        var account = Assert.Single(AppleQueue.Accounts(favorites));
        var entry = AppleQueue.Entry(new(42, "A < B", "C & D", "Album", 100), account.Serial, account.Descriptor);
        Assert.Equal("applemusic:42", AppleTrack.StableId(entry.Uri));
        Assert.Equal("17", AppleQueue.Serial(entry.Uri));
        var item = Assert.Single(AppleQueue.Items(entry.Metadata));
        Assert.Equal("C & D", AppleQueue.Field(item, "creator"));
        Assert.Equal("A < B", AppleQueue.Field(item, "title"));
        Assert.Equal("SA_RINCON52231_example", AppleQueue.Field(item, "desc"));
        Assert.Null(AppleQueue.Serial("x-sonos-http:song?sid=2040&sn=1"));
        Assert.Null(AppleQueue.Serial("x-sonos-http:song?sid=204&sn=bad"));
    }
}
