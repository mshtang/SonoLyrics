using System.Text.Json;
using SonoLyrics;

public class RegressionTests
{
    private static IEnumerable<Snapshot> Read(string name)
    {
        foreach (var row in File.ReadLines(Path.Combine(AppContext.BaseDirectory, name + ".ndjson")))
        {
            var sample = JsonSerializer.Deserialize<JsonElement>(row);
            var room = sample.GetProperty("room").ToString();
            var id = sample.GetProperty("track").ToString();
            yield return new Snapshot(
                new Room(room, "Test", sample.GetProperty("coordinator").ToString()),
                new Track("Test", "Test", "Test", sample.GetProperty("duration").GetInt32(), id),
                sample.GetProperty("state").GetString() == "PLAYING" ? Transport.Playing : Transport.Paused,
                sample.GetProperty("position").GetInt64(), sample.GetProperty("at").GetInt64());
        }
    }

    [Fact]
    public void PausedRoomStaysFrozenForNinetySeconds()
    {
        var clock = new SyncClock();
        var rows = Read("hold").ToArray();
        Assert.True(rows.Last().SampleMs - rows.First().SampleMs >= 90000);
        foreach (var row in rows)
        {
            clock.Sample(row);
            Assert.Equal(208000, clock.Position(row.SampleMs + 1450));
        }
    }

    [Fact]
    public async Task SwitchesAndSeeksRealignOnFirstChangedSample()
    {
        var samples = Read("switches").ToArray();
        var source = new Replay(samples);
        var clock = new SyncClock();
        var path = Path.GetTempFileName();
        try
        {
            var service = new Playback(source, path);
            service.Select(samples[0].Room.Id);
            var before = service.Revision;
            List<long> seeks = [];
            long previous = 0;
            foreach (var row in samples)
            {
                var old = service.Current;
                await service.PollAsync();
                Assert.Equal(row, service.Current);
                clock.Sample(service.Current!);
                if (old?.Track?.Key != row.Track!.Key)
                    Assert.Equal(row.PositionMs, clock.Position(row.SampleMs));
                else if (Math.Abs(previous - row.PositionMs!.Value) > 5000)
                {
                    Assert.Equal(row.PositionMs, clock.Position(row.SampleMs));
                    seeks.Add(row.PositionMs.Value);
                }
                previous = row.PositionMs!.Value;
            }
            Assert.Equal(3, service.Revision - before);
            Assert.Equal([138000L, 57000L], seeks);
        }
        finally { File.Delete(path); }
    }

    private sealed class Replay(Snapshot[] rows) : IPlaybackSource
    {
        private int index;
        public Task<Room[]> DiscoverAsync(CancellationToken token) => Task.FromResult(new[] { rows[index].Room });
        public Task<Snapshot> ReadAsync(Room room, CancellationToken token) => Task.FromResult(rows[index++]);
    }
}
