namespace SonoLyrics;

public sealed class SyncClock(int intervalMs = 1500)
{
    private Snapshot? anchor;
    private double correction;
    private double correctionMs = intervalMs;
    private long? lastFrame;
    private long lastFrameAt;
    private bool limitFrames;
    private long validUntil;
    private bool calibrated;

    public bool Sample(Snapshot next, bool seek = false, int? checkMs = null)
    {
        var old = Estimate(next.SampleMs);
        var delta = (old - next.PositionMs) ?? 0;
        bool continuous = !seek && anchor?.State == Transport.Playing && next.State == Transport.Playing
            && anchor.Room.Id == next.Room.Id && anchor.Track?.Key == next.Track?.Key
            && anchor.Room.Coordinator == next.Room.Coordinator
            && next.SampleMs > anchor.SampleMs && next.SampleMs <= validUntil;
        validUntil = next.SampleMs + 2L * (checkMs ?? intervalMs);
        // After observing an actual second boundary, a reading within the same
        // whole-second bucket confirms the clock without shifting its phase.
        if (calibrated && continuous && next.PositionMs % 1000 == 0 && delta is >= -150 and <= 1150)
        {
            anchor = next with { PositionMs = old };
            return false;
        }
        bool lostCalibration = calibrated;
        calibrated = false;
        // Sonos RelTime advances in whole seconds. A 1.5 s poll commonly sees alternating
        // 1 s and 2 s steps. Carry the estimate across polls and ease the residual gradually.
        bool quantized = continuous && anchor!.PositionMs is long prior && next.PositionMs is long current
            && prior % 1000 == 0 && current % 1000 == 0 && current >= prior;
        correctionMs = quantized ? 4d * intervalMs : intervalMs;
        bool smooth = continuous && !lostCalibration && (quantized ? Math.Abs(delta) <= 1000 : Math.Abs(delta) < 500);
        // Bound the sample correction to half a device tick. The display also
        // limits frame-to-frame movement when that bound forces a correction.
        correction = smooth ? Math.Clamp(delta, -500, 500) : 0;
        limitFrames = smooth && quantized;
        if (!limitFrames) lastFrame = null;
        anchor = next;
        return !smooth && next.State == Transport.Playing && next.PositionMs % 1000 == 0;
    }

    public void SetBoundary(Snapshot edge, int checkMs)
    {
        Sample(edge, seek: true, checkMs: checkMs);
        calibrated = true;
    }

    public long? Position(long nowMs)
    {
        var estimate = Project(nowMs);
        lastFrameAt = nowMs;
        lastFrame = anchor?.State == Transport.Playing ? estimate : null;
        return estimate;
    }

    // Predict without advancing the frame limiter. Invert the corrected clock so a
    // late dispatcher callback never shifts the deadlines of subsequent cues.
    public long? Deadline(long nowMs, long positionMs)
    {
        if (anchor?.State != Transport.Playing || anchor.PositionMs == null) return null;
        long low = nowMs, high = validUntil;
        if (high <= low || Project(high) < positionMs) return null;
        while (low < high)
        {
            long mid = low + (high - low) / 2;
            if (Project(mid) < positionMs) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    private long? Project(long nowMs)
    {
        var estimate = Estimate(nowMs);
        if (limitFrames && estimate is long value && lastFrame is long previous && nowMs >= lastFrameAt)
        {
            // Never undo a visible line. Catch up at most 20% faster than playback.
            long elapsed = nowMs - lastFrameAt;
            estimate = Math.Clamp(value, previous, previous + elapsed + elapsed / 5);
        }
        return estimate;
    }

    private long? Estimate(long nowMs)
    {
        if (anchor?.PositionMs is not long position || anchor.State == Transport.Idle) return null;
        if (anchor.State == Transport.Paused) return position;
        var elapsed = Math.Clamp(nowMs, anchor.SampleMs, validUntil) - anchor.SampleMs;
        var estimate = position + elapsed + correction * Math.Max(0, 1 - elapsed / correctionMs);
        return (long)Math.Clamp(estimate, 0, anchor.Track?.DurationMs ?? int.MaxValue);
    }

    // Upper bound gives the final line at a shared timestamp.
    public int LineAt(IReadOnlyList<Line> lines, long nowMs)
    {
        if (Position(nowMs) is not long pos) return -1;
        int low = 0, high = lines.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (lines[mid].StartMs <= pos) low = mid + 1;
            else high = mid;
        }
        return low - 1;
    }
}

public sealed class LyricCursor
{
    public const int InterludeStepMs = 800;

    public static long? GapStart(Line[] lines, int index)
    {
        if (index + 1 >= lines.Length) return null;
        var line = index < 0 ? null : lines[index];
        long end = line == null ? 0 : line.EndMs is int stop && stop > line.StartMs ? stop : line.StartMs + 6000L;
        return lines[index + 1].StartMs - end >= 3000 ? end : null;
    }

    public static long? NextCue(Line[] lines, int index, long position, bool karaoke)
    {
        long? next = index + 1 < lines.Length ? lines[index + 1].StartMs : null;
        if (GapStart(lines, index) is long gap)
        {
            if (position >= gap)
                return Math.Min(next!.Value, position + InterludeStepMs - (position - gap) % InterludeStepMs);
            next = gap;
        }
        if (karaoke && index >= 0 && lines[index].Syllables is { } parts)
            foreach (var part in parts)
                if (part.StartMs > position) return Math.Min(next ?? long.MaxValue, part.StartMs);
        return next;
    }

    private int index = -1;
    public void Reset() => index = -1;

    public bool Advance(SyncClock clock, Line[] lines, long nowMs, out int current, out bool animate)
    {
        current = clock.LineAt(lines, nowMs);
        animate = index >= 0 && current == index + 1;
        if (index == current) return false;
        index = current;
        return true;
    }
}
