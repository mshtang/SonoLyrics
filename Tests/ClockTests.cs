using SonoLyrics;

public class ClockTests
{
    [Fact]
    public void TimingOffsetsFollowTheLyricsVersionAndKeepOriginalCues()
    {
        Line[] lines = [new(100, "one", null, [new(100, 0, 3)], 900), new(5000, "two")];
        var lyrics = new Lyrics(Status.Synced, "test", lines);
        var key = LyricTiming.Key(Start.Track!, lyrics);
        Assert.Equal(key, LyricTiming.Key(Start.Track!, lyrics with { Match = "Manual" }));
        Assert.NotEqual(key, LyricTiming.Key(Start.Track!, lyrics with { Source = "other" }));
        Assert.NotEqual(key, LyricTiming.Key(Start.Track! with { Title = "Other" }, lyrics));
        var early = LyricTiming.Shift(lines, -300);
        Assert.NotEqual(key, LyricTiming.Key(Start.Track!, lyrics with { Lines = early }));
        Assert.Equal(-200, early[0].StartMs);
        Assert.Equal(-200, early[0].Syllables![0].StartMs);
        Assert.Equal(600, LyricCursor.GapStart(early, 0));
        Assert.Equal(400, LyricCursor.NextCue(LyricTiming.Shift(lines, 300), -1, 0, true));
        Assert.Same(lines, LyricTiming.Shift(lines, 0));
        Assert.Equal(100, lines[0].Syllables![0].StartMs);
    }

    static readonly Snapshot Start = new(new("A","A","A"), new("One","A","",60000), Transport.Playing, 0, 0);

    [Theory]
    [InlineData(43000, 43080, 47390, 53210, 56080, 58240, 60460)]
    [InlineData(113000, 116980, 122640, 126030, 127900, 130270, 132360)]
    public void WholeSecondSamplesNeverRewindDuringPlayback(int start, params int[] times)
    {
        var lines = times.Select(t => new Line(t, "line")).ToArray();
        var sample = Start with { Track = Start.Track! with { DurationMs = 218181 } };
        for (int phase = 0; phase < 1500; phase += 50)
        {
            var clock = new SyncClock();
            long previous = 0;
            int last = -1;
            for (int elapsed = 0; elapsed <= 21000; elapsed += 50)
            {
                int now = start + phase + elapsed;
                if (elapsed % 1550 == 0)
                    clock.Sample(sample with { PositionMs = now / 1000 * 1000, SampleMs = now });
                var index = clock.LineAt(lines, now);
                Assert.InRange(index, last, last + 1);
                long position = clock.Position(now)!.Value;
                Assert.InRange(position, now - 1000, now);
                if (elapsed > 0) Assert.InRange(position - previous, 0, 100);
                previous = position;
                last = index;
            }
            Assert.Equal(lines.Length - 1, last);
        }
    }

    [Fact]
    public void WholeSecondCorrectionDoesNotMaskSeekPauseOrRestart()
    {
        var clock = new SyncClock();
        clock.Sample(Start with { PositionMs = 47000 });
        clock.Sample(Start with { SampleMs = 1550, PositionMs = 48000 });
        Assert.Equal(48500, clock.Position(1550));
        Assert.Equal(48545, clock.Position(1600));
        clock.Sample(Start with { SampleMs = 3100, PositionMs = 47000 });
        Assert.Equal(47000, clock.Position(3100));
        clock.Sample(Start with { SampleMs = 4600, PositionMs = 49000 }, seek: true);
        Assert.Equal(49000, clock.Position(4600));
        clock.Sample(Start with { SampleMs = 6150, PositionMs = 50000, State = Transport.Paused });
        Assert.Equal(50000, clock.Position(8000));
        clock.Sample(Start with { SampleMs = 8200, PositionMs = 50000 });
        Assert.Equal(50000, clock.Position(8200));
    }

