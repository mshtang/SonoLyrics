using SonoLyrics;

public class ClockTests
{
    static readonly Snapshot Start = new(new("A","A","A"), new("One","A","",60000), Transport.Playing, 0, 0);

    [Fact]
    public void DriftReplayDisconnectAndRecovery()
    {
        var clock = new SyncClock();
        clock.Sample(Start);
        clock.Sample(Start with { PositionMs = 1300, SampleMs = 1500 });
        Assert.Equal(1500, clock.Position(1500));
        Assert.Equal(2150, clock.Position(2250));
        Assert.Equal(2800, clock.Position(3000));
        Assert.Equal(4300, clock.Position(8000));
        clock.Sample(Start with { PositionMs = 4100, SampleMs = 8000 });
        Assert.Equal(4100, clock.Position(8000));
        clock.Sample(Start with { SampleMs = 8100 });
        Assert.Equal(0, clock.Position(8100));
        clock.Sample(Start with { SampleMs = 8200, PositionMs = 10 }, seek: true);
        Assert.Equal(10, clock.Position(8200));
        clock.Sample(Start with { SampleMs = 8300, PositionMs = 59900 });
        Assert.Equal(60000, clock.Position(8500));
    }

    [Fact]
    public void OnlyAdjacentForwardChangesAnimate()
    {
        var clock = new SyncClock();
        clock.Sample(Start);
        var cursor = new LyricCursor();
        Line[] lines = [new(0,"one"), new(150,"two"), new(250,"three"), new(300,"four")];
        Assert.True(cursor.Advance(clock, lines, 0, out _, out var smooth));
        Assert.False(smooth);
        Assert.False(cursor.Advance(clock, lines, 50, out _, out _));
        Assert.True(cursor.Advance(clock, lines, 150, out _, out smooth));
        Assert.True(smooth);
        Assert.True(cursor.Advance(clock, lines, 300, out var index, out smooth));
        Assert.False(smooth);
        Assert.Equal(3, index);
        Assert.True(cursor.Advance(clock, lines, 0, out _, out smooth));
        Assert.False(smooth);
    }
}

