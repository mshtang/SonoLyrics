using OpenPhonos.UPnP;

namespace SonoLyrics.Tests;

public class SonosEventsTests
{
    private sealed class StubService() : Service(new ServiceInfo { BaseUri = new("http://localhost/") });

    private sealed class Events : SonosEvents
    {
        public Events() : base(() => { }) { }
        public readonly List<string> Calls = [];
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource RemovingAll = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Removed;
        public string? Fail;

        protected override Task<bool> Subscribe(Service service, string name)
        {
            Calls.Add(name);
            if (name == Fail || name == "SonoLyricsVolume") Started.TrySetResult();
            return Task.FromResult(name != Fail);
        }

        protected override Task Unsubscribe(Service service)
        {
            if (Interlocked.Increment(ref Removed) == 3) RemovingAll.TrySetResult();
            return Release.Task;
        }

        public void Read(string room, CancellationToken token = default) =>
            Watch(room, new StubService(), new StubService(), new StubService(), token);
    }

    [Theory]
    [InlineData("SonoLyricsAV", 1)]
    [InlineData("SonoLyricsZone", 2)]
    [InlineData(null, 3)]
    public async Task GatesSubscriptionsAndDrainsCleanupInParallel(string? fail, int count)
    {
        var events = new Events { Fail = fail };
        events.Read("a");
        await events.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        events.SelectRoom("b");
        events.Read("a");
        await events.RemovingAll.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var closing = events.DisposeAsync().AsTask();
        Assert.False(closing.IsCompleted);
        events.Release.SetResult();
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(count, events.Calls.Count);
        Assert.Equal(3, events.Removed);
    }

    [Fact]
    public async Task RejectsCancelledAndObsoleteReads()
    {
        var events = new Events();
        events.Release.SetResult();
        events.SelectRoom("b");
        events.Read("a");
        Assert.Throws<OperationCanceledException>(() => events.Read("b", new CancellationToken(true)));
        await events.DisposeAsync();
        events.Read("b");
        await events.DisposeAsync();
        Assert.Empty(events.Calls);
        Assert.Equal(0, events.Removed);
    }
}
