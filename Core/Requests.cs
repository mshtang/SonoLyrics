using System.Collections.Concurrent;

namespace SonoLyrics;

// Process-local counters, without titles, identifiers or search terms.
public static class Requests
{
    private static readonly ConcurrentDictionary<string, long> totals = new();
    internal static void Count(string operation)
    {
        totals.AddOrUpdate(operation, 1, (_, n) => n + 1);
        LookupLog.CountRequest(operation);
    }
    public static IReadOnlyDictionary<string, long> Snapshot() => new Dictionary<string, long>(totals);
}
