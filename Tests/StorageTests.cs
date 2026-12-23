using SonoLyrics;

public sealed class StorageTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Time = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Time;
    }
    public void Dispose() => folder.Delete(true);

    [Fact]
    public async Task VerifiedLargeCoverSkipsNetworkAfterRestartAndRecoversFromCorruption()
    {
        int requests = 0;
        byte[] image = new byte[1200000];
        Task<byte[]?> Fetch(CancellationToken token)
        {
            requests++;
            return Task.FromResult<byte[]?>(image);
        }
        Task<bool> Display(byte[] bytes, CancellationToken token) =>
            Task.FromResult(bytes.SequenceEqual(image));
        var session = new LyricsSession([], folder.FullName);
        await session.LoadLargeCoverAsync("album", Fetch, Display, default);
        session = new LyricsSession([], folder.FullName);
        await session.LoadLargeCoverAsync("album", Fetch, Display, default);
        Assert.Equal(1, requests);
        var info = await session.CacheInfoAsync();
        Assert.Equal(500L << 20, info.Capacity);
        Assert.Equal(1, info.Covers);
        Assert.InRange(info.Bytes, image.Length, image.Length + 65536L);
        var file = Assert.Single(folder.GetFiles("*.img", SearchOption.AllDirectories));
        File.WriteAllBytes(file.FullName, [1]);
        await session.LoadLargeCoverAsync("album", Fetch, Display, default);
        Assert.Equal(2, requests);
        Assert.Equal(image.Length, new FileInfo(file.FullName).Length);
        await session.ClearCacheAsync();
        Assert.Equal(0, (await session.CacheInfoAsync()).Covers);
        await session.LoadLargeCoverAsync("bad", Fetch, (_, _) => Task.FromResult(false), default);
        Assert.Equal(0, (await session.CacheInfoAsync()).Covers);
        await session.ClearCacheAsync(enabled: false);
        await session.LoadLargeCoverAsync("album", Fetch, Display, default);
        Assert.Empty(folder.GetFiles("*.img", SearchOption.AllDirectories));
    }

    [Fact]
    public void CoversShareQuotaExpireAfterInactivityAndRespectClear()
    {
        var clock = new Clock();
        var cache = new LyricsCache(folder.FullName, clock, new(Bytes: 65536));
        cache.SaveCover("first", new byte[40000], 0);
        cache.SaveCover("second", new byte[40000], 0);
        Assert.Null(cache.Cover("first"));
        clock.Time = clock.Time.AddDays(80);
        Assert.NotNull(cache.Cover("second"));
        clock.Time = clock.Time.AddDays(20);
        cache.Clean();
        Assert.Equal(1, cache.Stats().Covers);
        clock.Time = clock.Time.AddDays(91);
        cache.Clean();
        Assert.Equal(0, cache.Stats().Covers);
        cache.Clear();
        cache.SaveCover("late", [1], 0);
        Assert.Null(cache.Cover("late"));
    }

    [Fact]
    public void EvictionAndClearingKeepConfirmedChoicesAndPreferences()
    {
        var clock = new Clock();
        var cache = new LyricsCache(folder.FullName, clock, new(Files: 3, Choices: 1));
        var settings = Path.Combine(folder.FullName, "window.json");
        File.WriteAllText(settings, "{}");
        Track song = new("山", "风", "", 200000);
        Binding binding = new("test", "1", song, song, 100, null);
        cache.SaveMatch("a", binding, true, 0);
        cache.SaveMatch("b", binding, true, 0);
        Assert.NotNull(cache.Stats().Warning);
        for (int i = 0; i < 4; i++)
        {
            cache.SaveMiss(i.ToString(), 12, 0);
            clock.Time = clock.Time.AddMinutes(1);
        }
        Assert.False(cache.Miss("0"));
        Assert.True(cache.Miss("3"));
        clock.Time = clock.Time.AddDays(1);
        cache.Clean();
        Assert.False(cache.Miss("3"));
        cache.Clear();
        cache.SaveMiss("late", 12, 0);
        Assert.False(cache.Miss("late"));
        Assert.Equal(binding, cache.Match("a", true));
        Assert.Null(cache.Match("b", true));
        cache.Clear(true);
        Assert.Equal(0, cache.Stats().Bytes);
        Assert.True(File.Exists(settings));
    }

    [Fact]
    public void EnforcesByteLimitAndPersistsDisabledSetting()
    {
        const int cap = 64 * 1024;
        var cache = new LyricsCache(folder.FullName, limits: new(Bytes: cap));
        for (int i = 0; i < 10; i++)
        {
            cache.SaveBody("test|" + i, new(Status.Plain, "test", Text: new string('a', 15000)), 0);
            Assert.InRange(cache.Stats().Bytes, 1, cap);
        }
        Assert.Null(cache.Body("test|0", out _));
        Assert.NotNull(cache.Body("test|9", out _));
        cache.Clear(enable: false);
        cache = new LyricsCache(folder.FullName);
        Assert.False(cache.Enabled);
        cache.SaveMiss("empty", 12, 0);
        Assert.Equal(0, cache.Stats().Bytes);
        cache.Clear(enable: true);
        Assert.True(new LyricsCache(folder.FullName).Enabled);
    }

    [Fact]
    public void ReadsDoNotExtendFreshnessOrHardExpiry()
    {
        var clock = new Clock();
        var cache = new LyricsCache(folder.FullName, clock);
        cache.SaveBody("test|1", new(Status.Synced, "test", [new(0, "歌", "song", [new(0, 0, 1)])]), 0);
        Assert.NotNull(cache.Body("test|1", out var stale));
        Assert.False(stale);
        clock.Time = clock.Time.AddDays(31);
        Assert.Equal("song", cache.Body("test|1", out stale)?.Lines?[0].Translation);
        Assert.True(stale);
        clock.Time = clock.Time.AddDays(60);
        Assert.Null(cache.Body("test|1", out _));
    }
}
