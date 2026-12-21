using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SonoLyrics;

public sealed class LyricsSession(IEnumerable<IProvider> providers, string cachePath, int timeoutMs = 4500)
{
    private record Entry(int Version, string Key, Lyrics Result);
    private readonly object gate = new();
    private CancellationTokenSource? active;
    private long revision;
    private IProvider[] sources = providers.ToArray();
    public void SetSources(IProvider[] next) => Volatile.Write(ref sources, next);
    public Lyrics? Current { get; private set; }

    public async Task ChangeAsync(Track? track)
    {
        using var request = new CancellationTokenSource();
        long ticket;
        lock (gate)
        {
            ticket = ++revision;
            Current = null;
            active?.Cancel();
            active = request;
        }
        try
        {
            if (track is null) return;
            var result = await Task.Run(() => LookupAsync(track, request.Token), request.Token).ConfigureAwait(false);
            lock (gate) if (ticket == revision) Current = result;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            lock (gate) if (ticket == revision) active = null;
        }
    }

    private async Task<Lyrics> LookupAsync(Track track, CancellationToken token)
    {
        bool failed = false;
        foreach (var provider in Volatile.Read(ref sources))
        {
            token.ThrowIfCancellationRequested();
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(provider.Name + "|" + track.Key));
            var path = Path.Combine(cachePath, Convert.ToHexString(hash) + ".json");
            if (provider.CacheAllowed && File.Exists(path))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<Entry>(await File.ReadAllTextAsync(path, token));
                    if (entry is { Version: 1, Result: not null } && entry.Key == track.Key
                        && entry.Result.Source == provider.Name && Valid(entry.Result)) return entry.Result;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(timeoutMs);
            try
            {
                var result = await provider.FindAsync(track, timeout.Token).WaitAsync(timeout.Token);
                token.ThrowIfCancellationRequested();
                if (result.Status == Status.Missing) continue;
                if (!Valid(result)) { failed = true; continue; }
                if (provider.CacheAllowed)
                {
                    try
                    {
                        Directory.CreateDirectory(cachePath);
                        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new Entry(1, track.Key, result)), token);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                return result;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException
                or InvalidDataException or FormatException or JsonException)
            {
                token.ThrowIfCancellationRequested();
                failed = true;
            }
        }
        return new(failed ? Status.Unavailable : Status.Missing);
    }

    private static bool Valid(Lyrics result) => result.Status switch
    {
        Status.Plain => !string.IsNullOrWhiteSpace(result.Text),
        Status.Synced => result.Lines is { Length: > 0 } lines
            && lines.All(l => l is { StartMs: >= 0, Text: not null })
            && lines.SequenceEqual(lines.OrderBy(l => l.StartMs)),
        _ => false
    };
}
