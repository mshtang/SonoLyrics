using SonoLyrics;
using System.Diagnostics;

public class SelectionTests
{
    [Fact]
    public void LyricifyCanUseTheWindowsConverterInBothDirections()
    {
        Assert.Equal("音乐与歌词", Lyricify.Lyrics.Helpers.General.ChineseHelper.T2S("音樂與歌詞"));
        Assert.Equal("音樂與歌詞", Lyricify.Lyrics.Helpers.General.ChineseHelper.S2T("音乐与歌词"));
    }

    static readonly Track Song = new("River (Live)", "Test & Guest", "Stage", 210000);
    static Candidate Hit(string id, int duration, string album = "Stage") =>
        new("fixture", id, Song with { DurationMs = duration, Album = album },
            _ => Task.FromResult(new Lyrics(Status.Plain, "fixture", Text: id)));

    sealed class Provider(params Candidate[] hits) : SearchProvider
    {
        public override string Name => "fixture";
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
            => Task.FromResult(hits);
    }

    static LyricsSession Session() => new([new Provider(Hit("second", 211600), Hit("first", 210100),
        Hit("different album", 210000, "Other"), Hit("second", 211600))], ".", 500);

    static async Task<MatchChoice> WaitForChoice(LyricsSession session)
    {
        using var limit = new CancellationTokenSource(3000);
        while (session.Pending == null) await Task.Delay(10, limit.Token);
        return session.Pending;
    }

    [Fact]
    public void LocalizedEnsembleStillRequiresTheRightPerformance()
    {
        var song = new Track("好歌獻給你 (Live)", "George Lam, Miriam Yeung, Gigi Yim & Hacken Lee",
            "声生不息港乐季 (第一期 Live)", 317000);
        var hit = new Track("好歌献给你(LIVE)", "林子祥, 叶蒨文, 李克勤, 杨千嬅, 炎明熹", "声生不息 第1期", 317954);
        Assert.True(Matcher.Score(song, hit) > 0);
        Assert.Equal(0, Matcher.Score(song, hit with { Album = "声生不息 第2期" }));
        Assert.Equal(0, Matcher.Score(song, hit with { Title = "好歌献给你" }));
        Assert.Equal(0, Matcher.Score(song, hit with { DurationMs = 321000 }));
        Assert.Equal(0, Matcher.Score(song, hit with { Artist = "其他歌手" }));
        Assert.True(Matcher.Score(Song, Song with { Artist = "Guest, Test, Extra" }) > 0);
    }

    [Fact]
    public async Task WaitsTenSecondsThenUsesHighestScore()
    {
        var session = Session();
        var watch = Stopwatch.StartNew();
        var task = session.ChangeAsync(Song);
        var choice = await WaitForChoice(session);
        Assert.Equal(["first", "second"], choice.Options.Select(x => x.Id));
        await task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(watch.ElapsedMilliseconds >= 9950);
        Assert.Equal("first", session.Current?.Text);
        Assert.Null(session.Pending);
        Assert.False(choice.Select(choice.Options[1]));
    }

    [Fact]
    public async Task ExplicitPickCompletesEarlyAndOldChoicesExpire()
    {
        var session = Session();
        var task = session.ChangeAsync(Song);
        var choice = await WaitForChoice(session);
        Assert.True(choice.Select(choice.Options[1]));
        await task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal("second", session.Current?.Text);
        task = session.ChangeAsync(Song);
        choice = await WaitForChoice(session);
        await session.ChangeAsync(null);
        await task;
        Assert.False(choice.Select(choice.Options[0]));
        Assert.Null(session.Current);
        Assert.Null(session.Pending);
    }

    [Fact]
    public async Task ManualChoiceCanOverrideAutomaticMatchButCannotCrossSessions()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var alternate = Hit("alternate", 240000);
            var missing = Hit("missing", 100000) with { Load = _ => Task.FromResult(new Lyrics(Status.Missing)) };
            var session = new LyricsSession([new Provider(Hit("first", 210000), alternate, missing)], folder.FullName);
            await session.ChangeAsync(Song);
            Assert.Equal("first", session.Current?.Text);
            var results = await session.SearchAsync("River", default);
            Assert.Equal(3, results.Items.Length);
            Assert.Equal(Status.Missing, await session.ApplyAsync(results, missing, default));
            Assert.Equal("first", session.Current?.Text);
            Assert.Equal(Status.Plain, await session.ApplyAsync(results, alternate, default));
            Assert.Equal("alternate", session.Current?.Text);
            await session.ChangeAsync(Song);
            Assert.Equal(Status.Missing, await session.ApplyAsync(results, alternate, default));
            Assert.Equal("alternate", session.Current?.Text);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void CreditsOnlyAndInstrumentalPlaceholdersAreRejected()
    {
        var provider = new NetEaseProvider();
        var creditsOnly = provider.Parse("[00:00.00] 作词 : 刘家昌\n[00:01.00] 作曲 : 刘家昌",
            Lyricify.Lyrics.Models.LyricsRawTypes.Lrc);
        Assert.Equal(Status.Missing, creditsOnly.Status);

        var instrumental = provider.Parse("[00:00.00] 作曲 : Andrew Laffey\n[00:01.00] 纯音乐，请欣赏",
            Lyricify.Lyrics.Models.LyricsRawTypes.Lrc);
        Assert.Equal(Status.Instrumental, instrumental.Status);

        var staleCached = new Lyrics(Status.Synced, "网易云音乐", [new(0, "作词 : 刘家昌"), new(1000, "作曲 : 刘家昌")]);
        Assert.False(LyricsSession.Valid(staleCached));

        var real = provider.Parse("[00:00.00] 作词 : 刘家昌\n[00:17.43] 温暖的秋天",
            Lyricify.Lyrics.Models.LyricsRawTypes.Lrc);
        Assert.Equal(Status.Synced, real.Status);
        Assert.True(LyricsSession.Valid(real));
    }

    [Fact]
    public async Task FallsThroughToNextCandidateWhenFirstReturnsCreditsOnlyOrMissing()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var song = new Track("温暖的秋天", "凤飞飞", "凤飞飞经典辑, Vol. 4", 201000);
            var bad = new Candidate("fixture", "2158336267", song with { Album = "温暖在秋天", DurationMs = 201213 },
                _ => Task.FromResult(new Lyrics(Status.Synced, "fixture", [new(0, "作词 : 刘家昌"), new(1000, "作曲 : 刘家昌")])));
            var good = new Candidate("fixture", "33579346", song with { Album = "凤飞飞金赏辑05", DurationMs = 201926 },
                _ => Task.FromResult(new Lyrics(Status.Synced, "fixture", [new(0, "作词 : 刘家昌"), new(17430, "温暖的秋天")])));
            var session = new LyricsSession([new Provider(bad, good)], folder.FullName);
            var task = session.ChangeAsync(song);
            var choice = await WaitForChoice(session);
            Assert.True(choice.Select(choice.Options[0]));
            await task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(Status.Synced, session.Current?.Status);
            Assert.StartsWith("33579346 ", session.Current?.Match);
            Assert.Equal("温暖的秋天", session.Current?.Lines?[^1].Text);
        }
        finally { folder.Delete(true); }
    }
}
