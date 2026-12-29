namespace SonoLyrics;

public enum ControlAction { Play, Pause, Previous, Next, Seek, Volume, Mute, Shuffle, Repeat }

// Topology events can reorder members without changing the playback target.
public sealed record PlaybackGroup
{
    public string Coordinator { get; }
    private readonly string members;
    public bool Grouped => members != Coordinator;

    public PlaybackGroup(string coordinator, IEnumerable<string> visibleRooms)
    {
        Coordinator = coordinator;
        members = string.Join(',', visibleRooms.Order(StringComparer.Ordinal));
    }
}

public enum PlaybackSource { Unknown, Queue, Radio, Other }

public record ControlState(string RoomId, PlaybackGroup Group, string Actions, string? Mode,
    int? Volume, bool? Muted, int? DurationMs, string? Uri)
{
    public bool Grouped => RoomId != Group.Coordinator || Group.Grouped;
    public PlaybackSource Source { get; init; }
    public string? SourceUri { get; init; }

    public string Target(ControlAction action) =>
        action is ControlAction.Volume or ControlAction.Mute ? RoomId : Group.Coordinator;

    public bool Can(ControlAction action)
    {
        if (action == ControlAction.Volume) return Volume.HasValue;
        if (action == ControlAction.Mute) return Muted.HasValue;
        var available = Actions.Split(',', StringSplitOptions.TrimEntries);
        return action switch
        {
            ControlAction.Seek => DurationMs > 0 && available.Contains("X_DLNA_SeekTime"),
            ControlAction.Shuffle or ControlAction.Repeat => Mode != null,
            _ => available.Contains(action.ToString())
        };
    }

    public bool Shuffled => Mode?.StartsWith("SHUFFLE", StringComparison.Ordinal) == true;
    public int Loop => Mode switch
    {
        "REPEAT_ALL" or "SHUFFLE" => 1,
        "REPEAT_ONE" or "SHUFFLE_REPEAT_ONE" => 2,
        _ => 0
    };

    public string ChangeMode(ControlAction action, int? repeat = null) =>
        (action == ControlAction.Shuffle ? !Shuffled : Shuffled,
         action == ControlAction.Repeat ? repeat ?? (Loop + 1) % 3 : Loop) switch
        {
            (true, 0) => "SHUFFLE_NOREPEAT",
            (true, 1) => "SHUFFLE",
            (true, 2) => "SHUFFLE_REPEAT_ONE",
            (false, 1) => "REPEAT_ALL",
            (false, 2) => "REPEAT_ONE",
            _ => "NORMAL"
        };
}

public interface IPlaybackController
{
    ControlState? Controls { get; }
    Task ExecuteAsync(ControlState expected, ControlAction action, int value, CancellationToken token);
}
