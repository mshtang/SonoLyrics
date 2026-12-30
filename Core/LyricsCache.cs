using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace SonoLyrics;

internal enum Bucket { Misses, Covers, Lyrics, Metadata, Matches, Selections }
internal record Binding(string Source, string Id, Track Original, Track Song, int Score, int? Gap, int Rules = 1)
{
    public string BodyKey => Source + "|" + Id;
}
internal record LocalTitle(string Region, Track Song);
internal record CacheLimits(long Bytes = 495L << 20, int Files = 10000, long Reserved = 5L << 20, int Choices = 5000);
public record CacheStats(bool Enabled, long Bytes, int Songs, int Matches, int Choices, DateTimeOffset? Cleaned,
    string? Warning, int Covers = 0, long Capacity = 500L << 20);

// Only owned subdirectories participate in eviction. All disk operations run on workers.
internal sealed class LyricsCache
{
    private record Entry(string Key, DateTimeOffset Saved, DateTimeOffset Expires,
        Binding? Match = null, Lyrics? Body = null, LocalTitle? Title = null);
    private record Item(Bucket Kind, long Bytes, DateTimeOffset Used, DateTimeOffset Expires, string? Reference);
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly string logFolder, root, disabled, mutexName;
    private readonly TimeProvider clock;
    private readonly CacheLimits limits;
    private readonly object gate = new();
    private readonly Dictionary<string, Item> index = [];
    private readonly Dictionary<string, (Entry Entry, int Size, long Tick)> memory = [];
    private long tick, generation, selectionGeneration;
    private DateTimeOffset? cleaned;
    private volatile string? warning;
    public string? Warning => warning;
    private bool enabled;
    private bool indexed;
    private long stamp;
    private static readonly System.Text.RegularExpressions.Regex OwnedName =
        new(@"^[A-F0-9]{64}\.(?:json|img)(?:\.tmp)?$");
    private const int CoverLimit = 6 << 20;
    private readonly int cluster = 4096;
    private DateTimeOffset Now => clock.GetUtcNow();
    public long Generation => Interlocked.Read(ref generation);
    public long SelectionGeneration => Interlocked.Read(ref selectionGeneration);
    public string? ActiveBody { get; set; }
    public bool Enabled => Volatile.Read(ref enabled);

