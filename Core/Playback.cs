using System.Text.Json;

namespace SonoLyrics;

public record Room(string Id, string Name, string Coordinator);
public enum Transport { Idle, Playing, Paused }
public record Track(string Title, string Artist, string Album, int? DurationMs, string? StableId = null)
{
    public string Key => string.IsNullOrWhiteSpace(StableId)
        ? JsonSerializer.Serialize(new { Title, Artist, Album, DurationMs })
        : "id:" + StableId;
}
public record Snapshot(Room Room, Track? Track, Transport State, long? PositionMs, long SampleMs, Uri? Artwork = null);

public interface IPlaybackSource
{
    void Refresh() { }
    Task<Room[]> DiscoverAsync(CancellationToken token);
    Task<Snapshot> ReadAsync(Room room, CancellationToken token);
}

// One poll loop per session. A selection can change while a read is outstanding.
public sealed class Playback(IPlaybackSource source, string preferencePath, LyricsSession? lyrics = null)
{
    private readonly SemaphoreSlim serial = new(1);
    private readonly object gate = new();
    private long selection;
    private int failures;
    public string? Selected { get; private set; } = File.Exists(preferencePath) && new FileInfo(preferencePath).Length > 0
        ? File.ReadAllText(preferencePath) : null;
    public Snapshot? Current { get; private set; }
    public Room[] Rooms { get; private set; } = [];
    public long Revision { get; private set; }
    public Task PendingLyrics { get; private set; } = Task.CompletedTask;
    public bool Offline => failures > 0;
    public int DelayMs => 1500 << Math.Min(failures, 4);

    public int CheckInterval(bool subscribed, bool transitioning)
    {
        if (Offline) return DelayMs;
        if (Selected == null) return 10000;
        if (transitioning) return 500;
        return subscribed ? 10000 : DelayMs;
    }

    public void ConfigureSources(IProvider[] providers)
    {
        lock (gate)
        {
            if (lyrics == null) return;
            lyrics.SetSources(providers);
            PendingLyrics = lyrics.ChangeAsync(Current?.Track);
        }
    }

    public void Select(string id)
    {
        lock (gate)
        {
            File.WriteAllText(preferencePath, id);
            Selected = id;
            selection++;
            Revision++;
            Current = null;
            PendingLyrics = lyrics?.ChangeAsync(null) ?? Task.CompletedTask;
            failures = 0;
        }
    }

    public async Task PollAsync(CancellationToken token = default, bool rediscover = false)
    {
        await serial.WaitAsync(token);
        try
        {
            string? id;
            long generation;
            lock (gate) (id, generation) = (Selected, selection);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                if (rediscover) source.Refresh();
                var rooms = await source.DiscoverAsync(timeout.Token);
                lock (gate)
                {
                    if (generation != selection) return;
                    Rooms = rooms;
                    if (id is null)
                    {
                        failures = 0;
                        return;
                    }
                }
                var room = rooms.FirstOrDefault(r => r.Id == id) ?? throw new IOException();
                var next = await source.ReadAsync(room, timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                if (next.State == Transport.Idle) next = next with { Track = null };
                lock (gate)
                {
                    if (generation != selection) return;
                    Rooms = rooms.Select(r => r.Id == id ? next.Room : r).ToArray();
                    if (next.Track?.Key != Current?.Track?.Key)
                    {
                        Revision++;
                        PendingLyrics = lyrics?.ChangeAsync(next.Track) ?? Task.CompletedTask;
                    }
                    Current = next;
                    failures = 0;
                }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                source.Refresh();
                lock (gate) if (generation == selection) failures++;
            }
        }
        finally { serial.Release(); }
    }
}


