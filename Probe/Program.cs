using SonoLyrics;
using System.Diagnostics;
using System.Text.Json;

try
{
    if (args is ["--cn-no-id"])
    {
        int failures = 0;
        foreach (var (song, expected) in new (Track, string)[] {
            (new("The Key", "JJ Lin", "From M.E. To Myself", 207000), "40147554"),
            (new("全世界失眠", "Eason Chan", "反正是我 (國)", 249000), "67381"),
            (new("空港曲", "Song Dongye", "空港曲 - Single", 300000), "473441409"),
            (new("爱不单行", "Ye Xuanqing", "爱不单行 - Single", 237000), "1990676893") })
        {
            Console.WriteLine(song.Title);
            failures += await CheckCacheAsync(song, false, expected);
        }
        return failures;
    }
    if (args is ["--cache"])
        return await CheckCacheAsync(new("Finland", "Tanya Chua", "", 349000, "applemusic:1738418148"), true);
    if (args is ["--cn"])
    {
        bool ok = true;
        foreach (var song in new Track[] {
            new("Finland", "Tanya Chua", "", 349000, AppleTrack.StableId("x-sonosapi-hls-static:song%3a1738418148?sid=204")),
            new("True Stroy", "John Stoniae", "", 218000, AppleTrack.StableId("x-sonos-http:song%3a1707509162?sid=204")) })
            ok &= await CheckAsync(song);
        return ok ? 0 : 1;
    }
    if (args is ["--netease-smoke"])
    {
        var netease = new NetEaseProvider();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await netease.FindAsync(new("Yellow", "Coldplay", "Parachutes", 266000), limit.Token);
        Console.WriteLine($"{result.Source}: {result.Status}, lines={result.Lines?.Length}, translated={result.Lines?.Count(l => l.Translation != null)}");
        return result.Status == Status.Synced ? 0 : 1;
    }
    if (args is ["--providers"])
    {
        var library = new LrcLib();
        foreach (var song in new Track[] {
            new("Yellow", "Coldplay", "Parachutes", 266000),
            new("Hello", "Adele", "25", 295000),
            new("Shape of You", "Ed Sheeran", "÷ (Deluxe)", 234000),
            new("晴天", "周杰倫", "葉惠美", 269000),
            new("七里香", "周杰倫", "七里香", 299000) })
        {
            var watch = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(4500));
            try
            {
                var result = await library.FindAsync(song, timeout.Token);
                Console.WriteLine($"LRCLIB {song.Title} {result.Status} {watch.ElapsedMilliseconds} ms");
            }
            catch (OperationCanceledException) { Console.WriteLine($"LRCLIB {song.Title} timeout"); }
        }
        foreach (var provider in new Lyricify.Lyrics.Searchers.ISearcher[] {
            new Lyricify.Lyrics.Searchers.QQMusicSearcher(), new Lyricify.Lyrics.Searchers.NeteaseSearcher() })
        {
            try
            {
                var hits = await provider.SearchForResults("Yellow Coldplay").WaitAsync(TimeSpan.FromSeconds(6));
                Console.WriteLine($"{provider.Name}: {hits?.Count.ToString() ?? "unavailable"} search results");
            }
            catch (Exception ex) { Console.WriteLine($"{provider.Name}: {ex.GetType().Name}"); }
        }
        return 0;
    }
    if (args is ["--lyrics-smoke"])
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await new SonoLyrics.LrcLib().FindAsync(new("Yellow", "Coldplay", "Parachutes", 266000), limit.Token);
        Console.WriteLine($"{result.Source}: {result.Status}, lines={result.Lines?.Length}, match={result.Match}");
        return result.Status == SonoLyrics.Status.Synced ? 0 : 1;
    }
    var timer = Stopwatch.StartNew();
    bool monitor = args.Length == 3 && args[0] == "--events";
    if (monitor) args = args[1..];
    using var signal = new SemaphoreSlim(0, 1);
    await using var source = new SonosSource(monitor ? () =>
    {
        try { signal.Release(); } catch (SemaphoreFullException) { }
    } : null);
    var rooms = (await source.DiscoverAsync(default).WaitAsync(TimeSpan.FromSeconds(15))).ToList();
    Console.Error.WriteLine($"{rooms.Count} rooms in {timer.ElapsedMilliseconds} ms");
    int Number(string id) => rooms.FindIndex(x => x.Id == id) + 1;
    foreach (var room in rooms)
        Console.Error.WriteLine($"{Number(room.Id)}. {room.Name} -> {Number(room.Coordinator)}");

    if (args.Length == 0) return 0;
    if (args is ["--controls", var name])
    {
        var target = rooms.Single(r => r.Name == name);
        source.ReadControls = true;
        var sample = await source.ReadAsync(target, default);
        var controls = source.Controls!;
        Console.WriteLine($"{sample.State} grouped={controls.Grouped} actions={controls.Actions} " +
            $"mode={controls.Mode} volume={controls.Volume} muted={controls.Muted}");
        return 0;
    }
    if (args is ["--apple" or "--cache", var number] && int.TryParse(number, out var n) && n > 0 && n <= rooms.Count)
    {
        var sample = await source.ReadAsync(rooms[n - 1], default).WaitAsync(TimeSpan.FromSeconds(8));
        Console.WriteLine($"{sample.Room.Name} {sample.State} {sample.Track?.StableId ?? "No Apple ID"}");
        if (args[0] == "--cache" && sample.Track is { Title.Length: > 0 } live)
            return await CheckCacheAsync(live, false);
        return sample.Track is { StableId: not null } current && await CheckAsync(current) ? 0 : 1;
    }
    if (args.Length != 2 || !int.TryParse(args[0], out int index) || index < 1 || index > rooms.Count ||
        !int.TryParse(args[1], out int seconds) || seconds is < 1 or > 3600)
    {
        Console.Error.WriteLine("Usage: Probe [--events] room-number seconds");
        return 2;
    }

    var selected = rooms[index - 1];
    if (monitor)
    {
        timer.Restart();
        var clock = new SyncClock();
        bool calibrated = false;
        while (timer.Elapsed.TotalSeconds < seconds)
        {
            var sample = await source.ReadAsync(selected, default);
            selected = sample.Room;
            var interval = source.EventsReady ? 10000 : 1500;
            var predicted = clock.Position(sample.SampleMs);
            bool acquire = clock.Sample(sample, checkMs: interval);
            Console.WriteLine($"{timer.ElapsedMilliseconds}ms ready={source.EventsReady} state={sample.State} position={sample.PositionMs}");
            if (predicted.HasValue) Console.WriteLine($"prediction - reported = {predicted - sample.PositionMs}ms");
            if (acquire && !calibrated && await source.FindBoundaryAsync(sample, default) is { } edge)
            {
                calibrated = true;
                clock.SetBoundary(edge, interval);
                Console.WriteLine($"boundary {edge.PositionMs} after {edge.SampleMs - sample.SampleMs}ms");
            }
            int remaining = seconds * 1000 - (int)timer.ElapsedMilliseconds;
            if (remaining <= 0) break;
            if (await signal.WaitAsync(Math.Min(remaining, source.EventsReady ? 10000 : 1500)))
                Console.WriteLine($"notification {timer.ElapsedMilliseconds}ms");
        }
        return source.EventsReady ? 0 : 1;
    }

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

