namespace SonoLyrics.Tests;

public class QueuePlaybackTests
{
    private const string Radio = "x-sonosapi-radio:station";
    private const string Queue = "x-rincon-queue:room#0";
    private sealed class Player : IQueuePlayer
    {
        public readonly List<string> Writes = [];
        public string Uri = Radio;
        public string Items = "<DIDL-Lite><item><res>x-sonos-http:song?sid=204&amp;sn=9</res></item></DIDL-Lite>";
        public Action? AfterAdd;
        public bool FailAdd, FailSwitch, GroupChanged;
        public Task<string> Source() => Task.FromResult(Uri);
        public Task VerifyGroup() => GroupChanged ? throw new InvalidOperationException() : Task.CompletedTask;
        public Task<(string, uint)> Position() => Uri == Queue
            ? Task.FromResult(("x-sonos-http:active?sid=204&sn=8", 4u))
            : throw new InvalidOperationException("Radio has no queue position");
        public Task<string> QueueItems() => Task.FromResult(Items);
        public Task<string?> Favorites() => Task.FromResult<string?>(null);
        public Task<uint> Add(string uri, string metadata, uint index, bool next)
        {
            if (FailAdd) throw new IOException();
            Writes.Add($"add {AppleQueue.Serial(uri)} {index} {next}");
            AfterAdd?.Invoke();
            return Task.FromResult(17u);
        }
        public Task Switch(string uri)
        {
            Writes.Add("switch " + uri);
            if (FailSwitch) throw new IOException();
            Uri = uri;
            return Task.CompletedTask;
        }
        public Task Seek(uint track) { Writes.Add("seek " + track); return Task.CompletedTask; }
        public Task Play() { Writes.Add("play"); return Task.CompletedTask; }
        public Task<QueueResult> Run(QueueAction action = QueueAction.Now, string? consent = Radio,
            CancellationToken token = default) =>
            SonosSource.QueueAsync(this, "room", new(42, "Song", "Artist", null, null), action, token, consent);
    }

    [Fact]
    public async Task RadioUsesStoredQueueAccountAndActualSlot()
    {
        var player = new Player();
        Assert.Equal(QueueResult.Done, await player.Run());
        Assert.Equal(["add 9 0 False", "switch " + Queue, "seek 17", "play"], player.Writes);
    }

    [Fact]
    public async Task OrdinaryQueueStillInsertsAfterCurrentSong()
    {
        var player = new Player { Uri = Queue };
        Assert.Equal(QueueResult.Done, await player.Run(consent: null));
        Assert.Equal(["add 8 5 True", "seek 17", "play"], player.Writes);
    }

    [Theory]
    [InlineData(Radio, QueueAction.Next, Radio)]
    [InlineData(Radio, QueueAction.Last, Radio)]
    [InlineData(Radio, QueueAction.Now, null)]
    [InlineData("x-sonosapi-radio:changed", QueueAction.Now, Radio)]
    [InlineData(Queue, QueueAction.Now, Radio)]
    [InlineData("x-sonos-htastream:tv", QueueAction.Now, null)]
    public async Task RequiresMatchingConsent(string source, QueueAction action, string? consent)
    {
        var player = new Player { Uri = source };
        Assert.Equal(QueueResult.Unsupported, await player.Run(action, consent));
        Assert.Empty(player.Writes);
    }

    [Fact]
    public async Task NoAccountOrAddFailureLeavesStationAlone()
    {
        var player = new Player { Items = "<DIDL-Lite/>" };
        Assert.Equal(QueueResult.NoAccount, await player.Run());
        Assert.Empty(player.Writes);
        player = new Player { FailAdd = true };
        await Assert.ThrowsAsync<IOException>(() => player.Run());
        Assert.Empty(player.Writes);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("group")]
    [InlineData("cancel")]
    [InlineData("switch")]
    public async Task StopsAfterPartialSuccess(string failure)
    {
        using var cancel = new CancellationTokenSource();
        var player = new Player();
        player.AfterAdd = () =>
        {
            if (failure == "source") player.Uri = "x-sonosapi-radio:other";
            if (failure == "group") player.GroupChanged = true;
            if (failure == "cancel") cancel.Cancel();
            if (failure == "switch") player.FailSwitch = true;
        };
        Assert.Equal(QueueResult.AddedOnly, await player.Run(token: cancel.Token));
        Assert.Equal(failure == "switch" ? 2 : 1, player.Writes.Count);
        Assert.NotEqual(Queue, player.Uri);
    }
}
