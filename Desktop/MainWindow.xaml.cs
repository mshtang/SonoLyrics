using Microsoft.UI.Windowing;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using Windows.Graphics;

namespace SonoLyrics;

public sealed partial class MainWindow : Window
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "SonoLyrics");
    private static readonly string Settings = Path.Combine(Folder, "window.json");
    private record Preferences(int Width, int Height, bool Pinned, string? RoomName, Appearance? Style = null,
        StripBounds? Strip = null, int StripBackground = 35, int StripFont = 100, bool StripMotion = false);
    private readonly LyricsSession lyrics = new([], Folder);
    private readonly Playback playback;
    private readonly SonosSource sonos;
    private readonly SyncClock clock = new();
    private readonly LyricCursor cursor = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer cueTimer = new();
    private readonly SolidColorBrush normal = new(Windows.UI.Color.FromArgb(255, 164, 182, 183));
    private readonly SolidColorBrush active = new(Windows.UI.Color.FromArgb(255, 144, 249, 216));
    private bool updating, busy, refresh, connected;
    private long nextPoll;
    private long lastPoll;
    private bool notified;
    private CancellationTokenSource? calibrating;
    private bool needsBoundary;
    private bool slowChecks;
    private Room[] choices = [];
    private string? roomName;
    private Snapshot? snapshot;
    private Lyrics? displayed;
    private OriginalCredits? credits;
    private CancellationTokenSource? creditsRequest;
    private Track? creditsSong;
    private Lyrics? creditsLyrics;
    private int highlighted = -1;
    private readonly OverlappedPresenter presenter;
    public IRelayCommand Rediscover { get; }

    public MainWindow()
    {
        Rediscover = new RelayCommand(Refresh);
        InitializeComponent();
        normalBackground = Root.Background;
        MiniLine.Loaded += (_, _) => AddTextShadow(LineShadow, MiniLine);
        MiniNext.Loaded += (_, _) => AddTextShadow(NextShadow, MiniNext);
        Closed += (_, _) =>
        {
            stripSettings?.Close();
            StopBackgroundMotion();
            acrylic?.Dispose();
        };
        Directory.CreateDirectory(Folder);
        var dispatcher = DispatcherQueue;
        sonos = new(() => dispatcher.TryEnqueue(OnPlaybackEvent));
        playback = new(sonos, Path.Combine(Folder, "room.txt"), lyrics);
        presenter = (OverlappedPresenter)AppWindow.Presenter;
        InitializeView();
        cueTimer.Tick += (_, _) => ScheduleCue();
#if LAYOUT_CHECK
        Root.Loaded += async (_, _) =>
        {
            try { await CaptureLayouts(); }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "layout-error.txt"), error.ToString());
                Environment.Exit(1);
            }
        };
        return;
#else
        Preferences prefs = new(510, 680, true, null);
        try
        {
            if (File.Exists(Settings))
                prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Settings)) ?? prefs;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        stripBounds = prefs.Strip;
        stripBackground = Math.Clamp(prefs.StripBackground, 1, 100);
        stripFont = Math.Clamp(prefs.StripFont, 10, 100);
        stripMotion = prefs.StripMotion;
        style = prefs.Style ?? new();
        roomName = prefs.RoomName;
        Pin.IsChecked = presenter.IsAlwaysOnTop = prefs.Pinned;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(area.Width, Math.Max(340, prefs.Width));
        int height = Math.Min(area.Height, Math.Max(380, prefs.Height));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));
        Closed += async (_, _) =>
        {
            timer.Stop();
            cueTimer.Stop();
            motion.Stop();
            ClosePicker();
            lifetime.Cancel();
            UpdateKeepAwake();
            _ = lyrics.ChangeAsync(null);
            Save();
            await sonos.DisposeAsync();
        };
        timer.Tick += (_, _) => Tick();
        Root.Loaded += async (_, _) =>
        {
            await LoadSources();
            _ = lyrics.MaintainAsync(lifetime.Token);
            if (!lifetime.IsCancellationRequested) { timer.Start(); Tick(); }
        };
