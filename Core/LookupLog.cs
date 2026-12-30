using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SonoLyrics;

// Single structured diagnostic log written to <cachePath>\Logs\lyrics-lookup.jsonl.
internal sealed class LookupLog : IDisposable
{
    private static readonly AsyncLocal<LookupLog?> Current = new();
    private static readonly object FileGate = new();
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly LookupLog? previous = Current.Value;
    private readonly long start = Environment.TickCount64;
    private readonly string folder;
    private readonly string operation;
    private readonly Track? track;
    private readonly string? identityKey;

    private readonly ConcurrentQueue<object> cacheAttempts = new();
    private readonly ConcurrentQueue<object> itunesReturns = new();
    private readonly ConcurrentQueue<object> neteaseQueries = new();
    private readonly ConcurrentQueue<object> matching = new();
    private readonly ConcurrentQueue<object> steps = new();
    private readonly ConcurrentQueue<object> errors = new();
    private readonly ConcurrentQueue<object> cacheWriteFailures = new();
    private readonly ConcurrentDictionary<string, int> requests = new(StringComparer.Ordinal);

    private volatile string? itunesRegionQuery;
    private volatile object? cachedMetadata;
    private volatile bool cacheHit;
    private volatile string? cacheLayer;
    private volatile bool cacheStale;
    private volatile string? cacheReason;
    private volatile object? matchResult;
    private int flushed;

