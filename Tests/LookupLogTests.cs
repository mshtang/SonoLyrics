using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SonoLyrics;

public sealed class LookupLogTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private string Log => Path.Combine(folder.FullName, "Logs", "lyrics-lookup.jsonl");
    public void Dispose() => folder.Delete(true);

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(handle(request));
    }

    private sealed class StubCatalog(string name, Func<Track, Lyrics> load, bool allowCache = true) : SearchProvider
    {
        public override bool CacheAllowed => allowCache;
        public override string Name => name;
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token) =>
            Task.FromResult<Candidate[]>([new(Name, "hit-1", track!, _ => Task.FromResult(load(track!)))]);
        internal override Task<Lyrics> ReloadAsync(string id, Track song, CancellationToken token) =>
            Task.FromResult(load(song));
    }

    [Fact]
    public async Task LogsAllFieldsForRegionalItunesNetEaseSearchAndCacheHit()
    {
        var track = new Track("Finland Distance", "Singing Bird", "Debut", 200000);
        using var client = new HttpClient(new Stub(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "itunes.apple.com")
            {
                if (uri.Query.Contains("country=de"))
                {
                    var results = new[] { new { trackId = 999, trackName = "Finland Distance", artistName = "Singing Bird", collectionName = "Debut", trackTimeMillis = 200000 } };
                    return new() { Content = JsonContent.Create(new { results }) };
                }
                if (uri.Query.Contains("country=cn"))
                {
                    var results = new[] { new { trackId = 999, trackName = "芬兰距离", artistName = "歌唱鸟", collectionName = "Debut", trackTimeMillis = 200000 } };
                    return new() { Content = JsonContent.Create(new { results }) };
                }
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { results = Array.Empty<object>() }) };
            }
            if (uri.Host == "music.163.com")
            {
                if (uri.Query.Contains("%E8%8A%AC%E5%85%B0%E8%B7%9D%E7%A6%BB"))
                {
                    var songs = new[] { new { id = 42, name = "芬兰距离", artists = new[] { new { name = "歌唱鸟" } }, album = new { name = "Debut" }, duration = 200000 } };
                    return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
                }
                return new() { Content = JsonContent.Create(new { code = 200, result = new { songCount = 0 } }) };
            }
            return new(HttpStatusCode.NotFound);
        }));

        var session = new LyricsSession([new NetEaseProvider(client, songRegion: "de")], folder.FullName);
        await session.ChangeAsync(track);

        var lines = File.ReadAllLines(Log);
        using var doc = JsonDocument.Parse(lines[0]);
        var root = doc.RootElement;

        // 1. Sonos metadata
        Assert.Equal("Finland Distance", root.GetProperty("sonosMetadata").GetProperty("Title").GetString());
        Assert.Equal("Singing Bird", root.GetProperty("sonosMetadata").GetProperty("Artist").GetString());

        // 2. Lyrics retrieved from cache
        Assert.False(root.GetProperty("cache").GetProperty("hit").GetBoolean());
        Assert.Equal("no-cached-match", root.GetProperty("cache").GetProperty("reason").GetString());

        // 3. Regional (de) iTunes query
        Assert.Contains("country=de", root.GetProperty("itunesRegionQuery").GetString());

        // 4. iTunes returns
        var returns = root.GetProperty("itunesReturns").EnumerateArray().ToArray();
        Assert.Contains(returns, r => r.GetProperty("country").GetString() == "de" && r.GetProperty("outcome").GetString() == "hit");
        Assert.Contains(returns, r => r.GetProperty("country").GetString() == "cn" && r.GetProperty("outcome").GetString() == "hit"
            && r.GetProperty("track").GetProperty("Title").GetString() == "芬兰距离");

        // 5. NetEase queries
        var queries = root.GetProperty("neteaseQueries").EnumerateArray().ToArray();
        Assert.True(queries.Length >= 2);
        Assert.Contains(queries, q => q.GetProperty("query").GetString()!.Contains("芬兰距离"));

        // 6. Parts used for matching
        var match = root.GetProperty("matching").EnumerateArray().Last();
        Assert.True(match.GetProperty("titleKeys").GetArrayLength() > 0);
        Assert.True(match.GetProperty("artistKeys").GetArrayLength() > 0);
        Assert.Equal(200000, match.GetProperty("durationMs").GetInt32());
        Assert.Equal("42", match.GetProperty("best").GetProperty("Id").GetString());

        // 7. Match result
        Assert.Equal("fail", root.GetProperty("matchResult").GetProperty("status").GetString());

        // 8. Network request counts
        var reqs = root.GetProperty("networkRequests");
        Assert.True(reqs.GetProperty("total").GetInt32() >= 4);
        Assert.Equal(1, reqs.GetProperty("byOperation").GetProperty("itunes.de").GetInt32());
        Assert.Equal(1, reqs.GetProperty("byOperation").GetProperty("itunes.cn").GetInt32());
        Assert.True(reqs.GetProperty("byOperation").GetProperty("netease.search").GetInt32() >= 2);
        Assert.Contains(root.GetProperty("steps").EnumerateArray(),
            s => s.GetProperty("stage").GetString() == "netease-search-response"
                && s.GetProperty("detail").GetProperty("songCount").GetInt32() == 0);
    }

    [Fact]
    public async Task LogsItunesSelectRejectionDetailsAndTie()
    {
        var track = new Track("River", "Test", "Album", 200000);
        using var client = new HttpClient(new Stub(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "music.163.com")
                return new() { Content = JsonContent.Create(new { code = 200, result = new { songCount = 0 } }) };
            if (uri.Query.Contains("country=hk"))
            {
                var results = new[] {
                    new { trackId = 1, trackName = "河", artistName = "甲", collectionName = "Album", trackTimeMillis = 200001 },
                    new { trackId = 2, trackName = "流", artistName = "乙", collectionName = "Album", trackTimeMillis = 200001 }
                };
                return new() { Content = JsonContent.Create(new { results }) };
            }
            var wrongDuration = new[] {
                new { trackId = 3, trackName = "River", artistName = "Test", collectionName = "Album", trackTimeMillis = 220000 }
            };
            return new() { Content = JsonContent.Create(new { results = wrongDuration }) };
        }));

        var session = new LyricsSession([new NetEaseProvider(client, songRegion: "hk")], folder.FullName);
        await session.ChangeAsync(track);

        using var doc = JsonDocument.Parse(Assert.Single(File.ReadAllLines(Log)));
        var returns = doc.RootElement.GetProperty("itunesReturns").EnumerateArray().ToArray();
        var hk = returns.Single(r => r.GetProperty("country").GetString() == "hk");
        Assert.Equal("no-candidate", hk.GetProperty("outcome").GetString());
        Assert.Equal("ambiguous-tie", hk.GetProperty("detail").GetProperty("reason").GetString());
        var tw = returns.Single(r => r.GetProperty("country").GetString() == "tw");
        Assert.Equal("no-candidate", tw.GetProperty("outcome").GetString());
        Assert.Equal(1, tw.GetProperty("detail").GetProperty("rejected").GetProperty("duration-over-5s").GetInt32());
    }

    [Fact]
    public async Task LogsCacheHitWithNullRegionQueryAndCacheWriteFailureReasons()
    {
        var track = new Track("Alpha", "Singer", "Record", 180000, "applemusic:101");
        var provider = new StubCatalog("fixture", _ => new(Status.Plain, "fixture", Text: "hello world"));
        var session = new LyricsSession([provider], folder.FullName);

        await session.ChangeAsync(track);
        await session.ChangeAsync(track);

        var lines = File.ReadAllLines(Log);
        Assert.Equal(2, lines.Length);

        using var second = JsonDocument.Parse(lines[1]);
        var root = second.RootElement;
        Assert.True(root.GetProperty("cache").GetProperty("hit").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("cache").GetProperty("reason").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("itunesRegionQuery").ValueKind);
        Assert.Equal("success", root.GetProperty("matchResult").GetProperty("status").GetString());
        Assert.Equal(0, root.GetProperty("networkRequests").GetProperty("total").GetInt32());

        // Cache write failure: entry too large (> 1 MiB)
        var huge = new string('x', (1 << 20) + 10);
        var bigTrack = new Track("Big", "Singer", "Record", 180000, "applemusic:102");
        var bigProvider = new StubCatalog("fixture", _ => new(Status.Plain, "fixture", Text: huge));
        session = new LyricsSession([bigProvider], folder.FullName);
        await session.ChangeAsync(bigTrack);

        using var third = JsonDocument.Parse(File.ReadAllLines(Log).Last());
        var failures = third.RootElement.GetProperty("cacheWriteFailures").EnumerateArray().ToArray();
        Assert.Contains(failures, f => f.GetProperty("bucket").GetString() == "Lyrics"
            && f.GetProperty("reason").GetString()!.StartsWith("entry-too-large:"));
    }

    private sealed class Failing : SearchProvider
    {
        public override string Name => "test";
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
        {
            if (track == null) throw new HttpRequestException("secret-token");
            return Task.FromResult<Candidate[]>([new(Name, "13", track, _ => throw new HttpRequestException("secret-token"))]);
        }
    }

    [Fact]
    public async Task RecordsProviderAndManualSearchErrorsWithoutSecretsAndToleratesBlockedLogs()
    {
        var song = new Track("全世界失眠", "Eason Chan", "反正是我", 249000);
        var session = new LyricsSession([new Failing()], folder.FullName);
        await session.ChangeAsync(song);
        await session.SearchAsync("private query", default);

        var lines = File.ReadAllLines(Log);
        Assert.Equal(2, lines.Length);
        Assert.Contains("load-lyrics", lines[0]);
        Assert.Contains("manual-search", lines[1]);
        Assert.All(lines, line =>
        {
            Assert.Contains("HttpRequestException", line);
            Assert.DoesNotContain("secret-token", line);
            Assert.DoesNotContain("private query", line);
        });

        var blocked = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(blocked.FullName, "Logs"), "blocked");
            var backup = new StubCatalog("backup", _ => new(Status.Plain, "backup", Text: "ok"));
            var resilient = new LyricsSession([new Failing(), backup], blocked.FullName);
            await resilient.ChangeAsync(song);
            Assert.Equal("backup", resilient.Current?.Source);
        }
        finally { blocked.Delete(true); }
    }

    [Fact]
    public void RotatesFullLookupLog()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Log)!);
        File.WriteAllBytes(Log, new byte[2 * 1024 * 1024]);
        using (var log = new LookupLog(folder.FullName, new("Song", "Artist", "Album", 200000)))
            log.SetResult("fail", "Missing", "test", "none", reason: "missing");
        Assert.True(File.Exists(Path.Combine(folder.FullName, "Logs", "lyrics-lookup.previous.jsonl")));
        Assert.Contains("missing", Assert.Single(File.ReadAllLines(Log)));
    }
}
