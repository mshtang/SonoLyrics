using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SonoLyrics;

public sealed class MatchLogTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private string Log => Path.Combine(folder.FullName, "Logs", "lyrics-match.jsonl");
    private static readonly Track Song = new("全世界失眠", "Eason Chan", "反正是我", 249000);
    public void Dispose() => folder.Delete(true);

    private sealed class Stub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "itunes.apple.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var songs = new[] {
                new { id = 1, name = "全世界失眠", artists = new[] { new { name = "陈奕迅" } }, duration = 250000 },
                new { id = 2, name = "全世界失眠 (Live)", artists = new[] { new { name = "陈奕迅" } }, duration = 249000 }
            };
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { code = 200, result = new { songs } }) });
        }
    }

    private sealed class Backup : IProvider
    {
        public string Name => "backup";
        public Task<Lyrics> FindAsync(Track track, CancellationToken token) =>
            Task.FromResult(new Lyrics(Status.Plain, Name, Text: "private lyrics"));
    }

    [Fact]
    public async Task RecordsRejectedCandidatesAndRegionalErrorsEvenWhenBackupSucceeds()
    {
        using var client = new HttpClient(new Stub());
        var session = new LyricsSession([new NetEaseProvider(client), new Backup()], folder.FullName);
        await session.ChangeAsync(Song);
        Assert.Equal("backup", session.Current?.Source);
        var line = Assert.Single(File.ReadAllLines(Log));
        using var parsed = JsonDocument.Parse(line);
        Assert.Equal("网易云音乐", parsed.RootElement.GetProperty("source").GetString());
        Assert.Contains("Eason Chan", line);
        Assert.Contains("title-or-version", line);
        Assert.Contains("\"artist\":1", line);
        Assert.Contains("itunes-error", line);
        Assert.Contains("503", line);
        Assert.DoesNotContain("private lyrics", line);
        await session.ChangeAsync(Song);
        Assert.Contains("cached-query-miss", File.ReadAllLines(Log).Last());
    }

    private sealed class Failing : SearchProvider
    {
        public override string Name => "test";
        public override Task<Candidate[]> SearchAsync(string query, Track? track, CancellationToken token)
        {
            if (track == null) throw new HttpRequestException("secret-token");
            return Task.FromResult<Candidate[]>([new(Name, "13", track, _ => throw new HttpRequestException("secret-token"))]);
        }
    }

    [Fact]
    public async Task DistinguishesLoadFromManualSearchWithoutLoggingSecrets()
    {
        var session = new LyricsSession([new Failing()], folder.FullName);
        await session.ChangeAsync(Song);
        await session.SearchAsync("private query", default);
        var lines = File.ReadAllLines(Log);
        Assert.Equal(2, lines.Length);
        Assert.Contains("load-lyrics", lines[0]);
        Assert.Contains("manual-search", lines[1]);
        Assert.All(lines, line =>
        {
            Assert.Contains("HttpRequestException", line);
            Assert.DoesNotContain("secret-token", line);
            Assert.DoesNotContain("private query", line);
        });
    }

    [Fact]
    public async Task SuccessfulAndCancelledLookupsStayQuietAndLogFailureCannotBreakFallback()
    {
        var session = new LyricsSession([new Backup()], folder.FullName);
        await session.ChangeAsync(Song);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var failing = new LyricsSession([new Failing(), new Backup()], folder.FullName);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => failing.SearchAsync("x", cancelled.Token));
        Assert.False(File.Exists(Log));
        File.WriteAllText(Path.Combine(folder.FullName, "Logs"), "blocked");
        await failing.ChangeAsync(Song);
        Assert.Equal("backup", failing.Current?.Source);
    }

    [Fact]
    public void RotatesFullFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Log)!);
        File.WriteAllBytes(Log, new byte[2 * 1024 * 1024]);
        using var log = new MatchLog(folder.FullName, "test", Song);
        log.Fail("missing");
        Assert.True(File.Exists(Path.Combine(folder.FullName, "Logs", "lyrics-match.previous.jsonl")));
        Assert.Contains("missing", Assert.Single(File.ReadAllLines(Log)));
    }
}