    internal LookupLog(string folder, Track? track, string? identityKey = null, string operation = "playback")
    {
        this.folder = folder;
        this.track = track;
        this.identityKey = identityKey;
        this.operation = operation;
        Current.Value = this;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref flushed, 1) == 0)
            Flush();
        Current.Value = previous;
    }

    internal static object Error(Exception e) => new
    {
        type = e is OperationCanceledException or TimeoutException ? "timeout" : e.GetType().Name,
        http = (int?)(e as HttpRequestException)?.StatusCode
    };

    internal static void CountRequest(string operation)
    {
        if (Current.Value is { } log)
            log.requests.AddOrUpdate(operation, 1, (_, n) => n + 1);
    }

    internal static void Step(string stage, object? detail = null)
    {
        if (Current.Value is { } log && log.steps.Count < 48)
            log.steps.Enqueue(new { stage, detail });
    }

    internal static void RecordError(string source, Exception error)
    {
        if (Current.Value is { } log)
            log.errors.Enqueue(new { source, error = Error(error) });
    }

    internal static void RecordCacheHit(string layer, bool stale, string? source = null, string? id = null)
    {
        if (Current.Value is not { } log) return;
        log.cacheHit = true;
        log.cacheLayer = layer;
        log.cacheStale = stale;
        log.cacheReason = null;
        log.cacheAttempts.Enqueue(new { source, id, layer, hit = true, stale, reason = (string?)null });
    }

    internal static void RecordCacheMiss(string source, string reason, string? id = null)
    {
        if (Current.Value is not { } log) return;
        if (!log.cacheHit && log.cacheReason == null) log.cacheReason = reason;
        log.cacheAttempts.Enqueue(new { source, id, hit = false, reason });
    }

    internal static void RecordCachedMetadata(string region, Track song)
    {
        if (Current.Value is { } log)
            log.cachedMetadata = new { region, song = Song(song) };
    }

    internal static void RecordItunesRegionQuery(string url)
    {
        if (Current.Value is { } log && log.itunesRegionQuery == null)
            log.itunesRegionQuery = url;
    }

    internal static void RecordItunesReturn(string country, string method, string? query, string outcome,
        int? count = null, Track? song = null, Exception? error = null, object? detail = null)
    {
        if (Current.Value is not { } log) return;
        log.itunesReturns.Enqueue(new
        {
            country,
            method,
            query,
            outcome,
            count,
            track = song == null ? null : Song(song),
            error = error == null ? null : Error(error),
            detail
        });
    }

    internal static void RecordNetEaseQuery(string query, string url)
    {
        if (Current.Value is { } log)
            log.neteaseQueries.Enqueue(new { query, url });
    }

    internal static void RecordMatch(Track target, string[] titleKeys, string version, string[] artistKeys,
        string albumKey, int total, int accepted, Candidate? best, int? gap, IDictionary<string, int> rejected,
        object[]? rejectedExamples = null)
    {
        if (Current.Value is not { } log) return;
        log.matching.Enqueue(new
        {
            target = Song(target),
            titleKeys,
            version,
            artistKeys,
            albumKey,
            durationMs = target.DurationMs,
            total,
            accepted,
            best = best == null ? null : new
            {
                best.Source,
                best.Id,
                best.Score,
                gap,
                best.Timed,
                song = Song(best.Song)
            },
            rejected = rejected.Count == 0 ? null : new Dictionary<string, int>(rejected),
            examples = rejectedExamples is { Length: > 0 } ? rejectedExamples : null
        });
    }

    internal static void RecordCacheWriteFailure(string folder, string bucket, string key, string reason)
    {
        if (Current.Value is { } log)
        {
            log.cacheWriteFailures.Enqueue(new { bucket, key, reason });
            return;
        }
        WriteLine(folder, new
        {
            time = DateTimeOffset.Now,
            operation = "cache-write-fail",
            bucket,
            key,
            reason
        });
    }

    internal static void RecordManualSearchFailure(string folder, string source, Track? playing,
        string outcome, Exception? error = null)
    {
        WriteLine(folder, new
        {
            time = DateTimeOffset.Now,
            operation = "manual-search",
            source,
            outcome,
            track = playing == null ? null : Song(playing),
            error = error == null ? null : Error(error)
        });
    }

    internal void SetResult(string status, string lyricStatus, string? source, string mode,
        string? selectedId = null, int? score = null, string? match = null, string? reason = null)
    {
        matchResult = new { status, lyricStatus, source, mode, selectedId, score, match, reason };
    }

    internal void SetCancelled()
    {
        if (matchResult == null)
            matchResult = new { status = "fail", lyricStatus = "Cancelled", source = (string?)null, mode = "cancelled", selectedId = (string?)null, score = (int?)null, match = (string?)null, reason = "cancelled" };
    }

    internal static object Song(Track t) => new { t.Title, t.Artist, t.Album, t.DurationMs, t.StableId };

    private void Flush()
    {
        var reqs = new Dictionary<string, int>(requests, StringComparer.Ordinal);
        int totalRequests = reqs.Values.Sum();
        var payload = new
        {
            time = DateTimeOffset.Now,
            operation,
            elapsedMs = Environment.TickCount64 - start,
            sonosMetadata = track == null ? null : new
            {
                track.Title,
                track.Artist,
                track.Album,
                track.DurationMs,
                track.StableId,
                identityKey
            },
            cache = new
            {
                hit = cacheHit,
                layer = cacheLayer,
                stale = cacheStale,
                reason = cacheHit ? null : cacheReason,
                attempts = cacheAttempts.ToArray()
            },
            itunesRegionQuery,
            cachedMetadata,
            itunesReturns = itunesReturns.ToArray(),
            neteaseQueries = neteaseQueries.ToArray(),
            matching = matching.ToArray(),
            steps = steps.ToArray(),
            errors = errors.ToArray(),
            matchResult = matchResult ?? new
            {
                status = "fail",
                lyricStatus = "Unknown",
                source = (string?)null,
                mode = "none",
                selectedId = (string?)null,
                score = (int?)null,
                match = (string?)null,
                reason = "unfinished"
            },
            networkRequests = new { total = totalRequests, byOperation = reqs },
            cacheWriteFailures = cacheWriteFailures.ToArray()
        };
        WriteLine(folder, payload);
    }

    private static void WriteLine(string folder, object payload)
    {
        try
        {
            var line = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
            const int limit = 2 * 1024 * 1024;
            if (line.Length >= limit) return;
            lock (FileGate)
            {
                var dir = Directory.CreateDirectory(Path.Combine(folder, "Logs"));
                var path = Path.Combine(dir.FullName, "lyrics-lookup.jsonl");
                if (File.Exists(path) && new FileInfo(path).Length + line.Length + 1 > limit)
                    File.Move(path, Path.Combine(dir.FullName, "lyrics-lookup.previous.jsonl"), true);
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                file.Write(line);
                file.WriteByte(10);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            JsonException or NotSupportedException) { /* Diagnostics must not disrupt playback. */ }
    }
}