#endif
    }

    private void Save()
    {
        if (minimal) RememberStrip();
        var size = minimal || fullscreen || presenter.State != OverlappedPresenterState.Restored ? restoredSize : AppWindow.Size;
        try
        {
            File.WriteAllText(Settings, JsonSerializer.Serialize(
                new Preferences(size.Width, size.Height, presenter.IsAlwaysOnTop, roomName, style, stripBounds,
                    stripBackground, stripFont, stripMotion)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void TogglePin(object sender, RoutedEventArgs e)
    {
        presenter.IsAlwaysOnTop = Pin.IsChecked == true;
        Save();
    }

    private void Refresh()
    {
        calibrating?.Cancel();
        refresh = true;
        nextPoll = 0;
    }

    private void OnPlaybackEvent()
    {
        if (lifetime.IsCancellationRequested || playback.Selected == null) return;
        // A notification during a non-cancellable read needs one trailing read.
        notified = true;
        calibrating?.Cancel();
        nextPoll = Math.Min(nextPoll, lastPoll + 200);
        if (!busy && Environment.TickCount64 >= nextPoll) _ = Poll();
    }

    private void ChooseRoom(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Rooms.SelectedIndex < 0) return;
        var room = choices[Rooms.SelectedIndex];
        calibrating?.Cancel();
        playback.Select(room.Id);
        roomName = room.Name;
        Save();
        snapshot = null;
        UpdateArtwork(null);
        nextPoll = 0;
        connected = false;
        ShowLyrics(null);
        Tick();
    }

    private async Task Poll()
    {
        busy = true;
        bool eventRead = notified;
        notified = false;
        var force = refresh;
        refresh = false;
        var selected = playback.Selected;
        lastPoll = Environment.TickCount64;
        try
        {
            await Task.Run(() => playback.PollAsync(lifetime.Token, force));
            if (lifetime.IsCancellationRequested || selected != playback.Selected) return;
            connected = !playback.Offline;
            bool transitioning = sonos.RawState == "TRANSITIONING";
            // A missed transport change can indicate an expired callback route even
            // if the device still holds a subscription. Re-establish it on the next read.
            if (slowChecks && !eventRead && !notified && !force && !transitioning && connected &&
                snapshot != null && playback.Current is { } current &&
                (current.Track?.Key != snapshot.Track?.Key || current.State != snapshot.State ||
                 current.Room.Coordinator != snapshot.Room.Coordinator))
                sonos.ResetEvents();
            slowChecks = connected && !transitioning && sonos.EventsReady;
            int interval = playback.CheckInterval(slowChecks, transitioning);
            if (!Rooms.IsDropDownOpen && (!choices.SequenceEqual(playback.Rooms) || selected != null && Rooms.SelectedIndex < 0))
            {
                updating = true;
                choices = playback.Rooms;
                Rooms.ItemsSource = choices.Select(r => r.Name).ToArray();
                Rooms.SelectedIndex = Array.FindIndex(choices, r => r.Id == selected);
                Rooms.PlaceholderText = selected == null ? "选择房间" : (roomName ?? "上次的房间") + " · 离线";
                updating = false;
            }
            if (playback.Current is { } sample && !ReferenceEquals(snapshot, sample))
            {
                bool changed = snapshot?.Track?.Key != sample.Track?.Key;
                bool timingChanged = snapshot?.PositionMs.HasValue != sample.PositionMs.HasValue;
                snapshot = sample;
                UpdateArtwork(sample.Track == null ? null : sample.Artwork);
                if (changed) Fade(Header);
                needsBoundary = clock.Sample(sample, checkMs: Math.Max(1500, interval))
                    || (needsBoundary && sample.State == Transport.Playing);
                if (ReferenceEquals(displayed, lyrics.Current))
                {
                    if (timingChanged && !changed) ResumeFollow(this, new());
                    else ScheduleCue();
                }
            }
            nextPoll = refresh ? 0 : lastPoll + interval;
            if (notified && connected) nextPoll = Math.Min(nextPoll, lastPoll + 200);
            Tick();
            if (connected && needsBoundary && !refresh && !notified && snapshot is { } start)
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                calibrating = request;
                var edge = await Task.Run(() => sonos.FindBoundaryAsync(start, request.Token));
                calibrating = null;
                // Initial subscription notifications often interrupt the first burst.
                // Retry on the trailing full read, but don't keep probing a stalled stream.
                needsBoundary = request.IsCancellationRequested;
                if (!request.IsCancellationRequested && ReferenceEquals(snapshot, start) && edge != null)
                {
                    clock.SetBoundary(edge, interval);
                    ScheduleCue();
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { busy = false; }
    }

    private async Task UpdateCreditsAsync(Track? song, Lyrics? result)
    {
        creditsRequest?.Cancel();
        creditsSong = song;
        creditsLyrics = result;
        credits = null;
        if (song == null || result?.Status is not (Status.Synced or Status.Plain)) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        creditsRequest = request;
        try
        {
            var value = await lyrics.OriginalCreditsAsync(song, result, request.Token);
            if (!request.IsCancellationRequested && snapshot?.Track == song && ReferenceEquals(result, lyrics.Current))
                credits = value;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or HttpRequestException or JsonException or ArgumentException)
        {
            // Optional display metadata must not interrupt playback.
        }
        finally { if (creditsRequest == request) creditsRequest = null; }
    }

    private void Tick()
    {
        UpdateKeepAwake();
        // A button can capture the pointer and swallow the final exit event.
        if (minimal && hovering && GetCursorPos(out var mouse)) CheckStripExit(mouse);
        long now = Environment.TickCount64;
        if (slowChecks && !sonos.EventsReady) nextPoll = Math.Min(nextPoll, lastPoll + 1500);
        if (!busy && now >= nextPoll) _ = Poll();
        var song = snapshot?.Track;
        if (!minimal) UpdatePicker(song);
        var result = song == null ? null : lyrics.Current;
        if (!ReferenceEquals(displayed, result))
        {
            ShowLyrics(result);
            ScheduleCue();
        }
        var position = song == null ? null : clock.Position(Environment.TickCount64);
        var status = playback.Offline ? "断线重连中…" :
            !connected ? "正在连接…" : choices.Length == 0 ? "未找到设备" :
            playback.Selected == null ? "请选择房间" : song == null ? "房间空闲" :
            snapshot?.State == Transport.Paused ? "已暂停" : "正在播放";
        var kind = result?.Status switch
        {
            Status.Synced => position == null ? "纯文本 · 进度未知" : "同步歌词",
            Status.Plain => "纯文本",
            Status.Unavailable => "歌词数据源不可用",
            Status.Instrumental => "纯音乐",
            Status.Missing => "暂无歌词",
            _ => "歌词加载中…"
        };
        var forDisplay = useSonosCredits ? null : result;
        if (creditsSong != song || !ReferenceEquals(creditsLyrics, forDisplay))
            _ = UpdateCreditsAsync(song, forDisplay);
        var title = credits?.Title ?? song?.Title;
        Song.Text = song == null ? "SonoLyrics" : string.IsNullOrEmpty(title) ? "未知曲目" : title;
        Artist.Text = credits?.Artist ?? song?.Artist ?? "";
        Album.Text = credits?.Album ?? song?.Album ?? "";
        EmptySong.Text = Song.Text;
        EmptyArtist.Text = Artist.Text;
        Shade.Opacity = snapshot?.State == Transport.Paused ? .22 : 0;
        UpdateChrome();
        if (lyrics.MatchWarning != null) kind = lyrics.MatchWarning;
        if (lyrics.Pending != null) kind = "选择歌词";
        Message.Text = song == null ? status : kind;
        RenderStrip(position);
        State.Text = song == null ? status : string.Join("  ·  ",
            new[] { status == "正在播放" ? null : status, kind, result?.Source }.Where(s => !string.IsNullOrEmpty(s)));
        Time.Text = song == null ? "" : Format(position);
        Duration.Text = song == null ? "" : Format(song.DurationMs);
        Progress.Value = song?.DurationMs is > 0 ? Math.Clamp(100d * (position ?? 0) / song.DurationMs.Value, 0, 100) : 0;
    }

    private static string Format(long? ms) => ms is long t ? $"{t / 60000}:{t / 1000 % 60:00}" : "--:--";

    private void ScheduleCue()
    {
        cueTimer.Stop();
        if (lifetime.IsCancellationRequested || displayed?.Lines is not { Length: > 0 } lines) return;
        long now = Environment.TickCount64;
        if (cursor.Advance(clock, lines, now, out int index, out bool smooth)) SetCurrent(index, smooth);
        var position = clock.Position(now);
        UpdateTiming(position);
        if (browsing || position == null ||
            LyricCursor.NextCue(lines, index, position.Value, style.Karaoke) is not long next ||
            clock.Deadline(now, next) is not long due) return;
        cueTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, due - Environment.TickCount64));
        cueTimer.Start();
    }

}

