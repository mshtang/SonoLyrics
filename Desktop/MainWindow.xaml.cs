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
        StripBounds? Strip = null, int StripBackground = 35, int StripFont = 100, bool StripMotion = false,
        string? Language = null, bool AllowControls = true, bool LineSeek = true, bool MediaKeys = true);
    private LocalizationService Ui { get; set; }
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
    private bool busy, refresh, connected;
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
        Preferences prefs = new(510, 680, true, null);
#if !LAYOUT_CHECK
        try
        {
            if (File.Exists(Settings))
                prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Settings)) ?? prefs;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
#endif
        Ui = new(prefs.Language);
        Rediscover = new RelayCommand(Refresh);
        InitializeComponent();
        foreach (var tag in LocalizationService.Supported)
        {
            var item = new MenuFlyoutItem { Tag = tag, Text = new LocalizationService(tag).NativeName };
            item.Click += ChangeLanguage;
            LanguageMenu.Items.Add(item);
        }
        RoomLabel.Text = Ui.ChooseRoom;
        normalBackground = Root.Background;
        MiniLine.Loaded += (_, _) => AddTextShadow(LineShadow, MiniLine);
        MiniNext.Loaded += (_, _) => AddTextShadow(NextShadow, MiniNext);
        Closed += (_, _) =>
        {
            UpdateStripTaskbarHook(false);
            stripSettings?.Close();
            StopBackgroundMotion();
            acrylic?.Dispose();
        };
        Directory.CreateDirectory(Folder);
        var dispatcher = DispatcherQueue;
        sonos = new(() => dispatcher.TryEnqueue(OnPlaybackEvent));
        InitializeControls(prefs);
        playback = new(sonos, Path.Combine(Folder, "room.txt"), lyrics);
        presenter = (OverlappedPresenter)AppWindow.Presenter;
        InitializeView();
        cueTimer.Tick += (_, _) => ScheduleCue();
        AppWindow.Closing += (_, args) =>
        {
            if (shutdownComplete) return;
            args.Cancel = true;
            BeginShutdown();
        };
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
        stripBounds = prefs.Strip;
        stripBackground = Math.Clamp(prefs.StripBackground, 1, 100);
        stripFont = Math.Clamp(prefs.StripFont, 10, 100);
        stripMotion = prefs.StripMotion;
        style = prefs.Style ?? new();
        if (style.LyricFont is string name && !LyricFonts().Contains(name))
            style = style with { LyricFont = null };
        roomName = prefs.RoomName;
        Pin.IsChecked = presenter.IsAlwaysOnTop = prefs.Pinned;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var min = UpdateWindowMinimum();
        int width = Math.Clamp(prefs.Width, min.Width, area.Width);
        int height = Math.Clamp(prefs.Height, min.Height, area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));
        timer.Tick += (_, _) => Tick();
        Root.Loaded += async (_, _) =>
        {
            await LoadSources();
            _ = lyrics.MaintainAsync(lifetime.Token);
            if (!lifetime.IsCancellationRequested) { timer.Start(); Tick(); }
        };