    [Fact]
    public void LateSampleCannotUndoAnAlreadyRenderedLine()
    {
        var clock = new SyncClock();
        clock.Sample(Start with { PositionMs = 47000 });
        Assert.Equal(48540, clock.Position(1540));
        clock.Sample(Start with { SampleMs = 1550, PositionMs = 48000 });
        Assert.Equal(48540, clock.Position(1550));
        Assert.Equal(48545, clock.Position(1600));
    }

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
    public void BoundarySurvivesVerificationAndExpiresWithTheActivePollInterval()
    {
        var clock = new SyncClock();
        Assert.True(clock.Sample(Start, checkMs: 10000));
        clock.SetBoundary(Start with { PositionMs = 1000, SampleMs = 400 }, 10000);
        Assert.Equal(7400, clock.Deadline(500, 8000));
        Assert.False(clock.Sample(Start with { PositionMs = 10000, SampleMs = 10200 }, checkMs: 10000));
        Assert.Equal(10800, clock.Position(10200));
        Assert.Equal(16400, clock.Deadline(10200, 17000));
        Assert.Equal(30800, clock.Position(35000));
        Assert.Null(clock.Deadline(35000, 32000));
        Assert.True(clock.Sample(Start with { PositionMs = 32000, SampleMs = 36000 }));
        Assert.Equal(35000, clock.Position(42000));
    }

    [Fact]
    public void BoundaryIsInvalidatedBySeekPauseAndRegroup()
    {
        var clock = new SyncClock();
        clock.SetBoundary(Start, 10000);
        Assert.True(clock.Sample(Start with { PositionMs = 25000, SampleMs = 3000 }, checkMs: 10000));
        Assert.Equal(25000, clock.Position(3000));
        clock.SetBoundary(Start, 10000);
        Assert.False(clock.Sample(Start with { PositionMs = 2000, SampleMs = 2000, State = Transport.Paused }));
        Assert.Null(clock.Deadline(2100, 2500));
        Assert.True(clock.Sample(Start with { PositionMs = 2000, SampleMs = 5000 }));
        clock.SetBoundary(Start, 10000);
        Assert.True(clock.Sample(Start with { Room = Start.Room with { Coordinator = "B" }, PositionMs = 2000, SampleMs = 2500 }));
        Assert.Equal(2000, clock.Position(2500));
    }

    [Fact]
    public void CueDeadlinesFollowCorrectedClockAndStopAtFreeze()
    {
        var clock = new SyncClock();
        clock.Sample(Start);
        Assert.Equal(1500, clock.Deadline(0, 1500));
        Assert.Equal(2000, clock.Deadline(1570, 2000));
        Assert.Null(clock.Deadline(1570, 3500));
        clock.Sample(Start with { PositionMs = 1300, SampleMs = 1500 });
        Assert.Equal(2250, clock.Deadline(1500, 2150));
        Assert.Equal(1500, clock.Position(1500));
        clock.Sample(Start with { State = Transport.Paused, SampleMs = 1800 });
        Assert.Null(clock.Deadline(1800, 2150));
    }

    [Fact]
    public void CuesCoverIntroSyllablesGapsAndEnd()
    {
        Line[] lines = [new(4000, "ab", Syllables: [new(4000,0,1), new(4300,1,1)], EndMs: 4800),
            new(9000,"last")];
        Assert.Equal(800, LyricCursor.NextCue(lines, -1, 0, true));
        Assert.Equal(4000, LyricCursor.NextCue(lines, -1, 3900, true));
        Assert.Equal(4300, LyricCursor.NextCue(lines, 0, 4000, true));
        Assert.Equal(4800, LyricCursor.NextCue(lines, 0, 4000, false));
        Assert.Equal(5600, LyricCursor.NextCue(lines, 0, 4900, true));
        Assert.Equal(9000, LyricCursor.NextCue(lines, 0, 8900, true));
        lines[0] = lines[0] with { EndMs = 5100 };
        Assert.Equal(5900, LyricCursor.NextCue(lines, 0, 5250, true));
        Assert.Null(LyricCursor.NextCue(lines, 1, 9000, true));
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

