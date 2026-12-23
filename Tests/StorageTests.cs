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