    public LyricsCache(string folder, TimeProvider? clock = null, CacheLimits? limits = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.limits = limits ?? new();
        logFolder = folder;
        root = Path.GetFullPath(Path.Combine(folder, "Cache", "v1"));
        disabled = Path.Combine(folder, "cache.disabled");
        enabled = !File.Exists(disabled);
        mutexName = "SonoLyrics-" + Hash(root.ToUpperInvariant());
        if (OperatingSystem.IsWindows() && GetDiskFreeSpace(Path.GetPathRoot(root)!, out var sectors, out var bytes, out _, out _))
            cluster = (int)Math.Max(4096, sectors * bytes);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetDiskFreeSpace(string path, out uint sectors, out uint bytes, out uint free, out uint total);

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    private static string Extension(Bucket kind) => kind == Bucket.Covers ? ".img" : ".json";
    private string FileFor(Bucket kind, string key) => Path.Combine(root, kind.ToString(), Hash(key) + Extension(kind));
    private long Size(long length) => Math.Max(1, (length + cluster - 1) / cluster) * cluster;
    private static bool Safe(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    private bool SafeFolder(string path) => Safe(Path.GetDirectoryName(root)!) && Safe(root) && Safe(path);
    private static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or JsonException;

    // Directory timestamps invalidate the in-process index after another instance replaces files.
    private long Stamp() => Enum.GetValues<Bucket>().Aggregate(0L, (n, kind) =>
        HashCode.Combine(n, Directory.GetLastWriteTimeUtc(Path.Combine(root, kind.ToString())).Ticks));

    private bool Mutate(Action action, bool maintenance = false, Action<string>? onError = null)
    {
        lock (gate)
        {
            try
            {
                using var mutex = new Mutex(false, mutexName);
                try { if (!mutex.WaitOne(maintenance ? 2000 : 250)) { warning = "缓存正在使用，请稍后重试。"; onError?.Invoke("mutex-timeout"); return false; } }
                catch (AbandonedMutexException) { indexed = false; }
                try
                {
                    if (maintenance || !indexed || stamp != Stamp()) Scan();
                    action();
                    stamp = Stamp();
                    return true;
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception e) when (StorageError(e))
            {
                indexed = false;
                warning = "缓存目录无法读写，请检查磁盘空间和权限。";
                onError?.Invoke($"{e.GetType().Name}: {e.Message}");
                return false;
            }
        }
    }

    private Entry? ReadFile(string path, Bucket kind) => ReadFile(path, kind, out _);

    private Entry? ReadFile(string path, Bucket kind, out string? reason)
    {
        reason = null;
        try
        {
            if (!File.Exists(path)) { reason = "missing"; return null; }
            if (!SafeFolder(Path.GetDirectoryName(path)!) || !Safe(path)) { reason = "unsafe-reparse-point"; return null; }
            if (new FileInfo(path).Length > 1 << 20) { reason = "entry-too-large"; return null; }
            var e = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(path), Json);
            if (e == null || string.IsNullOrEmpty(e.Key)) { reason = "corrupt"; return null; }
            if (FileFor(kind, e.Key) != path) { reason = "key-mismatch"; return null; }
            if (e.Expires <= Now) { reason = "expired"; return null; }
            if (e.Saved > e.Expires) { reason = "corrupt"; return null; }
            var valid = kind switch
            {
                Bucket.Lyrics when e.Body != null && LyricsSession.Valid(e.Body)
                    && e.Key.StartsWith(e.Body.Source + "|", StringComparison.Ordinal) => e,
                Bucket.Metadata when e.Title?.Song is { Title.Length: > 0, Artist.Length: > 0 } => e,
                Bucket.Matches or Bucket.Selections when e.Match is { Source.Length: > 0, Id.Length: > 0,
                    Song.Title: not null, Original.Title: not null } => e,
                Bucket.Misses => e,
                _ => null
            };
            if (valid == null) reason = "corrupt";
            return valid;
        }
        catch (JsonException) { reason = "corrupt"; return null; }
    }

    private void Scan()
    {
        index.Clear();
        foreach (var kind in Enum.GetValues<Bucket>())
        {
            var dir = Path.Combine(root, kind.ToString());
            if (!Directory.Exists(dir) || !SafeFolder(dir)) continue;
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                if (!OwnedName.IsMatch(Path.GetFileName(path)) || !Safe(path)) continue;
                if (path.EndsWith(Extension(kind) + ".tmp")) { File.Delete(path); continue; }
                if (!path.EndsWith(Extension(kind))) continue;
                var info = new FileInfo(path);
                if (kind == Bucket.Covers)
                {
                    if (!UsableCover(info)) { File.Delete(path); continue; }
                    index[path] = new(kind, Size(info.Length), info.LastWriteTimeUtc, info.LastWriteTimeUtc.AddDays(90), null);
                    continue;
                }
                var entry = ReadFile(path, kind);
                if (entry == null) { File.Delete(path); memory.Remove(path); continue; }
                index[path] = new(kind, Size(info.Length), info.LastWriteTimeUtc, entry.Expires, entry.Match?.BodyKey);
            }
        }
        indexed = true;
    }

    private void Drop(string path)
    {
        if (File.Exists(path) && SafeFolder(Path.GetDirectoryName(path)!) && Safe(path)) File.Delete(path);
        index.Remove(path);
        memory.Remove(path);
    }

    private void Trim(long extra, int count, string? keep = null)
    {
        var regular = index.Where(p => p.Value.Kind != Bucket.Selections).ToArray();
        long bytes = regular.Sum(p => p.Value.Bytes);
        int files = regular.Length;
        if (bytes + extra <= limits.Bytes && files + count <= limits.Files) return;
        var active = ActiveBody is { } key ? FileFor(Bucket.Lyrics, key) : null;
        foreach (var (path, item) in regular.OrderBy(p => p.Value.Expires > Now)
            .ThenBy(p => p.Value.Kind).ThenBy(p => p.Value.Used))
        {
            if (path == keep || path == active) continue;
            Drop(path);
            bytes -= item.Bytes;
            files--;
            if (bytes <= limits.Bytes * 4 / 5 && files <= limits.Files * 4 / 5
                && bytes + extra <= limits.Bytes && files + count <= limits.Files) break;
        }
    }

    public void Clean() => Mutate(() =>
    {
        var active = ActiveBody;
        var references = index.Values.Where(x => x.Reference != null)
            .Select(x => FileFor(Bucket.Lyrics, x.Reference!)).ToHashSet();
        foreach (var path in index.Where(p => p.Value.Kind == Bucket.Lyrics && !references.Contains(p.Key)).Select(p => p.Key).ToArray())
            if (active == null || path != FileFor(Bucket.Lyrics, active)) Drop(path);
        Trim(0, 0);
        cleaned = Now;
    }, true);

    public CacheStats Stats()
    {
        Mutate(() => { });
        lock (gate)
        {
            int Count(Bucket kind) => index.Values.Count(x => x.Kind == kind);
            return new(enabled, index.Values.Sum(x => x.Bytes), Count(Bucket.Lyrics),
                Count(Bucket.Matches), Count(Bucket.Selections), cleaned, warning, Count(Bucket.Covers), limits.Bytes + limits.Reserved);
        }
    }

    public void Clear(bool choices = false, bool? enable = null)
    {
        Interlocked.Increment(ref generation);
        if (choices) Interlocked.Increment(ref selectionGeneration);
        Mutate(() =>
        {
            warning = null;
            if (enable.HasValue)
            {
                if (enable.Value) File.Delete(disabled);
                else File.WriteAllText(disabled, "");
                enabled = enable.Value;
                if (enabled) return;
            }
            memory.Clear();
            foreach (var (path, item) in index.ToArray())
                if (choices || item.Kind != Bucket.Selections) Drop(path);
            cleaned = Now;
        }, true);
    }

    public void Remove(Bucket kind, string key, long? epoch = null) => Mutate(() =>
    {
        if (epoch == null || epoch == Generation) Drop(FileFor(kind, key));
    });
    public void Invalidate() => Interlocked.Increment(ref generation);
    public void ResetMemory() { lock (gate) memory.Clear(); }

    private void Remember(string path, Entry entry, int size)
    {
        if (entry.Body == null) return;
        memory[path] = (entry, size, ++tick);
        while (memory.Count > 20 || memory.Values.Sum(v => v.Size) > 8 << 20)
            memory.Remove(memory.MinBy(x => x.Value.Tick).Key);
    }

    private Entry? Get(Bucket kind, string key) => Get(kind, key, out _, out _);

    private Entry? Get(Bucket kind, string key, out string? reason, out bool fromMemory)
    {
        reason = null;
        fromMemory = false;
        lock (gate)
        {
            if (!enabled && kind != Bucket.Selections) { reason = "cache-disabled"; return null; }
            string path = FileFor(kind, key);
            try
            {
                var cached = memory.GetValueOrDefault(path);
                fromMemory = cached.Entry != null;
                var e = cached.Entry ?? ReadFile(path, kind, out reason);
                if (e == null) { memory.Remove(path); return null; }
                if (e.Key != key) { memory.Remove(path); reason = "key-mismatch"; return null; }
                if (e.Expires <= Now) { memory.Remove(path); reason = "expired"; return null; }
                if (kind == Bucket.Lyrics) Remember(path, e, cached.Entry == null ? (int)new FileInfo(path).Length : cached.Size);
                if (index.TryGetValue(path, out var item))
                {
                    if (item.Used.UtcDateTime.Date < Now.UtcDateTime.Date && SafeFolder(Path.GetDirectoryName(path)!) && Safe(path))
                        File.SetLastWriteTimeUtc(path, Now.UtcDateTime);
                    index[path] = item with { Used = Now };
                }
                return e;
            }
            catch (Exception e) when (StorageError(e)) { reason = $"io-error:{e.GetType().Name}"; return null; }
        }
    }

    private void Put(Bucket kind, Entry entry, long epoch)
    {
        bool choice = kind == Bucket.Selections;
        if (!enabled && !choice)
        {
            LookupLog.RecordCacheWriteFailure(logFolder, kind.ToString(), entry.Key, "cache-disabled");
            return;
        }
        if (epoch != (choice ? SelectionGeneration : Generation))
        {
            LookupLog.RecordCacheWriteFailure(logFolder, kind.ToString(), entry.Key, choice ? "stale-selection-epoch" : "stale-epoch");
            return;
        }
        var data = JsonSerializer.SerializeToUtf8Bytes(entry, Json);
        if (data.Length > 1 << 20)
        {
            LookupLog.RecordCacheWriteFailure(logFolder, kind.ToString(), entry.Key, $"entry-too-large:{data.Length}");
            return;
        }
        Write(kind, entry.Key, data, epoch, entry);
    }

    private bool UsableCover(FileInfo info) => info.Length is > 0 and <= CoverLimit &&
        info.LastWriteTimeUtc > Now.UtcDateTime.AddDays(-90);

    public byte[]? Cover(string key)
    {
        lock (gate)
        {
            if (!enabled) return null;
            var path = FileFor(Bucket.Covers, key);
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || !SafeFolder(info.DirectoryName!) || !Safe(path) || !UsableCover(info)) return null;
                var bytes = File.ReadAllBytes(path);
                if (info.LastWriteTimeUtc.Date < Now.UtcDateTime.Date) File.SetLastWriteTimeUtc(path, Now.UtcDateTime);
                index[path] = new(Bucket.Covers, Size(bytes.Length), Now, Now.AddDays(90), null);
                return bytes;
            }
            catch (Exception e) when (StorageError(e)) { return null; }
        }
    }

    public void SaveCover(string key, byte[] bytes, long epoch)
    {
        if (enabled && bytes.Length is > 0 and <= CoverLimit && Size(bytes.Length) <= limits.Bytes)
            Write(Bucket.Covers, key, bytes, epoch);
    }

    private void Write(Bucket kind, string key, byte[] data, long epoch, Entry? entry = null)
    {
        bool choice = kind == Bucket.Selections;
        string? failure = null;
        Mutate(() =>
        {
            if (epoch != (choice ? SelectionGeneration : Generation))
            {
                failure = choice ? "stale-selection-epoch" : "stale-epoch";
                return;
            }
            if (!enabled && !choice)
            {
                failure = "cache-disabled";
                return;
            }
            string path = FileFor(kind, key);
            var size = Size(data.Length);
            if (!choice) Trim(size, 1, path);
            var entries = index.Values.Where(x => (x.Kind == Bucket.Selections) == choice).ToArray();
            long usedBytes = entries.Sum(x => x.Bytes);
            long byteLimit = choice ? limits.Reserved : limits.Bytes;
            int fileCount = entries.Length + (index.ContainsKey(path) ? 0 : 1);
            int fileLimit = choice ? limits.Choices : limits.Files;
            if (usedBytes + size > byteLimit || fileCount > fileLimit)
            {
                if (choice) warning = "确认记录已满，本次选择未保存。请清理匹配记录。";
                failure = $"quota-exceeded:bytes={usedBytes + size}/{byteLimit},files={fileCount}/{fileLimit}";
                return;
            }
            var dir = Path.GetDirectoryName(path)!;
            var parent = Path.GetDirectoryName(root)!;
            if (Directory.Exists(parent) && !Safe(parent) || Directory.Exists(root) && !Safe(root))
            {
                failure = "unsafe-reparse-point";
                return;
            }
            Directory.CreateDirectory(dir);
            if (!SafeFolder(dir))
            {
                failure = "unsafe-reparse-point";
                return;
            }
            var temp = path + ".tmp";
            try
            {
                using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write)) file.Write(data);
                if (kind == Bucket.Covers) File.SetLastWriteTimeUtc(temp, Now.UtcDateTime);
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp) && Safe(temp)) File.Delete(temp); }
            index[path] = new(kind, size, Now, entry?.Expires ?? Now.AddDays(90), entry?.Match?.BodyKey);
            if (entry != null) Remember(path, entry, data.Length);
        }, onError: reason => failure = reason);
        if (failure != null)
            LookupLog.RecordCacheWriteFailure(logFolder, kind.ToString(), key, failure);
    }

    public Binding? Match(string key, bool manual = false) => Get(manual ? Bucket.Selections : Bucket.Matches, key)?.Match;
    public void SaveMatch(string key, Binding match, bool manual, long epoch) =>
        Put(manual ? Bucket.Selections : Bucket.Matches,
            new(key, Now, manual ? DateTimeOffset.MaxValue : Now.AddDays(90), Match: match), epoch);
    public LocalTitle? Title(string key) => Get(Bucket.Metadata, key)?.Title;
    public void SaveTitle(string key, LocalTitle title, long epoch) =>
        Put(Bucket.Metadata, new(key, Now, Now.AddDays(90), Title: title), epoch);
    public bool Miss(string key) => Get(Bucket.Misses, key) != null;
    public void SaveMiss(string key, int hours, long epoch) =>
        Put(Bucket.Misses, new(key, Now, Now.AddHours(hours)), epoch);
    public Lyrics? Body(string key, out bool stale) => Body(key, out stale, out _, out _);
    public Lyrics? Body(string key, out bool stale, out string? reason, out bool fromMemory)
    {
        var e = Get(Bucket.Lyrics, key, out reason, out fromMemory);
        stale = e != null && Now - e.Saved >= TimeSpan.FromDays(e.Body?.Status == Status.Synced ? 30 : 1);
        return e?.Body;
    }
    public void SaveBody(string key, Lyrics lyrics, long epoch) =>
        Put(Bucket.Lyrics, new(key, Now, Now.AddDays(lyrics.Status == Status.Synced ? 90 : 7), Body: lyrics), epoch);
}
