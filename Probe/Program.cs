using SonoLyrics;
using System.Diagnostics;
using System.Text.Json;

try
{
    if (args is ["--lyrics-smoke"])
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await new SonoLyrics.LrcLib().FindAsync(new("Yellow", "Coldplay", "Parachutes", 266000), limit.Token);
        Console.WriteLine($"{result.Source}: {result.Status}, lines={result.Lines?.Length}, match={result.Match}");
        return result.Status == SonoLyrics.Status.Synced ? 0 : 1;
    }
    var timer = Stopwatch.StartNew();
    var source = new SonosSource();
    var rooms = (await source.DiscoverAsync(default).WaitAsync(TimeSpan.FromSeconds(15))).ToList();
    Console.Error.WriteLine($"{rooms.Count} rooms in {timer.ElapsedMilliseconds} ms");
    int Number(string id) => rooms.FindIndex(x => x.Id == id) + 1;
    foreach (var room in rooms)
        Console.Error.WriteLine($"{Number(room.Id)}. {room.Name} -> {Number(room.Coordinator)}");

    if (args.Length == 0) return 0;
    if (args.Length != 2 || !int.TryParse(args[0], out int index) || index < 1 || index > rooms.Count ||
        !int.TryParse(args[1], out int seconds) || seconds is < 1 or > 3600)
    {
        Console.Error.WriteLine("Usage: Probe [room-number seconds]");
        return 2;
    }

    var selected = rooms[index - 1];

    Dictionary<string, int> aliases = [];
    timer.Restart();
    do
    {
        var start = timer.ElapsedMilliseconds;
        var sample = await source.ReadAsync(selected, default).WaitAsync(TimeSpan.FromSeconds(8));
        selected = sample.Room;
        var at = timer.ElapsedMilliseconds;
        var song = sample.Track!;
        var key = JsonSerializer.Serialize(new { source.MediaUri, song.Key });
        aliases.TryAdd(key, aliases.Count + 1);
        Console.WriteLine(JsonSerializer.Serialize(new {
            room = index, coordinator = Number(selected.Coordinator), at, latency = at - start,
            state = source.RawState, position = sample.PositionMs, duration = song.DurationMs,
            track = aliases[key], hasUri = Present(source.MediaUri), hasTitle = Present(song.Title),
            hasArtist = Present(song.Artist), hasAlbum = Present(song.Album)
        }));
        if (at >= seconds * 1000L) break;
        await Task.Delay((int)Math.Max(0, 1500 - (at - start)));
    } while (true);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Probe failed ({error.GetType().Name})");
    return 1;
}

static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);

