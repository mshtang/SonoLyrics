namespace SonoLyrics.Tests;

public class ControlTests
{
    private static readonly ControlState State = new("A", new("A", ["A"]), "Play, Pause,Next, X_DLNA_SeekTime",
        "NORMAL", 7, false, 180000, "track");

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void BothRoomsSharePlaybackButKeepIndependentVolume(string selected)
    {
        var grouped = State with { RoomId = selected, Group = new("A", ["A", "B"]) };
        Assert.False(State.Grouped);
        Assert.True(grouped.Grouped);
        foreach (var action in Enum.GetValues<ControlAction>())
        {
            Assert.Equal(State.Can(action), grouped.Can(action));
            Assert.Equal(action is ControlAction.Volume or ControlAction.Mute ? selected : "A", grouped.Target(action));
        }
    }

    [Fact]
    public void TargetChangesWithCoordinatorOrMembershipButNotOrdering()
    {
        var group = new PlaybackGroup("A", ["A", "B"]);
        Assert.Equal(group, new PlaybackGroup("A", ["B", "A"]));
        Assert.NotEqual(group, new PlaybackGroup("B", ["A", "B"]));
        Assert.NotEqual(group, new PlaybackGroup("A", ["A", "C"]));
        Assert.NotEqual(group, State.Group);
    }

    [Fact]
    public void ShuffleAndRepeatAreIndependent()
    {
        var current = State;
        foreach (var expected in new[] { "SHUFFLE_NOREPEAT", "SHUFFLE", "SHUFFLE_REPEAT_ONE" })
        {
            var shuffled = current with { Mode = current.ChangeMode(ControlAction.Shuffle) };
            Assert.Equal(expected, shuffled.Mode);
            Assert.Equal(expected, shuffled.ChangeMode(ControlAction.Repeat, current.Loop));
            Assert.Equal(current.Mode, State.ChangeMode(ControlAction.Repeat, current.Loop));
            Assert.Equal(expected, (State with { Mode = "SHUFFLE_NOREPEAT" }).ChangeMode(ControlAction.Repeat, current.Loop));
            Assert.Equal(current.Mode, shuffled.ChangeMode(ControlAction.Shuffle));
            Assert.Equal(current.Loop, shuffled.Loop);
            current = current with { Mode = current.ChangeMode(ControlAction.Repeat) };
            Assert.Equal(current.ChangeMode(ControlAction.Shuffle), shuffled.ChangeMode(ControlAction.Repeat));
        }
        Assert.Equal("NORMAL", current.Mode);
    }

    [Fact]
    public void OnlyAdvertisedActionsAreEnabled()
    {
        Assert.True(State.Can(ControlAction.Pause));
        Assert.False(State.Can(ControlAction.Previous));
        Assert.True(State.Can(ControlAction.Seek));
        Assert.False((State with { DurationMs = null }).Can(ControlAction.Seek));
        Assert.False((State with { Actions = "Seek" }).Can(ControlAction.Seek));
        Assert.False((State with { Mode = null }).Can(ControlAction.Repeat));
        Assert.False((State with { Volume = null }).Can(ControlAction.Volume));
    }
}
