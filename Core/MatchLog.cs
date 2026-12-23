using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SonoLyrics;

// Keep the diagnostic trail in the async lookup context. Only failures reach disk.
internal sealed class MatchLog : IDisposable
{
    private static readonly AsyncLocal<MatchLog?> Current = new();
    private static readonly object FileGate = new();
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly MatchLog? previous = Current.Value;
    private readonly ConcurrentQueue<object> steps = new();
    private readonly long start = Environment.TickCount64;
    private readonly string folder, source, operation;
    private readonly Track? original;

    internal MatchLog(string folder, string source, Track? original, string operation = "automatic")
    {
        this.folder = folder;
        this.source = source;
        this.original = original;
        this.operation = operation;
        Current.Value = this;
    }

    public void Dispose() => Current.Value = previous;
    internal static void Step(string stage, object? detail = null)
    {
        if (Current.Value is { } log && log.steps.Count < 48) log.steps.Enqueue(new { stage, detail });
    }

    internal static object Song(Track t) => new { t.Title, t.Artist, t.Album, t.DurationMs, t.StableId };
    internal static object Error(Exception e) => new
    {
        type = e is OperationCanceledException or TimeoutException ? "timeout" : e.GetType().Name,
        http = (int?)(e as HttpRequestException)?.StatusCode
    };

    internal void Fail(string outcome, Exception? error = null)
    {
        try
        {
            var line = JsonSerializer.SerializeToUtf8Bytes(new
            {
                time = DateTimeOffset.Now, operation, source, outcome, elapsedMs = Environment.TickCount64 - start,
                track = original == null ? null : Song(original), error = error == null ? null : Error(error),
                steps = steps.ToArray()
            }, Json);
            const int limit = 2 * 1024 * 1024;
            if (line.Length >= limit) return;
            lock (FileGate)
            {
                var dir = Directory.CreateDirectory(Path.Combine(folder, "Logs"));
                var path = Path.Combine(dir.FullName, "lyrics-match.jsonl");
                if (File.Exists(path) && new FileInfo(path).Length + line.Length + 1 > limit)
                    File.Move(path, Path.Combine(dir.FullName, "lyrics-match.previous.jsonl"), true);
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                file.Write(line);
                file.WriteByte(10);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            JsonException or NotSupportedException) { /* Diagnostics must not disrupt fallback. */ }
    }
}
