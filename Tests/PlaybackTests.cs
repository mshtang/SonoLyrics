using SonoLyrics;
using System.Text.Json;

public class PlaybackTests
{
    static readonly Room RoomA = new("A", "A", "A");
    static readonly Track Song = new("月", "甲", "春", 212000);

    [Fact]
    public void LiveSampleReplay()
    {
        var clock = new SyncClock();
        long previous = -1;
        foreach (var row in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "playback.ndjson")))
        {
            var sample = JsonSerializer.Deserialize<JsonElement>(row);
            var at = sample.GetProperty("at").GetInt64();
            var position = sample.GetProperty("position").GetInt64();
            Assert.Equal("PLAYING", sample.GetProperty("state").GetString());
            clock.Sample(new(RoomA, Song, Transport.Playing, position, at));
            Assert.True(clock.Position(at) > previous);
            Assert.InRange(Math.Abs(clock.Position(at)!.Value - position), 0, 500);
            previous = position;
        }
        Assert.Equal(81000, previous);
    }

    [Fact]
    public void TimingAndDiscontinuities()
    {
        var clock = new SyncClock();
        Line[] lines = [new(101, "a"), new(501, "b"), new(501, "c"), new(17001, "d")];
        Snapshot s = new(RoomA, Song, Transport.Playing, 0, 0);
        clock.Sample(s);
        Assert.Equal(-1, clock.LineAt(lines, 100));
        Assert.Equal(0, clock.LineAt(lines, 101));
        Assert.Equal(2, clock.LineAt(lines, 501));
        Assert.Equal(3000, clock.Position(20000));
        clock.Sample(s with { State = Transport.Paused, PositionMs = 10000 });
        Assert.Equal(2, clock.LineAt(lines, 20000));
        clock.Sample(s with { SampleMs = 20000, PositionMs = 17000 });
        Assert.Equal(3, clock.LineAt(lines, 20001));
        clock.Sample(s with { SampleMs = 20010, PositionMs = 200 });
        Assert.Equal(0, clock.LineAt(lines, 20010));
        clock.Sample(s with { PositionMs = null });
        Assert.Equal(-1, clock.LineAt(lines, 20012));
        clock.Sample(s);
        var changes = new List<int>();
        int last = -1;
        for (int t = 0; t <= 18000; t += 50)
        {
            if (t % 1500 == 0) clock.Sample(s with { SampleMs = t, PositionMs = t });
            var current = clock.LineAt(lines, t);
            if (current != last) changes.Add(t - lines[current].StartMs);
            last = current;
        }
        Assert.Equal([49, 49, 49], changes);
    }

    sealed class Fake : IPlaybackSource
    {
        public Room[] Rooms = [RoomA];
        public Track? Track;
        public TaskCompletionSource? Hold;
        public int Reads;
        public Task<Room[]> DiscoverAsync(CancellationToken token) => Task.FromResult(Rooms);
        public async Task<Snapshot> ReadAsync(Room room, CancellationToken token)
        {
            Reads++;
            if (Hold != null) await Hold.Task.WaitAsync(token);
            return new(room, Track, Track == null ? Transport.Idle : Transport.Playing, 0, 0);
        }
    }

    sealed class LocalProvider : IProvider
    {
        public string Name => "fixture";
        public Task<Lyrics> FindAsync(Track track, CancellationToken token) =>
            Task.FromResult(new Lyrics(Status.Plain, Name, Text: track.Artist));
    }

    [Fact]
    public async Task DiscoveryNeverAutoSelectsAndReadsAreSerialized()
    {
        var fake = new Fake { Track = Song, Hold = new() };
        var path = Path.GetTempFileName();
        try
        {
            var service = new Playback(fake, path);
            await service.PollAsync();
            Assert.Single(service.Rooms);
            Assert.Null(service.Selected);
            Assert.Equal(0, fake.Reads);
            service.Select("A");
            var first = service.PollAsync();
            var second = service.PollAsync();
            Assert.Equal(1, fake.Reads);
            fake.Hold.SetResult();
            await Task.WhenAll(first, second);
            Assert.Equal(2, fake.Reads);
            Assert.Equal(1500, service.CheckInterval(false, false));
            Assert.Equal(10000, service.CheckInterval(true, false));
            Assert.Equal(500, service.CheckInterval(true, true));
            fake.Rooms = [];
            for (int i = 0; i < 6; i++) await service.PollAsync();
            Assert.Equal(24000, service.DelayMs);
            Assert.Equal(24000, service.CheckInterval(true, false));
            Assert.Equal("A", service.Selected);
            fake.Rooms = [RoomA];
            await service.PollAsync();
            Assert.Equal(1500, service.DelayMs);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SelectionRegroupAndReconnect()
    {
        var fake = new Fake();
        var path = Path.GetTempFileName();
        try
        {
            new Playback(fake, path).Select("A");
            var session = new LyricsSession([new LocalProvider()], ".");
            var service = new Playback(fake, path, session);
            await service.PollAsync();
            Assert.Equal(Transport.Idle, service.Current?.State);
            fake.Track = Song;
            await service.PollAsync();
            var revision = service.Revision;
            await service.PollAsync();
            Assert.Equal(revision, service.Revision);
            fake.Track = Song with { Artist = "乙" };
            await service.PollAsync();
            Assert.True(service.Revision > revision);
            await service.PendingLyrics;
            Assert.Equal("乙", session.Current?.Text);
            fake.Hold = new();
            var pending = service.PollAsync();
            service.Select("B");
            Assert.Null(session.Current);
            service.Select("A");
            fake.Hold.SetResult();
            await pending;
            Assert.Null(service.Current);
            fake.Rooms = [new("B", "B", "B")];
            await service.PollAsync();
            Assert.True(service.Offline);
            Assert.Equal("A", service.Selected);
            Assert.Equal(3000, service.DelayMs);
            fake.Rooms = [RoomA with { Coordinator = "B" }];
            await service.PollAsync();
            Assert.Equal("B", service.Current?.Room.Coordinator);
            Assert.False(service.Offline);
        }
        finally { File.Delete(path); }
    }
}

