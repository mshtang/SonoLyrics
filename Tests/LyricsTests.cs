using Lyricify.Lyrics.Providers.Web.LRCLIB;
using SonoLyrics;

public class LyricsTests
{
    static readonly Track Song = new("月", "甲", "春", 200000);

    [Fact]
    public void StrictMatchAndParse()
    {
        var provider = new LrcLib();
        SearchResultItem item = new() { TrackName = "月", ArtistName = "甲", AlbumName = "春",
            Duration = 200, PlainLyrics = "月光" };
        Assert.Equal(Status.Plain, provider.Match(Song, [item]).Status);
        item.SyncedLyrics = "[00:01.20]月光\n[00:04.00]照在山上";
        var lyrics = provider.Match(Song, [item]);
        Assert.Equal(Status.Synced, lyrics.Status);
        Assert.Equal(1200, lyrics.Lines![0].StartMs);
        item.SyncedLyrics = "[00:01.20]Moon\n[00:01.20]月光\n[00:04.00]Sun";
        Assert.Equal("月光", provider.Match(Song, [item]).Lines![0].Translation);
        Assert.Equal(Status.Synced, provider.Match(Song with { Album = "冬" }, [item]).Status);
        foreach (var other in new[] { Song with { Title = "月 (Live)" }, Song with { Artist = "乙" },
            Song with { DurationMs = 180000 } })
            Assert.Equal(Status.Missing, provider.Match(other, [item]).Status);
        Assert.Equal(Status.Missing, provider.Match(Song, []).Status);
        item.SyncedLyrics = item.PlainLyrics = "";
        item.Instrumental = true;
        Assert.Equal(Status.Instrumental, provider.Match(Song, [item]).Status);
        SearchResultItem sung = new() { TrackName = "月", ArtistName = "甲", AlbumName = "春",
            Duration = 200, PlainLyrics = "月光" };
        Assert.Equal(Status.Plain, provider.Match(Song, [item, sung]).Status);
    }

    sealed class Provider(Func<Track, Task<Lyrics>> find, bool cache = false) : IProvider
    {
        public string Name => "fixture";
        public bool CacheAllowed => cache;
        public Task<Lyrics> FindAsync(Track track, CancellationToken token) => find(track);
    }

    [Fact]
    public async Task TimeoutFallbackAndCacheRepair()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var slow = new Provider(_ => new TaskCompletionSource<Lyrics>().Task);
            var session = new LyricsSession([slow], folder.FullName, 20);
            await session.ChangeAsync(Song);
            Assert.Equal(Status.Unavailable, session.Current?.Status);
            Assert.Empty(folder.GetFiles());
            int calls = 0;
            var good = new Provider(_ =>
            {
                calls++;
                return Task.FromResult(new Lyrics(Status.Synced, "fixture", [new(0, "Moon", "月")]));
            }, true);
            session = new([slow, good], folder.FullName, 50);
            await session.ChangeAsync(Song);
            await session.ChangeAsync(Song);
            Assert.Equal(1, calls);
            Assert.Equal("月", session.Current!.Lines![0].Translation);
            await File.WriteAllTextAsync(Assert.Single(folder.GetFiles("*.json", SearchOption.AllDirectories)).FullName, "{");
            session = new([good], folder.FullName, 500);
            await session.ChangeAsync(Song);
            Assert.Equal(2, calls);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task LateResponseAfterTwoSwitches()
    {
        var first = new TaskCompletionSource<Lyrics>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var provider = new Provider(t =>
        {
            if (++calls != 1) return Task.FromResult(new Lyrics(Status.Plain, "fixture", Text: t.Artist));
            started.SetResult();
            return first.Task;
        });
        var session = new LyricsSession([provider], ".");
        var pending = session.ChangeAsync(Song);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await session.ChangeAsync(Song with { Artist = "乙" });
        await session.ChangeAsync(Song);
        first.SetResult(new(Status.Plain, Text: "stale"));
        await pending;
        Assert.Equal("甲", session.Current?.Text);
        await session.ChangeAsync(null);
        Assert.Null(session.Current);
    }
}