#endif
    }

    private bool shutdownComplete;

    private async void BeginShutdown()
    {
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        timer.Stop();
        cueTimer.Stop();
        motion.Stop();
        ClosePicker();
        UpdateKeepAwake();
        _ = lyrics.ChangeAsync(null);
#if !LAYOUT_CHECK
        Save();
#endif
        Root.IsHitTestVisible = false;
        var cleanup = sonos.DisposeAsync().AsTask();
        // Let the cancellable Closing event return before closing the window ourselves.
        await Task.Yield();
        await Task.WhenAny(cleanup, Task.Delay(TimeSpan.FromSeconds(3)));
        shutdownComplete = true;
        Close();
    }

    private string RoomPlaceholder() => playback.Selected == null ? Ui.ChooseRoom : (roomName ?? Ui.LastRoom) + Ui.Offline;

    private void UpdateRoomLabel() =>
        RoomLabel.Text = choices.FirstOrDefault(r => r.Id == playback.Selected)?.Name ?? RoomPlaceholder();

    private void ChangeLanguage(object sender, RoutedEventArgs args) =>
        SetLanguage((string)((MenuFlyoutItem)sender).Tag);

    private void SetLanguage(string preference)
    {
        if (preference == Ui.Preference) return;
        Ui = new(preference);
        Bindings.Update();
        UpdateRoomLabel();
        RefreshPickerLanguage();
        UpdateChrome();
        UpdateStatus(snapshot?.Track, displayed, clock.Position(Environment.TickCount64));
        RenderControls();
#if !LAYOUT_CHECK
        Save();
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
                    stripBackground, stripFont, stripMotion, Ui.Preference, sonos.ReadControls, lineSeek, mediaKeys)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void TogglePin(object sender, RoutedEventArgs e)
    {
        presenter.IsAlwaysOnTop = Pin.IsChecked == true;
        if (minimal)
        {
            if (AppWindow.Presenter is OverlappedPresenter active)
                active.IsAlwaysOnTop = presenter.IsAlwaysOnTop;
            if (stripSettings != null)
                ((OverlappedPresenter)stripSettings.AppWindow.Presenter).IsAlwaysOnTop = presenter.IsAlwaysOnTop;
            UpdateStripTaskbarHook(presenter.IsAlwaysOnTop);
            if (presenter.IsAlwaysOnTop) EnsureStripAboveTaskbar();
        }
        Save();
    }

    private void UpdatePinIcon(object sender, RoutedEventArgs e) =>
        PinFill.Visibility = Pin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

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

    private void SelectRoom(object sender, RoutedEventArgs e)
    {
        var room = (Room)((MenuFlyoutItem)sender).Tag;
        if (room.Id == playback.Selected) return;
        calibrating?.Cancel();
        ResetControls();
        playback.Select(room.Id);
        sonos.SelectEventRoom(room.Id);
        roomName = room.Name;
        UpdateRoomLabel();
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
            controlState = connected && sonos.ReadControls ? sonos.Controls : null;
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
            if (!RoomsMenu.IsOpen && !choices.SequenceEqual(playback.Rooms))
            {
                choices = playback.Rooms;
                UpdateRoomLabel();
            }
            if (playback.Current is { } sample && !ReferenceEquals(snapshot, sample))
            {
                bool changed = snapshot?.Track?.Key != sample.Track?.Key;
                bool timingChanged = snapshot?.PositionMs.HasValue != sample.PositionMs.HasValue;
                snapshot = sample;
                UpdateArtwork(sample.Track == null ? null : sample.Artwork);
                if (changed) Fade(Header);
                bool jumped = seekSent;
                seekSent = false;
                needsBoundary = clock.Sample(sample, seek: jumped, checkMs: Math.Max(1500, interval))
                    || (needsBoundary && sample.State == Transport.Playing);
                if (ReferenceEquals(displayed, lyrics.Current))
                {
                    if ((jumped || timingChanged) && !changed) ResumeFollow(this, new());
                    else ScheduleCue();
                }
            }
            nextPoll = refresh ? 0 : lastPoll + interval;
            if (notified && connected) nextPoll = Math.Min(nextPoll, lastPoll + 200);
            Tick();
            if (connected && needsBoundary && !refresh && !notified && pendingSong == null && pendingCommand == null && snapshot is { } start)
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
        finally { busy = false; DispatchCommand(); }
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
            {
                credits = value;
                ShowLocalizedHint(song, value);
            }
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
        if (minimal && (hovering || stripLeft) && GetCursorPos(out var mouse)) CheckStripExit(mouse);
        if (minimal && presenter.IsAlwaysOnTop) EnsureStripAboveTaskbar();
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
        var forDisplay = useSonosCredits ? null : result;
        if (creditsSong != song || !ReferenceEquals(creditsLyrics, forDisplay))
            _ = UpdateCreditsAsync(song, forDisplay);
        var title = credits?.Title ?? song?.Title;
        Song.Text = song == null ? "SonoLyrics" : string.IsNullOrEmpty(title) ? Ui.UnknownTrack : title;
        Artist.Text = credits?.Artist ?? song?.Artist ?? "";
        Album.Text = credits?.Album ?? song?.Album ?? "";
        EmptySong.Text = Song.Text;
        EmptyArtist.Text = Artist.Text;
        Shade.Opacity = snapshot?.State == Transport.Paused ? .22 : 0;
        UpdateChrome();
        UpdateStatus(song, result, position);
        RenderControls();
        RenderStrip(position);
        Time.Text = song == null ? "" : Format(position);
        Duration.Text = song == null ? "" : Format(song.DurationMs);
        if (seekTarget == null)
            SetProgress(song?.DurationMs is > 0 ? Math.Clamp(100d * (position ?? 0) / song.DurationMs.Value, 0, 100) : 0);
    }

    private void UpdateStatus(Track? song, Lyrics? result, long? position)
    {
        var status = playback.Offline ? Ui.Reconnecting :
            !connected ? Ui.Connecting : choices.Length == 0 ? Ui.NoDevices :
            playback.Selected == null ? Ui.SelectRoom : song == null ? Ui.Idle :
            snapshot?.State == Transport.Paused ? Ui.Paused : null;
        var kind = result?.Status switch
        {
            Status.Synced => position == null ? Ui.UnknownProgress : Ui.Synced,
            Status.Plain => Ui.Plain,
            Status.Unavailable => Ui.Unavailable,
            Status.Instrumental => Ui.Instrumental,
            Status.Missing => Ui.Missing,
            _ => Ui.Loading
        };
        if (Ui.Warning(lyrics.MatchWarning) is { } warning) kind = warning;
        if (lyrics.Pending != null) kind = Ui.ChooseLyrics;
        Message.Text = song == null ? status : kind;
        State.Text = playback.Offline ? Ui.Reconnecting :
            lyrics.Pending != null ? Ui.ChooseLyrics :
            Ui.Warning(lyrics.MatchWarning) ?? (result?.Status == Status.Synced && position == null ? Ui.UnknownProgress : "");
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

