namespace SonoLyrics;

public sealed class SyncClock(int intervalMs = 1500)
{
    private Snapshot? anchor;
    private double correction;

    public void Sample(Snapshot next, bool seek = false)
    {
        var old = Position(next.SampleMs);
        var delta = (old - next.PositionMs) ?? 0;
        correction = !seek && anchor?.State == Transport.Playing && next.State == Transport.Playing
            && anchor.Room.Id == next.Room.Id && anchor.Track?.Key == next.Track?.Key
            && next.SampleMs - anchor.SampleMs <= 2 * intervalMs && Math.Abs(delta) < 500
            ? delta : 0;
        anchor = next;
    }

    public long? Position(long nowMs)
    {
        if (anchor?.PositionMs is not long position || anchor.State == Transport.Idle) return null;
        if (anchor.State == Transport.Paused) return position;
        var elapsed = Math.Clamp(nowMs - anchor.SampleMs, 0, 2L * intervalMs);
        var estimate = position + elapsed + correction * Math.Max(0, 1 - elapsed / (double)intervalMs);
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
