using SonoLyrics;

public sealed class CachedPlaybackTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private static readonly Track A = new("One", "Artist", "Studio", 180000, "applemusic:11");
    private static readonly Track B = new("Two", "Artist", "Stage", 210000, "applemusic:12");
    public void Dispose() => folder.Delete(true);
    private LyricsSession Start(params IProvider[] providers) => new(providers, folder.FullName);

    private sealed class Catalog(string name = "fixture") : SearchProvider
    {
        public override bool CacheAllowed => true;
        public override string Name => name;
        public int Searches, Loads;
        public bool Ambiguous, Empty, Offline;
        public TaskCompletionSource? Pause;
        public override async Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
        {
            Searches++;
            if (Pause != null) await Pause.Task.WaitAsync(token);
            if (Offline) throw new HttpRequestException();
            if (Empty) return [];
            var song = track ?? A;
            Candidate Hit(string id) => new(Name, id, song, ct => ReloadAsync(id, song, ct));
            return Ambiguous ? [Hit("a"), Hit("b")] : [Hit(song.Title)];
        }
        internal override Task<Lyrics> ReloadAsync(string id, Track song, CancellationToken token)
        {
            Loads++;
            if (Offline) throw new HttpRequestException();
            return Task.FromResult(new Lyrics(Status.Synced, Name, [new(0, id, "译", [new(0, 0, 1)])]));
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Time = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Time;
    }

    [Fact]
    public async Task StaleLyricsStayVisibleAndFailedRefreshBacksOff()
    {
        var clock = new Clock();
        var provider = new Catalog();
        var session = new LyricsSession([provider], folder.FullName, clock);
        await session.ChangeAsync(A);
        clock.Time = clock.Time.AddDays(31);
        provider.Offline = true;
        await session.ChangeAsync(A);
        Assert.Equal("One", session.Current!.Lines![0].Text);
        using var limit = new CancellationTokenSource(3000);
        while (!session.Cache.Miss("refresh|fixture|One")) await Task.Delay(10, limit.Token);
        await session.ChangeAsync(A);
        Assert.Equal(2, provider.Loads);
        Assert.Equal("One", session.Current!.Lines![0].Text);
        Assert.Equal(1, provider.Searches);
    }

    [Fact]
    public async Task CancellingOneManualSearchDoesNotCancelAnotherWaiter()
    {
        var provider = new Catalog { Pause = new() };
        var session = Start(provider);
        using var cancel = new CancellationTokenSource();
        var left = session.SearchAsync("same", cancel.Token);
        var right = session.SearchAsync("same", default);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        provider.Pause.SetResult();
        Assert.Single((await right).Items);
        Assert.Equal(1, provider.Searches);
    }

    [Fact]
    public async Task ReplaysAcrossTracksAndRestartsWithoutRequestsAndRestoresEvictedBodyById()
    {
        var provider = new Catalog();
        var session = Start(provider);
        await session.ChangeAsync(A);
        await session.ChangeAsync(B);
        await session.ChangeAsync(A);
        provider.Offline = true;
        session = Start(provider);
        await session.ChangeAsync(A);
        Assert.Equal("One", session.Current!.Lines![0].Text);
        Assert.Equal("译", session.Current.Lines[0].Translation);
        Assert.Equal(1, session.Current.Lines[0].Syllables![0].Length);
        Assert.Equal((2, 2), (provider.Searches, provider.Loads));
        session.Cache.Remove(Bucket.Lyrics, "fixture|One");
        provider.Offline = false;
        await session.ChangeAsync(A);
        Assert.Equal((2, 3), (provider.Searches, provider.Loads));
        await session.ChangeAsync(A with { Title = "One (Live)" });
        Assert.Equal(3, provider.Searches);
    }

    [Fact]
    public async Task ConfirmedChoiceSurvivesCleanupAndDisabledSourcesAndForget()
    {
        var provider = new Catalog { Ambiguous = true };
        var session = Start(provider);
        var task = session.ChangeAsync(A);
        using var limit = new CancellationTokenSource(3000);
        while (session.Pending == null) await Task.Delay(10, limit.Token);
        Assert.True(session.Pending.Select(session.Pending.Options[1]));
        await task;
        await session.ClearCacheAsync();
        var other = new Catalog("other");
        session = Start(other, provider);
        await session.ChangeAsync(A);
        Assert.Equal("b", session.Current!.Lines![0].Text);
        Assert.Equal(0, other.Searches);
        session.SetSources([other]);
        await session.ChangeAsync(A);
        Assert.Equal("b", session.Current!.Lines![0].Text);
        Assert.Equal(0, other.Searches);
        session.Cache.Remove(Bucket.Lyrics, "fixture|b");
        await session.ChangeAsync(A);
        Assert.Equal("other", session.Current!.Source);
        session.SetSources([provider, other]);
        await session.ForgetAsync();
        provider.Ambiguous = false;
        await session.ChangeAsync(A);
        Assert.Equal("One", session.Current!.Lines![0].Text);
    }

    [Fact]
    public async Task MatchChoiceTimeoutRemembersAutoPickAsMatch()
    {
        var provider = new Catalog { Ambiguous = true };
        var session = Start(provider);
        var task = session.ChangeAsync(A);
        using var limit = new CancellationTokenSource(3000);
        while (session.Pending == null) await Task.Delay(10, limit.Token);
        await task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("a", session.Current!.Lines![0].Text);
        var stats = await session.CacheInfoAsync();
        Assert.Equal(1, stats.Matches);
        Assert.Equal(0, stats.Choices);
        provider.Offline = true;
        session = Start(provider);
        await session.ChangeAsync(A);
        Assert.Equal("a", session.Current!.Lines![0].Text);
        Assert.Null(session.Pending);
        Assert.Equal((1, 1), (provider.Searches, provider.Loads));
    }

    [Fact]
    public async Task ManualSelectionReplacesAutomaticMappingAndSurvivesRestart()
    {
        var provider = new Catalog();
        var session = Start(provider);
        await session.ChangeAsync(A);
        provider.Ambiguous = true;
        var results = await session.SearchAsync("test", default);
        await session.ApplyAsync(results, results.Items[1], default);
        provider.Offline = true;
        session = Start(provider);
        await session.ChangeAsync(A);
        Assert.Equal("b", session.Current!.Lines![0].Text);
        Assert.Equal(2, provider.Searches);
    }

    [Fact]
    public async Task ClearDuringRequestPreventsLateWritesAndSharesConcurrentLoads()
    {
        var provider = new Catalog { Pause = new() };
        var session = Start(provider);
        var one = session.ChangeAsync(A);
        var two = session.ChangeAsync(A);
        await session.ClearCacheAsync();
        provider.Pause.SetResult();
        await Task.WhenAll(one, two);
        Assert.Equal(1, provider.Searches);
        Assert.Equal(0, (await session.CacheInfoAsync()).Bytes);
    }

    [Fact]
    public async Task DefinitiveMissSkipsFirstSourceButTransportErrorIsRetried()
    {
        var first = new Catalog { Empty = true };
        var next = new Catalog("next");
        var session = Start(first, next);
        await session.ChangeAsync(A);
        await session.ChangeAsync(A);
        Assert.Equal((1, 1), (first.Searches, next.Searches));
        first.Offline = true;
        await session.ChangeAsync(B);
        first.Offline = first.Empty = false;
        await session.ChangeAsync(B);
        Assert.Equal(next.Name, session.Current?.Source);
        using var limit = new CancellationTokenSource(3000);
        while ((await session.CacheInfoAsync()).Matches < 3) await Task.Delay(10, limit.Token);
        Assert.Equal(3, first.Searches);
        await session.ChangeAsync(B);
        Assert.Equal(first.Name, session.Current?.Source);
    }
}
