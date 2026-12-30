using System.Security.Cryptography;
using System.Text.Json;

namespace SonoLyrics;

public static class LyricTiming
{
    public const int Limit = 10000;

    public static Line[] Shift(Line[] lines, int ms) => ms == 0 ? lines : lines.Select(line => line with
    {
        StartMs = line.StartMs + ms,
        EndMs = line.EndMs + ms,
        Syllables = line.Syllables?.Select(part => part with { StartMs = part.StartMs + ms }).ToArray()
    }).ToArray();

    // Match labels differ between automatic and manual selections of the same lyrics.
    public static string Key(Track track, Lyrics lyrics) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { track.Key, lyrics.Source, lyrics.Lines })));
}
