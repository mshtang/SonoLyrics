using System.Net;
using System.Net.Http.Json;
using SonoLyrics;

public sealed class MatchingTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    public void Dispose() => folder.Delete(true);

    private sealed class Stub(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(respond(request.RequestUri!));
    }

    [Theory]
    // Traditional/variant characters Windows NLS leaves unconverted
    [InlineData("最後告解", "Tizzy Bac", "如果看見地獄, 我就不怕魔鬼", 480000,
                "最后告解", "Tizzy Bac", "如果看见地狱，我就不怕魔鬼", 480107, 100)]
    [InlineData("如果还有以後", "莫文蔚", "[X]", 211000,
                "如果还有以后", "莫文蔚", "[ X ]", 211231, 100)]
    [InlineData("怎麽能这样", "曾沛慈", "怎麽能这样 - Single", 301000,
                "怎么能这样", "曾沛慈", "谜之音", 301666, 90)]
    [InlineData("原来爱情这麽伤", "梁咏琪", "给自己的情歌", 264000,
                "原来爱情这么伤", "梁咏琪", "给自己的情歌", 261826, 95)]
    [InlineData("怎麽演怎麽不像", "艾怡良", "我的问题该问谁", 212000,
                "怎么演怎么不像", "艾怡良", "我的问题该问谁", 212621, 100)]
    // Benign title suffixes
    [InlineData("Where Love Went Wrong", "Augustana", "Can't Love, Can't Hurt", 330000,
                "Where Love Went Wrong (Album Version)", "Augustana", "Can't Love, Can't Hurt", 330582, 100)]
    [InlineData("追寻 (舒楠监制 官方正式版)", "孙楠", "追寻 (舒楠监制 官方正式版) - Single", 257000,
                "追寻", "孙楠", "追寻", 257427, 100)]
    // Concatenated Latin + CJK artist names
    [InlineData("易碎之物", "阿弗娄", "银河上升的三秒钟", 240000,
                "易碎之物", "Aflou阿弗娄", "银河上升的三秒钟", 240641, 93)]
    [InlineData("易碎之物", "Aflou", "银河上升的三秒钟", 240000,
                "易碎之物", "Aflou阿弗娄", "银河上升的三秒钟", 240641, 93)]
    [InlineData("顽强", "理想混蛋", "顽强 - Single", 272000,
                "顽强", "理想混蛋Bestards", "顽强", 272142, 93)]
    [InlineData("顽强", "Bestards", "Push On - Single", 272000,
                "顽强", "理想混蛋Bestards", "顽强", 272142, 83)]
    [InlineData("Love", "John Smith", "Greatest Hits", 200000,
                "Love", "John Smith约翰", "Greatest Hits", 200000, 93)]
    // Word-boundary prefix artist match with exact title, album and <=1s delta
    [InlineData("小缺點", "Kimberley", "小缺點 - Single", 251000,
                "小缺點", "Kimberley Chen", "小缺點", 251000, 88)]
    // Cross-script exact-album + <=1s fallback (intentionally below 88 auto-persist gate)
    [InlineData("让我看见疯狂的你", "Yico Tseng", "Burning", 309000,
                "让我看见疯狂的你", "曾轶可", "Burning", 309041, 75)]
    // Album suffixes (- EP, Deluxe Edition)
    [InlineData("When", "Artist", "Sky - EP", 180000,
                "When", "Artist", "Sky", 180200, 100)]
    [InlineData("When", "Artist", "Sky (Deluxe Edition)", 180000,
                "When", "Artist", "Sky", 180200, 100)]
    // Latin ligatures (œ -> oe, æ -> ae)
    [InlineData("le cœur qui bat.", "Axel Enderlin", "le cœur qui bat. - Single", 151000,
                "le coeur qui bat.", "Axel Enderlin", "le coeur qui bat.", 151381, 100)]
    // Latin diacritics (precomposed and decomposed)
    [InlineData("Walk Above the City (feat. MARO)", "The Paper Kites", "Roses", 240000,
                "Walk Above the City", "The Paper Kites, Marö", "Roses", 240233, 100)]
    [InlineData("Walk Above the City (feat. MARO)", "The Paper Kites", "Roses", 240000,
                "Walk Above the City", "The Paper Kites, Maro\u0308", "Roses", 240233, 100)]
    // Space-separated bilingual titles
    [InlineData("说实话", "戴佩妮", "双生火焰", 270000,
                "说实话 To Be Honest", "戴佩妮", "双生火焰 TWIN FLAME", 270520, 90)]
    [InlineData("拥抱你", "戴佩妮", "双生火焰", 302000,
                "拥抱你 Hugging", "戴佩妮", "双生火焰 TWIN FLAME", 302560, 90)]
    [InlineData("黄昏下的原野", "盘尼西林", "浮生若梦", 292000,
                "黄昏下的原野 The Field under Sunset", "盘尼西林", "浮生若梦", 292880, 100)]
    // Accented Latin inside mixed-script artist parentheses
    [InlineData("Je m'appelle Hélène", "Hélène", "Hélène", 229000,
                "Je m'appelle Hélène", "伊莲（Hélène Rollès）", "Hélène", 229293, 88)]
    // Featured artist in title matched against artist list (once primary artist matches)
    [InlineData("温柔 #MaydayBlue20th (feat.孙燕姿)", "五月天", "温柔 #MaydayBlue20th (feat.孙燕姿) - Single", 271000,
                "温柔 #MaydayBlue20th", "五月天, 孙燕姿", "温柔 #MaydayBlue20th", 271018, 100)]
    // Unparenthesized trailing feat. when localized target dropped the guest on the same album within 1s
    [InlineData("一半的孤独", "杨乃文", "Flow", 254000,
                "一半的孤独 feat. 守夜人", "杨乃文, 守夜人", "Flow", 254165, 93)]
    // Leading "The " ignored on artist names
    [InlineData("Cartwheels", "Reindeer Section", "Son of Evil Reindeer", 247000,
                "Cartwheels", "The Reindeer Section", "Son of Evil Reindeer", 249880, 95)]
    [InlineData("建议是看开点", "Chairs", "建议是看开点 - Single", 209000,
                "建议是看开点", "椅子乐团 The Chairs", "建议是看开点", 209074, 93)]
    // General parenthetical 《...》 media-credit suffix stripping
    [InlineData("体面(《前任3 再见前任》电影插曲)", "于文文", "体面(《前任3 再见前任》电影插曲) - Single", 282000,
                "体面", "于文文", "体面", 282770, 100)]
    [InlineData("後來的我們 (電影《後來的我們》片名曲)", "五月天", "後來的我們 - Single", 285000,
                "后来的我们", "五月天", "后来的我们", 285033, 100)]
    public void MatchesRealWorldLogCases(
        string tTitle, string tArtist, string tAlbum, int tMs,
        string hTitle, string hArtist, string hAlbum, int hMs,
        int expectedScore)
    {
        var target = new Track(tTitle, tArtist, tAlbum, tMs);
        var hit = new Track(hTitle, hArtist, hAlbum, hMs);
        Assert.Equal(expectedScore, Matcher.Score(target, hit));
    }

    [Theory]
    // Real version words must never be ignored
    [InlineData("易碎之物", "Aflou阿弗娄", "银河上升的三秒钟", 240000,
                "易碎之物 (Live版)", "Aflou阿弗娄", "银河上升的三秒钟", 240641)]
    [InlineData("追寻 (Live版 舒楠监制 官方正式版)", "孙楠", "追寻", 257000,
                "追寻", "孙楠", "追寻", 257427)]
    [InlineData("都挺好 (Live)", "唐汉霄", "这！就是原创 第九期", 279000,
                "都挺好 (Live伴奏)", "唐汉霄", "这！就是原创 第九期", 279879)]
    // Prefix artist must NOT match short prefixes or mismatched album/duration
    [InlineData("小缺點", "Kim", "小缺點 - Single", 251000,
                "小缺點", "Kimberley Chen", "小缺點", 251000)]
    [InlineData("小缺點", "Kimberley", "其他专辑", 251000,
                "小缺點", "Kimberley Chen", "小缺點", 251000)]
    [InlineData("小缺點", "Kimberley", "小缺點 - Single", 251000,
                "小缺點", "Kimberley Chen", "小缺點", 253000)]
    // Cross-script fallback must reject different albums or >1s drift
    [InlineData("让我看见疯狂的你", "Yico Tseng", "Other", 309000,
                "让我看见疯狂的你", "曾轶可", "Burning", 309041)]
    [InlineData("让我看见疯狂的你", "Yico Tseng", "Burning", 309000,
                "让我看见疯狂的你", "曾轶可", "Burning", 311000)]
    // Wrong-artist covers
    [InlineData("What Remains of Us", "vimef & Thaehan", "When the Sky Forgot the Sun - EP", 158000,
                "What Remains of Us", "youroldpop", "The Way We Were", 204759)]
    // Mixed-language artist names must not split multi-word Latin aliases or fake ensemble size
    [InlineData("Love", "John Smith约翰", "Greatest Hits", 200000,
                "Love", "John Williams威廉", "Greatest Hits", 200000)]
    [InlineData("Song", "DJ Snake蛇", "Album", 200000,
                "Song", "DJ Shadow影", "Album", 200000)]
    [InlineData("好歌献给你 (Live)", "Aflou阿弗娄", "声生不息 第1期", 317000,
                "好歌献给你 (Live)", "理想混蛋Bestards", "声生不息 第1期", 317000)]
    // Digits must not trigger bilingual title splitting
    [InlineData("Miss You 3000", "831", "Miss You 3000 - Single", 239000,
                "Miss You", "831", "Miss You 3000 - Single", 239000)]
    [InlineData("序曲 2024", "Artist", "Album", 200000,
                "序曲 2025", "Artist", "Album", 200000)]
    // Conflicting bilingual titles must not match on a shared fragment
    [InlineData("夜晚 Summer", "Artist", "Album", 200000,
                "白天 Summer", "Artist", "Album", 200000)]
    // Featured artist mismatches or guest-only overlaps must be rejected
    [InlineData("Song (feat. Alice)", "Lead", "Album", 200000,
                "Song (feat. Bob)", "Lead", "Album", 200000)]
    [InlineData("Song (feat. Alex)", "Lead", "Album", 200000,
                "Song (feat. Alex)", "Other", "Album", 200000)]
    [InlineData("Song (feat. Alice)", "Lead", "Album", 200000,
                "Song", "Lead", "Album", 200000)]
    [InlineData("溫柔 #MaydayBlue20th (feat.孫燕姿)", "Mayday", "溫柔 #MaydayBlue20th - Single", 271000,
                "温柔 #MaydayBlue20th", "五月天, 孙燕姿", "温柔 #MaydayBlue20th", 271018)]
    // Hit with feat. must still be rejected when duration drifts over 1s
    [InlineData("Circles in a square", "布朗尼TheBrownieBand", "Julie - EP", 310000,
                "Circles in a Square（feat.高荧）", "布朗尼, 高莹", "Julie", 307731)]
    // Wrong versions must stay blocked
    [InlineData("Lost Heartbeat", "Power Station", "20 New Duet Best Collection", 268000,
                "Lost Heartbeat (带感氛围版)", "Power Station", "20 New Duet Best Collection", 268000)]
    [InlineData("Not Good Enough For You", "Jay Chou", "Jay Chou On The Run", 288000,
                "Not Good Enough For You (Demo)", "Jay Chou", "Jay Chou On The Run", 288000)]
    [InlineData("Peter & Mary", "Mayday", "Super Band Band Band", 281000,
                "Peter & Mary (Encore Version) [Live]", "Mayday", "Super Band Band Band", 281000)]
    // 《...》 credit suffix must NOT hide a version word
    [InlineData("体面(《前任3 再见前任》电影插曲 Live)", "于文文", "体面", 282000,
                "体面", "于文文", "体面", 282770)]
    // Latin diacritic folding must NOT strip Japanese dakuten/handakuten (even in mixed strings)
    [InlineData("Marö が", "Artist", "Album", 200000,
                "Maro か", "Artist", "Album", 200000)]
    [InlineData("Marö ぱ", "Artist", "Album", 200000,
                "Maro は", "Artist", "Album", 200000)]
    public void RejectsUnsafeCandidates(
        string tTitle, string tArtist, string tAlbum, int tMs,
        string hTitle, string hArtist, string hAlbum, int hMs)
    {
        Assert.Equal(0, Matcher.Score(new(tTitle, tArtist, tAlbum, tMs), new(hTitle, hArtist, hAlbum, hMs)));
    }

    [Fact]
    public async Task ChineseTitleWithEnglishArtistKeepsSearchingItunesForChineseArtist()
    {
        List<string> regions = [];
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
            {
                var country = uri.Query.Split('=').Last();
                regions.Add(country);
                var artist = country == "cn" ? "曾轶可" : "Yico Tseng";
                return new() { Content = JsonContent.Create(new { results = new[] {
                    new { trackId = 1808644598, trackName = "让我看见疯狂的你", artistName = artist,
                        collectionName = "Burning", trackTimeMillis = 309104 }
                } }) };
            }
            var songs = new[] {
                new { id = 1887047660, name = "让我看见疯狂的你", artists = new[] { new { name = "曾轶可" } },
                    album = new { name = "Burning" }, duration = 309041 }
            };
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var source = new Track("让我看见疯狂的你", "Yico Tseng", "Burning", 309000);
        var hit = Assert.Single(await new NetEaseProvider(client, songRegion: "hk").RankCachedAsync(source, new LyricsCache(folder.FullName), 0, default));
        Assert.Equal("1887047660", hit.Id);
        Assert.Equal(100, hit.Score);
        Assert.Equal(["hk", "tw", "cn"], regions);
    }

    [Fact]
    public void RankKeepsUpToThreeClosestRejectedExamplesPerReason()
    {
        var target = new Track("Song", "Artist", "Album", 200000);
        Candidate Make(string id, int ms) =>
            new("test", id, new("Song", "Other", "Album", ms), _ => Task.FromResult(new Lyrics(Status.Missing)));
        var log = new LookupLog(folder.FullName, target);
        using (log)
        {
            Matcher.Rank(target, [Make("far", 204000), Make("c1", 200100), Make("c2", 200200), Make("c3", 200300)]);
            log.SetResult("fail", "Missing", "test", "none", reason: "missing");
        }
        var line = Assert.Single(File.ReadAllLines(Path.Combine(folder.FullName, "Logs", "lyrics-lookup.jsonl")));
        Assert.Contains("c1", line);
        Assert.Contains("c2", line);
        Assert.Contains("c3", line);
        Assert.DoesNotContain("\"far\"", line);
    }

    private sealed class CountingCatalog : SearchProvider
    {
        public override bool CacheAllowed => true;
        public override string Name => "fixture";
        public TaskCompletionSource? Pause;
        public int Loads;
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
        {
            var song = track ?? new("最後告解", "Tizzy Bac", "Album", 480000);
            Candidate Hit(string id) => new(Name, id, song, ct => ReloadAsync(id, song, ct));
            return Task.FromResult<Candidate[]>([Hit("auto"), Hit("manual")]);
        }
        internal override async Task<Lyrics> ReloadAsync(string id, Track song, CancellationToken token)
        {
            Loads++;
            if (Pause != null) await Pause.Task.WaitAsync(token);
            return new(Status.Synced, Name, [new(0, id)]);
        }
    }

    [Fact]
    public async Task ManualSelectionPersistsDespiteForgetDuringLoadAndDurationJitterOrVariants()
    {
        var catalog = new CountingCatalog();
        var session = new LyricsSession([catalog], folder.FullName);
        var track = new Track("最後告解", "Tizzy Bac", "如果看見地獄, 我就不怕魔鬼", 480000);
        await session.ChangeAsync(track);
        var results = await session.SearchAsync("最後告解", default);
        catalog.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var apply = session.ApplyAsync(results, results.Items[1], default);
        await Task.Delay(30);
        await session.ForgetAsync(); // bumps Cache.Generation while LoadOnceAsync is in flight
        catalog.Pause.SetResult();
        Assert.Equal(Status.Synced, await apply);

        // Replay in a fresh session with slightly different duration and simplified spelling
        var restarted = new LyricsSession([catalog], folder.FullName);
        await restarted.ChangeAsync(new("最后告解", "Tizzy Bac", "如果看见地狱，我就不怕魔鬼", 481500));
        Assert.Equal("manual", restarted.Current?.Lines?[0].Text);
    }

    [Fact]
    public async Task ManualSelectionWithoutArtistStillPersists()
    {
        var catalog = new CountingCatalog();
        var session = new LyricsSession([catalog], folder.FullName);
        var track = new Track("Mystery", "", "", null);
        await session.ChangeAsync(track);
        var results = await session.SearchAsync("Mystery", default);
        Assert.Equal(Status.Synced, await session.ApplyAsync(results, results.Items[1], default));

        var restarted = new LyricsSession([catalog], folder.FullName);
        await restarted.ChangeAsync(track);
        Assert.Equal("manual", restarted.Current?.Lines?[0].Text);
    }

    [Fact]
    public async Task BudgetTimeoutAfterResponseDoesNotMarkProviderOutage()
    {
        int calls = 0;
        using var client = new HttpClient(new Stub(uri =>
        {
            if (uri.Host == "itunes.apple.com")
                return new() { Content = JsonContent.Create(new { results = Array.Empty<object>() }) };
            calls++;
            if (calls == 2) Thread.Sleep(250);
            var songs = uri.Query.Contains("Good")
                ? new[] { new { id = 99, name = "Good", artists = new[] { new { name = "Singer" } }, album = new { name = "A" }, duration = 200000 } }
                : [];
            return new() { Content = JsonContent.Create(new { code = 200, result = new { songs } }) };
        }));
        var netease = new NetEaseProvider(client);
        var backup = new StubBackup();
        var session = new LyricsSession([netease, backup], folder.FullName, timeoutMs: 120);
        await session.ChangeAsync(new("SlowMiss", "NoOne", "Alb", 200000));
        Assert.Equal("backup", session.Current?.Source);
        int before = calls;
        await session.ChangeAsync(new("Good", "Singer", "A", 200000));
        Assert.True(calls > before);
    }

    private sealed class StubBackup : SearchProvider
    {
        public override bool CacheAllowed => true;
        public override string Name => "backup";
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token) =>
            Task.FromResult<Candidate[]>([new(Name, "b1", track!, _ => Task.FromResult(new Lyrics(Status.Plain, Name, Text: "ok")))]);
    }

    [Fact]
    public async Task ManualSelectionEnforcesDurationCompatibility()
    {
        var catalog = new CountingCatalog();
        var session = new LyricsSession([catalog], folder.FullName);
        var shortCut = new Track("Track", "Artist", "Album", 210000);
        await session.ChangeAsync(shortCut);
        var results = await session.SearchAsync("Track", default);
        Assert.Equal(Status.Synced, await session.ApplyAsync(results, results.Items[1], default));

        var restarted = new LyricsSession([catalog], folder.FullName);
        await restarted.ChangeAsync(shortCut with { DurationMs = 285000 });
        Assert.Equal("auto", restarted.Current?.Lines?[0].Text);

        await restarted.ChangeAsync(shortCut with { DurationMs = 211500 });
        Assert.Equal("manual", restarted.Current?.Lines?[0].Text);
    }

    private sealed class DurationMissProvider : SearchProvider
    {
        public override bool CacheAllowed => true;
        public override string Name => "fixture";
        public int Searches;
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
        {
            Searches++;
            if (track?.DurationMs == 240000)
                return Task.FromResult<Candidate[]>([new(Name, "240", track, _ => Task.FromResult(new Lyrics(Status.Plain, Name, Text: "ok")))]);
            return Task.FromResult<Candidate[]>([]);
        }
    }

    [Fact]
    public async Task NegativeMatchCacheIncludesDuration()
    {
        var provider = new DurationMissProvider();
        var session = new LyricsSession([provider], folder.FullName);
        await session.ChangeAsync(new("Same", "Artist", "Album", 210000));
        Assert.Equal(Status.Missing, session.Current?.Status);
        await session.ChangeAsync(new("Same", "Artist", "Album", 240000));
        Assert.Equal("ok", session.Current?.Text);
        Assert.Equal(2, provider.Searches);
    }

    [Fact]
    public async Task ClearingChoicesDuringConfirmedCandidateLoadPreventsResaving()
    {
        var catalog = new CountingCatalog { Pause = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var session = new LyricsSession([catalog], folder.FullName);
        var task = session.ChangeAsync(new("Song", "Artist", "Album", 200000));
        using var limit = new CancellationTokenSource(3000);
        while (session.Pending == null) await Task.Delay(10, limit.Token);
        Assert.True(session.Pending.Select(session.Pending.Options[1]));
        while (catalog.Loads == 0) await Task.Delay(10, limit.Token);
        await session.ClearCacheAsync(includeChoices: true);
        catalog.Pause.SetResult();
        await task;
        Assert.Equal(0, (await session.CacheInfoAsync()).Choices);
    }

    [Fact]
    public async Task CacheIdentityDistinguishesFeaturedArtists()
    {
        var solo = new Track("Song", "Lead", "Album", 200000);
        var featAlice = solo with { Title = "Song (feat. Alice)" };
        var featBob = solo with { Title = "Song (feat. Bob)" };
        var provider = new FeaturedStub();
        var session = new LyricsSession([provider], folder.FullName);

        await session.ChangeAsync(solo);
        Assert.Equal("solo", session.Current?.Text);
        await session.ChangeAsync(featAlice);
        Assert.Equal("alice", session.Current?.Text);
        await session.ChangeAsync(featBob);
        Assert.Equal("bob", session.Current?.Text);
    }

    private sealed class FeaturedStub : SearchProvider
    {
        public override bool CacheAllowed => true;
        public override string Name => "fixture";
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
        {
            var text = track?.Title switch
            {
                "Song (feat. Alice)" => "alice",
                "Song (feat. Bob)" => "bob",
                _ => "solo"
            };
            return Task.FromResult<Candidate[]>([new(Name, text, track!, _ => Task.FromResult(new Lyrics(Status.Plain, Name, Text: text)))]);
        }
    }
}
