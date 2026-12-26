namespace SonoLyrics.Tests;

public class ControlTests
{
    private static readonly ControlState State = new("A", false, "Play, Pause,Next, X_DLNA_SeekTime",
        "NORMAL", 7, false, 180000, "track");

    [Fact]
    public void CoordinatorOfTwoRoomsIsAlsoGrouped()
    {
        Assert.True(ControlState.IsGrouped("A", "A", ["A", "B"]));
        Assert.True(ControlState.IsGrouped("A", "B", ["A"]));
        Assert.False(ControlState.IsGrouped("A", "A", ["A"]));
        var grouped = State with { Grouped = true };
        Assert.Equal([ControlAction.Volume, ControlAction.Mute],
            Enum.GetValues<ControlAction>().Where(grouped.Can).ToArray());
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
