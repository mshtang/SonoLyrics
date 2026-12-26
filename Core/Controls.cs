namespace SonoLyrics;

public enum ControlAction { Play, Pause, Previous, Next, Seek, Volume, Mute, Shuffle, Repeat }

public record ControlState(string RoomId, bool Grouped, string Actions, string? Mode,
    int? Volume, bool? Muted, int? DurationMs, string? Uri)
{
    public static bool IsGrouped(string room, string coordinator, IEnumerable<string> visible) =>
        coordinator != room || !visible.SequenceEqual([room]);

    public bool Can(ControlAction action)
    {
        if (action == ControlAction.Volume) return Volume.HasValue;
        if (action == ControlAction.Mute) return Muted.HasValue;
        if (Grouped) return false;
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

    public string ChangeMode(ControlAction action) =>
        (action == ControlAction.Shuffle ? !Shuffled : Shuffled,
         action == ControlAction.Repeat ? (Loop + 1) % 3 : Loop) switch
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
