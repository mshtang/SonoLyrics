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
    public async Task RescoresOriginalHitsBeforeLocalizedSearchAndRejectsBackingTrack()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            Track source = new("爱不单行", "Ye Xuanqing", "爱不单行 - Single", 237000);
            Track localized = source with { Artist = "叶炫清" };
            var cache = new LyricsCache(folder.FullName);
            cache.SaveMiss(NetEaseProvider.QueryKey(source).Replace("query:5:", "query:4:"), 12, 0);
            cache.SaveMiss(NetEaseProvider.QueryKey(localized), 12, 0);
            List<string> requests = [];
            using var client = new HttpClient(new Stub(uri =>
            {
                if (uri.Host == "itunes.apple.com")
                {
                    requests.Add("itunes");
                    return new() { Content = JsonContent.Create(new { results = new[] {
                        new { trackId = 1873260709, trackName = "愛不單行", artistName = "葉炫清",
                            collectionName = "愛不單行 - Single", trackTimeMillis = 237656 }
                    } }) };
                }
                requests.Add(Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]));
                var songs = new[] { "爱不单行 (伴奏)", "爱不单行" }.Select((name, i) =>
                    new { id = 1990676894 - i, name, artists = new[] { new { name = "叶炫清" } },
                        album = new { name = "爱不单行" }, duration = 237656 });
                return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
            }));
            var provider = new NetEaseProvider(client);
            for (int i = 0; i < 2; i++)
            {
                var hit = Assert.Single(await provider.RankCachedAsync(source, cache, 0, default));
                Assert.Equal("1990676893", hit.Id);
                Assert.Equal(100, hit.Score);
            }
            Assert.Equal(["爱不单行 Ye Xuanqing", "itunes", "爱不单行 Ye Xuanqing"], requests);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task SingleAlbumDoesNotRepeatTitleOrExpandSpellingVariants()
    {
        List<string> requests = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            var query = Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]);
            requests.Add(query);
            var songs = new[] { "想象", "想像 (Live)" }
                .Select((name, i) => new { id = i + 1, name, artists = new[] { new { name = "歌手" } }, duration = 180000 });
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client).RankedAsync(new("想像", "歌手", "想像 - Single", 180000), default);
        Assert.Empty(hits);
        Assert.Equal(["想像 歌手", "想像"], requests);
    }

    [Fact]
    public async Task MissingIdUsesAlbumAndReusesSimplifiedSearchMetadata()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            Track source = new("全世界失眠", "Eason Chan", "反正是我 (國)", 249000);
            List<string> requests = [];
            using var client = new HttpClient(new Stub(uri =>
            {
                if (uri.Host == "itunes.apple.com")
                {
                    Assert.Equal("/search", uri.AbsolutePath);
                    Assert.Contains("term=全世界失眠 Eason Chan&", Uri.UnescapeDataString(uri.Query));
                    requests.Add(uri.Query.Split('=').Last());
                    return new() { Content = JsonContent.Create(new { results = new[] {
                        new { trackId = 542922106, trackName = "全世界失眠", artistName = "陳奕迅", collectionName = "你的陳奕迅國語精選", trackTimeMillis = 249200 },
                        new { trackId = 542592490, trackName = "全世界失眠", artistName = "陳奕迅", collectionName = "反正是我 (國)", trackTimeMillis = 249200 }
                    } }) };
                }
                requests.Add(Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]));
                var songs = new[] {
                    new { id = 65381, name = "全世界失眠", artists = new[] { new { name = "陈奕迅" } }, album = new { name = "你的陈奕迅 国语精选" }, duration = 249000 },
                    new { id = 67381, name = "全世界失眠", artists = new[] { new { name = "陈奕迅" } }, album = new { name = "反正是我" }, duration = 250626 }
                };
                return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
            }));
            for (int i = 0; i < 2; i++)
            {
                var cache = new LyricsCache(folder.FullName);
                var hits = await new NetEaseProvider(client, songRegion: "hk").RankCachedAsync(source, cache, 0, default);
                Assert.Equal("67381", hits[0].Id);
                Assert.True(hits[0].Score - hits[1].Score > Matcher.CloseGap);
                Assert.Equal("applemusic:542592490", cache.Title(source.Key)?.Song.StableId);
            }
            Assert.Equal(["全世界失眠 Eason Chan", "hk", "全世界失眠 陈奕迅"], requests);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("The Key", "JJ Lin", "From M.E. To Myself", 207000, "關鍵詞", "林俊傑", "和自己對話", 207814, "关键词", "林俊杰", "和自己对话", 210266)]
    [InlineData("空港曲", "Song Dongye", "空港曲 - Single", 300000, "空港曲", "宋冬野", "空港曲 - Single", 300373, "空港曲", "宋冬野", "空港曲", 300288)]
    public async Task SearchFallsThroughWrongVersionsAndDurations(string title, string artist, string album, int ms,
        string localTitle, string localArtist, string localAlbum, int localMs, string name, string singer, string record, int duration)
    {
        List<string> calls = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
            {
                Assert.Equal("/search", uri.AbsolutePath);
                var country = uri.Query.Split('=').Last();
                calls.Add(country);
                var results = new[] {
                    new { trackId = 1, trackName = localTitle, artistName = localArtist, collectionName = localAlbum, trackTimeMillis = localMs }
                };
                if (country == "hk") results[0] = results[0] with { trackName = localTitle + " (Live)" };
                if (country == "tw") results[0] = results[0] with { trackTimeMillis = ms - 5233 };
                return new() { Content = JsonContent.Create(new { results }) };
            }
            var query = Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]);
            calls.Add(query);
            if (query == $"{title} {artist}")
                return new() { Content = JsonContent.Create(new { code = 200, result = new { songCount = 0 } }) };
            var songs = new[] { new { id = 42, name, artists = new[] { new { name = singer } }, album = new { name = record }, duration } };
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client, songRegion: "hk").RankedAsync(new(title, artist, album, ms), default);
        Assert.Equal("42", Assert.Single(hits).Id);
        Assert.Equal([$"{title} {artist}", "hk", "tw", "cn", $"{name} {singer}"], calls);
    }

    [Fact]
    public async Task OriginalMatchSkipsAppleSearch()
    {
        int calls = 0;
        using var client = new HttpClient(new Stub(uri =>
        {
            calls++;
            Assert.Equal("music.163.com", uri.Host);
            var songs = new[] { new { id = 1, name = "Yellow", artists = new[] { new { name = "Coldplay" } }, duration = 266000 } };
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client).RankedAsync(new("Yellow", "Coldplay", "Parachutes", 266000), default);
        Assert.Single(hits);
        Assert.Equal(1, calls);
    }

    private sealed class Backup : IProvider
    {
        public string Name => "LRCLIB";
        public bool CacheAllowed => false;
        public Task<Lyrics> FindAsync(Track track, CancellationToken token) =>
            Task.FromResult(new Lyrics(Status.Plain, Name, Text: track.Title));
    }

    [Fact]
    public async Task AmbiguousTranslationsFallBackAndCacheOnlyDefinitiveMisses()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            List<string> calls = [];
            using var client = new HttpClient(new Stub(uri =>
            {
                if (uri.Host == "music.163.com")
                {
                    calls.Add("net");
                    return new() { Content = JsonContent.Create(new { code = 200, result = new { songCount = 0 } }) };
                }
                var country = uri.Query.Split('=').Last();
                calls.Add(country);
                if (country == "tw") return new(HttpStatusCode.ServiceUnavailable);
                var results = new[] {
                    new { trackId = 1, trackName = "甲", artistName = "乙", trackTimeMillis = 200001 },
                    new { trackId = 2, trackName = "丙", artistName = "丁", trackTimeMillis = 200002 }
                };
                return new() { Content = JsonContent.Create(new { results }) };
            }));
            for (int i = 0; i < 2; i++)
            {
                var session = new LyricsSession([new NetEaseProvider(client, songRegion: "hk"), new Backup()], folder.FullName);
                await session.ChangeAsync(new("River", "Test", "", 200000));
                Assert.Equal("LRCLIB", session.Current?.Source);
                Assert.Equal("River", session.Current?.Text);
            }
            Assert.Equal(["net", "hk", "tw", "cn", "net", "tw"], calls);
        }
        finally { folder.Delete(true); }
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
    public async Task LocalizedLiveFallbackSkipsOldMissAndRejectsSameLengthBackingTrack()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new LyricsCache(folder.FullName);
            Track source = new("都挺好 (Live)", "Sean Tang", "这!就是原创 第九期 (Live)", 279000, "applemusic:1681570090");
            Track local = source with { Artist = "唐汉霄", StableId = null };
            cache.SaveTitle(source.Key, new("cn", local), 0);
            cache.SaveMiss(NetEaseProvider.QueryKey(local).Replace("query:5:", "query:4:"), 12, 0);
            List<string> queries = [];
            using var client = new HttpClient(new Stub(uri =>
            {
                var query = Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]);
                queries.Add(query);
                var songs = new[] { "都挺好 (Live伴奏)", "都挺好 (Live)" }
                    .Take(query == "都挺好" ? 2 : 1)
                    .Select((name,i) => new { id = i == 1 ? 1363561488 : 1363553990, name,
                        artists = new[] { new { name = local.Artist } }, album = new { name = "这！就是原创 第九期" }, duration = 279879 });
                return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
            }));
            var hit = Assert.Single(await new NetEaseProvider(client).RankCachedAsync(source, cache, 0, default));
            Assert.Equal("1363561488", hit.Id);
            Assert.Equal(98, hit.Score);
            Assert.Equal(["都挺好 唐汉霄", "都挺好"], queries);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task AlbumFallbackBroadensOnlyTheQuery()
    {
        List<string> queries = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            var query = Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]);
            queries.Add(query);
            var songs = new[] { "都挺好", "都挺好 (Live)" }.Take(query == "都挺好 这！就是原创 第九期" ? 2 : 1)
                .Select((name,i) => new { id = i + 1, name, artists = new[] { new { name = "唐汉霄" } }, duration = 279879 });
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client).RankedAsync(
            new("都挺好 (Live)", "唐汉霄", "这！就是原创 第九期 (Live)", 279000, "applemusic:123"), default);
        Assert.Equal("2", Assert.Single(hits).Id);
        Assert.Equal(["都挺好 唐汉霄", "都挺好", "都挺好 这！就是原创 第九期"], queries);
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
            Assert.Equal(["search", "cn", "hk", "tw", "search", "hk"], requests);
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

    [Fact]
    public async Task ConfiguredRegionSearchReusesChineseResultWithoutExtraLookups()
    {
        List<string> calls = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
            {
                var country = uri.Query.Split('=').Last();
                calls.Add($"{uri.AbsolutePath}:{country}");
                return new() { Content = JsonContent.Create(new { results = new[] {
                    new { trackId = 1775367105, trackName = "說實話", artistName = "戴佩妮",
                        collectionName = "雙生火焰", trackTimeMillis = 270520 }
                } }) };
            }
            calls.Add(Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]));
            var songs = uri.Query.Contains("To%20Be")
                ? Array.Empty<object>()
                : new object[] {
                    new { id = 2634521820, name = "说实话 To Be Honest", artists = new[] { new { name = "戴佩妮" } },
                        album = new { name = "双生火焰 TWIN FLAME" }, duration = 270520 }
                };
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client, songRegion: "DE").RankedAsync(
            new("To Be Honest", "Penny Tai", "TWIN FLAME", 270000), default);
        Assert.Equal("2634521820", Assert.Single(hits).Id);
        Assert.Equal(["To Be Honest Penny Tai", "/search:de", "说实话 戴佩妮"], calls);
    }

    [Fact]
    public async Task ConfiguredRegionResolvesIdThenLooksUpLocalizedStorefront()
    {
        List<string> calls = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
            {
                var country = uri.Query.Split('=').Last();
                calls.Add($"{uri.AbsolutePath}:{country}");
                var isDe = country == "de";
                var results = country is "de" or "hk"
                    ? new[] { new { trackId = 1721459355, trackName = isDe ? "Secret Sign" : "暗號",
                        artistName = isDe ? "Jay Chou" : "周杰倫", collectionName = isDe ? "The Eight Dimensions" : "八度空間",
                        trackTimeMillis = 269760 } }
                    : [];
                return new() { Content = JsonContent.Create(new { results }) };
            }
            calls.Add(Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]));
            var songs = uri.Query.Contains("Secret")
                ? Array.Empty<object>()
                : new object[] {
                    new { id = 186047, name = "暗号", artists = new[] { new { name = "周杰伦" } },
                        album = new { name = "八度空间" }, duration = 269760 }
                };
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client, songRegion: "DE").RankedAsync(
            new("Secret Sign", "Jay Chou", "The Eight Dimensions", 269000), default);
        Assert.Equal("186047", Assert.Single(hits).Id);
        Assert.Equal(["Secret Sign Jay Chou", "/search:de", "/lookup:cn", "/lookup:hk", "暗号 周杰伦"], calls);
    }

    [Fact]
    public async Task MixedScriptDuetStillLooksUpItunes()
    {
        List<string> calls = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
            {
                calls.Add(uri.PathAndQuery);
                return new() { Content = JsonContent.Create(new { results = new[] {
                    new { trackId = 1804466791, trackName = "我就這樣愛他", artistName = "舒雅頌 & 黃清元",
                        collectionName = "誓言,美酒加咖啡", trackTimeMillis = 150465 }
                } }) };
            }
            calls.Add(Uri.UnescapeDataString(uri.Query.Split('&')[0][3..]));
            var songs = new[] {
                new { id = 1845450027, name = "我就這樣愛他", artists = new[] { new { name = "舒雅颂" } },
                    album = new { name = "誓言，美酒加咖啡" }, duration = 150464 }
            };
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var hits = await new NetEaseProvider(client, songRegion: "DE").RankedAsync(
            new("我就這樣愛他", "Shu Ya Song & 黃清元", "誓言,美酒加咖啡", 150000, "applemusic:1804466791"), default);
        Assert.Equal("1845450027", Assert.Single(hits).Id);
        Assert.Equal(["/lookup?id=1804466791&country=cn", "我就这样爱他 舒雅颂 & 黄清元"], calls);
    }
}
