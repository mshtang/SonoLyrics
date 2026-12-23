using System.Net.Http.Json;
using SonoLyrics;

public sealed class OriginalCreditsTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    public void Dispose() => folder.Delete(true);

    [Theory]
    [InlineData("春夏秋冬春夏秋冬春", "Other")]
    [InlineData("春夏秋冬春\n夏秋冬春夏 hello my world", "Chinese")]
    [InlineData("春夏秋冬春夏秋冬春夏\n가나다라마바사아자차", "Korean")]
    [InlineData("가나다라마바사아자차 あいうえおカキクケコ", "Japanese")]
    [InlineData("ｱｲｳｴｵｱｲｳｴｵ", "Japanese")]
    [InlineData("作词：一二三四五六七八九十\n[00:02.30] 編曲 : あいうえおあいうえお\nProduced by 가나다라마바사아자차\nGood morning", "Other")]
    [InlineData("Hello, bonjour, guten Morgen!", "Other")]
    public void ClassifiesOriginalText(string text, string expected)
    {
        Assert.Equal(expected, OriginalCredits.Detect(new(Status.Plain, Text: text)).ToString());
        var lines = text.Split('\n').Select((s, i) => new Line(i, s, "あいうえおあいうえお")).ToArray();
        Assert.Equal(expected, OriginalCredits.Detect(new(Status.Synced, Lines: lines)).ToString());
    }

    private sealed class Stub(Func<Uri, object> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(response(request.RequestUri!)) });
    }

    [Fact]
    public async Task ReusesMatchWithoutChangingPlaybackOrRequestingTranslations()
    {
        using var client = new HttpClient(new Stub(_ => throw new InvalidOperationException()));
        var provider = new NetEaseProvider(client);
        var cache = new LyricsCache(folder.FullName);
        Track song = new("The Key", "JJ Lin", "From M.E. To Myself", 207000);
        Lyrics lyrics = new(Status.Synced, Lines: [new(0, "一二三四五六七八九十")])
            { Recording = new("關鍵詞", "林俊傑", "和自己對話", 210266) };
        var value = await provider.CreditsAsync(song, lyrics, cache, 0, default);
        Assert.Equal(new OriginalCredits("关键词", "林俊杰", "和自己对话"), value);
        Assert.Equal("The Key", song.Title);
        Assert.Null(await provider.CreditsAsync(song, new(Status.Plain, Text: "English only"), cache, 0, default));
        Assert.Null(await provider.CreditsAsync(song, new(Status.Instrumental), cache, 0, default));
    }

    [Theory]
    [InlineData("jp", "あいうえおあいうえお", "Lemon", "米津玄師", "夢", "applemusic:42")]
    [InlineData("kr", "가나다라마바사아자차", "봄날", "방탄소년단", "봄", null)]
    public async Task QueriesNativeRegionOnceAndKeepsSpelling(string region, string text, string title,
        string artist, string album, string? id)
    {
        int calls = 0;
        using var client = new HttpClient(new Stub(uri =>
        {
            calls++;
            Assert.Equal(id == null ? "/search" : "/lookup", uri.AbsolutePath);
            Assert.EndsWith("&country=" + region, uri.Query);
            return new { results = new[] { new { trackId = 42, trackName = title, artistName = artist,
                collectionName = album, trackTimeMillis = 200700 } } };
        }));
        var provider = new NetEaseProvider(client);
        Track song = new("Song", "Artist", "Album", 200000, id);
        for (int i = 0; i < 2; i++)
        {
            var cache = new LyricsCache(folder.FullName);
            var value = await provider.CreditsAsync(song, new(Status.Plain, Text: text), cache, 0, default);
            Assert.Equal(new OriginalCredits(title, artist, album), value);
            Assert.Null(cache.Title(song.Key));
        }
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task DisplayLookupRejectsWrongRecordingAndFallsThroughRegions()
    {
        List<string> regions = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            var region = uri.Query.Split('=').Last();
            regions.Add(region);
            return new { results = new[] { new { trackId = region == "cn" ? 9 : 42, trackName = "關鍵詞",
                artistName = "林俊傑", trackTimeMillis = region == "hk" ? 230000 : 207800 } } };
        }));
        var provider = new NetEaseProvider(client);
        Track song = new("The Key", "JJ Lin", "Album", 207000, "applemusic:42");
        var value = await provider.CreditsAsync(song, new(Status.Plain, Text: "一二三四五六七八九十"),
            new(folder.FullName), 0, default);
        Assert.Equal(new OriginalCredits("关键词", "林俊杰", "Album"), value);
        Assert.Equal(["cn", "hk", "tw"], regions);
    }
}
