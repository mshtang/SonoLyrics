using OpenPhonos.Sonos;
using OpenPhonos.UPnP;
using SonosServices;

namespace SonoLyrics;

public sealed partial class SonosSource
{
    // Callers serialize reads, calibration and commands. Probes remain read-only by default.
    public bool ReadControls { get; set; }
    public ControlState? Controls { get; private set; }
    private readonly Dictionary<string, RenderingControl1> renderers = [];

    private async Task<RenderingControl1?> RendererAsync(Player player)
    {
        if (renderers.TryGetValue(player.UniqueName, out var cached)) return cached;
        try
        {
            var device = await Device.CreateAsync(player.AVTransport.BaseUri.AbsoluteUri);
            var info = device.FindServiceInfo("urn:schemas-upnp-org:device:MediaRenderer:1",
                "urn:upnp-org:serviceId:RenderingControl", false);
            if (info != null) return renderers[player.UniqueName] = new(info);
        }
        catch (Exception) { /* Optional, do not interrupt lyric sync. */ }
        return null;
    }

    private static PlaybackGroup PlaybackTarget(ZoneGroupState.ZoneGroupData group) =>
        new(group.Coordinator, group.Members.Where(m => m.Invisible != "1").Select(m => m.Uuid));

    internal static PlaybackSource ClassifySource(string? uri, string coordinator)
    {
        if (string.IsNullOrWhiteSpace(uri)) return PlaybackSource.Unknown;
        if (uri.Equals($"x-rincon-queue:{coordinator}#0", StringComparison.OrdinalIgnoreCase))
            return PlaybackSource.Queue;
        return uri.Split(':', 2)[0].ToLowerInvariant() switch
        {
            "x-sonosapi-radio" or "x-sonosapi-stream" or "x-rincon-mp3radio" or
                "hls-radio" or "x-sonosapi-hls" when uri.Contains(':') => PlaybackSource.Radio,
            _ => PlaybackSource.Other
        };
    }

    private async Task<ControlState> ReadControlsAsync(Room room, ZoneGroupState.ZoneGroupData group,
        Player leader, RenderingControl1? renderer, int? duration)
    {
        string actions = "";
        string? mode = null;
        string? source = null;
        int? volume = null;
        bool? muted = null;
        try
        {
            var transport = leader.AVTransport;
            actions = (await transport.GetCurrentTransportActions(0).Required()).Actions ?? "";
            source = (await transport.GetMediaInfo(0).Required()).CurrentURI;
            if (duration > 0 && ClassifySource(source, leader.UniqueName) == PlaybackSource.Queue)
                mode = (await transport.GetTransportSettings(0).Required()).PlayMode;
        }
        catch (Exception) { /* Keep only capabilities confirmed by the device. */ }
        try
        {
            if (renderer != null)
            {
                muted = (await renderer.GetMute(0, "Master").Required()).CurrentMute;
                var fixedOutput = await renderer.GetOutputFixed(0);
                if (fixedOutput.Error == null && !fixedOutput.CurrentFixed)
                    volume = (await renderer.GetVolume(0, "Master").Required()).CurrentVolume;
            }
        }
        catch (Exception) { /* Rendering support is independent of transport. */ }
        return new(room.Id, PlaybackTarget(group), actions, mode, volume, muted, duration, MediaUri)
            { Source = ClassifySource(source, leader.UniqueName), SourceUri = source };
    }

    private async Task VerifyGroupAsync(ControlState expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var topology = new ZoneGroupState(await players[expected.RoomId].GetZoneGroupStateAsync());
        var group = topology.Groups.Single(g => g.Contains(expected.RoomId));
        if (PlaybackTarget(group) != expected.Group) throw new InvalidOperationException();
        token.ThrowIfCancellationRequested();
    }

    public async Task ExecuteAsync(ControlState expected, ControlAction action, int value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReadControls || Controls is not { } current || current.RoomId != expected.RoomId ||
            !current.Can(action) || !expected.Can(action)) throw new InvalidOperationException();
        var target = current.Target(action);
        if (action is ControlAction.Volume or ControlAction.Mute)
        {
            var renderer = renderers[target];
            if (action == ControlAction.Volume)
                await renderer.SetVolume(0, "Master", (ushort)Math.Clamp(value, 0, 100)).Required();
            else await renderer.SetMute(0, "Master", value != 0).Required();
            return;
        }

        // Never replay a queued command against a different set of rooms.
        if (current.Group != expected.Group) throw new InvalidOperationException();
        var transport = players[target].AVTransport;
        if (action == ControlAction.Seek &&
            (current.Uri != expected.Uri || (await transport.GetPositionInfo(0).Required()).TrackURI != current.Uri))
            throw new InvalidOperationException();
        if (action is ControlAction.Shuffle or ControlAction.Repeat &&
            (await transport.GetTransportSettings(0).Required()).PlayMode != current.Mode)
            throw new InvalidOperationException();
        await VerifyGroupAsync(expected, token);
        switch (action)
        {
            case ControlAction.Play: await transport.Play(0, "1").Required(); break;
            case ControlAction.Pause: await transport.Pause(0).Required(); break;
            case ControlAction.Next: await transport.Next(0).Required(); break;
            case ControlAction.Previous: await transport.Previous(0).Required(); break;
            case ControlAction.Seek:
                int seconds = Math.Clamp(value, 0, (current.DurationMs!.Value - 1) / 1000);
                await transport.Seek(0, "REL_TIME", $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}").Required();
                break;
            case ControlAction.Shuffle:
            case ControlAction.Repeat:
                await transport.SetPlayMode(0, current.ChangeMode(action, value)).Required();
                break;
        }
    }
}