static async Task<bool> CheckAsync(Track song)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    var result = await new NetEaseProvider().FindAsync(song, timeout.Token);
    Console.WriteLine($"{song.StableId} {result.Source} {result.Status} lines={result.Lines?.Length}");
    return result.Status == Status.Synced;
}

static async Task<int> CheckCacheAsync(Track song, bool testEviction, string? expectedId = null)
{
    var folder = Directory.CreateTempSubdirectory("SonoLyricsProbe-");
    try
    {
        foreach (var phase in new[] { "cold", "restart", "mapping-only" })
        {
            if (phase == "mapping-only" && !testEviction) break;
            if (phase == "mapping-only")
                foreach (var file in new DirectoryInfo(Path.Combine(folder.FullName, "Cache", "v1", "Lyrics")).GetFiles("*.json"))
                    file.Delete();
            var session = new LyricsSession([new NetEaseProvider(), new LrcLib()], folder.FullName);
            var before = Requests.Snapshot();
            var elapsed = Stopwatch.StartNew();
            await session.ChangeAsync(song);
            if (expectedId != null && session.Current is { Status: Status.Synced } body)
            {
                var credits = await session.OriginalCreditsAsync(song, body, default);
                Console.WriteLine($"{credits?.Title} / {credits?.Artist} / {credits?.Album}");
                if (credits == null || string.IsNullOrWhiteSpace(credits.Album) ||
                    (credits.Title, credits.Artist) != (expectedId switch
                    {
                        "40147554" => ("关键词", "林俊杰"),
                        "67381" => ("全世界失眠", "陈奕迅"),
                        "473441409" => ("空港曲", "宋冬野"),
                        "1990676893" => ("爱不单行", "叶炫清"),
                        _ => throw new InvalidOperationException()
                    })) return 1;
            }
            var counts = Requests.Snapshot().ToDictionary(p => p.Key, p => p.Value - before.GetValueOrDefault(p.Key));
            Console.WriteLine($"{phase} {elapsed.ElapsedMilliseconds}ms {session.Current?.Status} {session.Current?.Match} {JsonSerializer.Serialize(counts)}");
            if (session.Current?.Status is not (Status.Synced or Status.Plain)
                || expectedId != null && (session.Current.Source != "网易云音乐" ||
                    session.Current.Status != Status.Synced || phase == "cold" &&
                    session.Current.Match?.StartsWith(expectedId + " ", StringComparison.Ordinal) != true)
                || testEviction && session.Current.Source != "网易云音乐"
                || phase == "restart" && counts.Values.Sum() != 0
                || phase == "mapping-only" && (counts.Values.Sum() != 1 || counts.GetValueOrDefault("netease.lyric") != 1))
                return 1;
        }
        return 0;
    }
    finally { folder.Delete(true); }
}
