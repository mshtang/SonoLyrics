using OpenPhonos.Sonos;
using System.Globalization;
using System.Xml.Linq;

namespace SonoLyrics;

public sealed partial class SonosSource : IPlaybackSource, IPlaybackController, IAsyncDisposable
{
    private readonly SonosEvents? events;
    public SonosSource(Action? changed = null)
    {
        if (changed != null) events = new(changed);
    }
    public bool EventsReady => events?.Ready == true;
    public void ResetEvents() => events?.Reset();
    public void SelectEventRoom(string id) => events?.SelectRoom(id);
    public ValueTask DisposeAsync() => events?.DisposeAsync() ?? ValueTask.CompletedTask;
    private readonly Dictionary<string, Player> players = [];
    private Room[] rooms = [];
    public string RawState { get; private set; } = "";
    public string? MediaUri { get; private set; }

    public async Task<Room[]> DiscoverAsync(CancellationToken token)
    {
        if (rooms.Length > 0) return rooms;
        try { return await DiscoverCoreAsync(token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException("Sonos discovery failed", ex);
        }
    }

    private async Task<Room[]> DiscoverCoreAsync(CancellationToken token)
    {
        var found = await Household.FindAllHouseholdsAndPlayersAsync();
        List<Room> result = [];
        players.Clear();
        foreach (var home in found.Households)
        {
            token.ThrowIfCancellationRequested();
            await home.BuildGroupsAsync();
            foreach (var group in home.Groups)
                foreach (var player in group.VisiblePlayers)
                {
                    players[player.UniqueName] = player;
                    result.Add(new(player.UniqueName, player.RoomName, group.Coordinator.UniqueName));
                }
        }
        rooms = result.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        return rooms;
    }

    public void Refresh()
    {
        Controls = null;
        renderers.Clear();
        events?.Reset();
        rooms = [];
    }

    public async Task<Snapshot> ReadAsync(Room room, CancellationToken token)
    {
        // OpenPhonos does not expose cancellation. Drain each call before starting another.
        try
        {
            token.ThrowIfCancellationRequested();
            var topology = new ZoneGroupState(await players[room.Coordinator].GetZoneGroupStateAsync());
            var group = topology.Groups.FirstOrDefault(g => g.Contains(room.Id));
            if (group == null || !players.TryGetValue(group.Coordinator, out var leader))
                throw new IOException("Room or coordinator went offline");
            room = room with { Coordinator = group.Coordinator };
            rooms = rooms.Select(r => r.Id == room.Id ? room : r).ToArray();
            var transport = leader.AVTransport;
            var renderer = ReadControls ? await RendererAsync(players[room.Id]) : null;
            token.ThrowIfCancellationRequested();
            events?.Watch(room.Id, transport, leader.ZoneGroupTopology, renderer, token);
            var state = await transport.GetTransportInfo(0);
            state.ThrowIfFailed();
            token.ThrowIfCancellationRequested();
            long before = Environment.TickCount64;
            var pos = await transport.GetPositionInfo(0);
            pos.ThrowIfFailed();
            var at = before + (Environment.TickCount64 - before) / 2;
            RawState = state.CurrentTransportState;
            MediaUri = pos.TrackURI;
            XElement? xml = null;
            try { xml = XElement.Parse(pos.TrackMetaData ?? ""); }
            catch (System.Xml.XmlException) { }
            string Field(string name) => xml?.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
            var artist = Field("creator");
            var duration = Ms(pos.TrackDuration);
            var song = new Track(Field("title"), artist.Length > 0 ? artist : Field("artist"),
                Field("album"), duration is > 0 ? duration : null, AppleTrack.StableId(MediaUri));
            var mode = RawState switch
            {
                "PLAYING" => Transport.Playing,
                "PAUSED_PLAYBACK" or "TRANSITIONING" => Transport.Paused,
                _ => Transport.Idle
            };
            Controls = ReadControls ? await ReadControlsAsync(room, group, leader, renderer, song.DurationMs) : null;
            return new(room, song, mode, Ms(pos.RelTime), at,
                ArtworkUri(transport.BaseUri, Field("albumArtURI")));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Refresh();
            throw new IOException("Sonos read failed", ex);
        }
    }

    // Called only while the UI's single read slot is held. Sample position alone
    // during the short burst; never overlap a non-cancellable OpenPhonos request.
    public async Task<Snapshot?> FindBoundaryAsync(Snapshot start, CancellationToken token)
    {
        if (start.State != Transport.Playing || start.PositionMs is not long position ||
            position % 1000 != 0 || string.IsNullOrEmpty(MediaUri)) return null;
        var previous = start.SampleMs;
        var transport = players[start.Room.Coordinator].AVTransport;
        try
        {
            for (int i = 0; i < 7; i++)
            {
                await Task.Delay(170, token);
                var before = Environment.TickCount64;
                var info = await transport.GetPositionInfo(0);
                var after = Environment.TickCount64;
                info.ThrowIfFailed();
                long at = before + (after - before) / 2;
                if (token.IsCancellationRequested || info.TrackURI != MediaUri ||
                    at - previous > 350 || after - before > 200) break;
                var current = Ms(info.RelTime);
                if (current == position + 1000)
                    return start with { PositionMs = current, SampleMs = previous + (at - previous) / 2 };
                if (current != position) break;
                previous = at;
            }
        }
        catch (Exception) { /* Calibration is optional; the full read remains valid. */ }
        return null;
    }

    private static Uri? ArtworkUri(Uri origin, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Uri.TryCreate(origin, path, out var uri)
            || uri.UserInfo.Length != 0) return null;
        if (uri.GetLeftPart(UriPartial.Authority) == origin.GetLeftPart(UriPartial.Authority)
            && uri.AbsolutePath == "/getaa") return uri;
        return uri is { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns,
            IsLoopback: false } ? uri : null;
    }

    private static int? Ms(string? value) =>
        TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var time)
        && time.TotalMilliseconds is >= 0 and <= int.MaxValue ? (int)time.TotalMilliseconds : null;
}
