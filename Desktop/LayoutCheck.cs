#if LAYOUT_CHECK
using Microsoft.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SonoLyrics;

// Separate test build. No discovery, account data, provider calls or settings writes.
public sealed partial class MainWindow
{
    private void CheckLyricFont()
    {
        var saved = style;
        var name = LyricFonts().First(f => f != MiniLine.FontFamily.Source);
        var json = System.Text.Json.JsonSerializer.Serialize(new Preferences(510, 680, false, null,
            style with { LyricFont = name }));
        style = System.Text.Json.JsonSerializer.Deserialize<Preferences>(json)!.Style!;
        Restyle();
        Microsoft.UI.Xaml.Controls.TextBlock[] labels = rows.Count > 0
            ? [rows[0].Original, rows[0].Translation, MiniLine, MiniNext, MiniOld]
            : [(Microsoft.UI.Xaml.Controls.TextBlock)Lines.Children[0]];
        if (labels.Any(label => label.FontFamily.Source != name))
            throw new InvalidOperationException("Saved lyrics font was not applied");
        style = saved;
        Restyle();
        if (labels.Any(label => label.FontFamily.Source == name))
            throw new InvalidOperationException("Lyrics font did not reset");
    }

    private async Task CaptureLayouts()
    {
        if (LocalizationService.Resolve(null, "zh-TW") != "zh-Hans" || LocalizationService.Resolve("system", "") != "en" ||
            new LocalizationService("zh").Preference != "zh-Hans" || LocalizationService.Resolve("en", "zh-CN") != "en")
            throw new InvalidOperationException("UI language fallback");
        SetLanguage("zh-Hans");
        if (NormalItem.Text != "普通模式") throw new InvalidOperationException("Chinese menu");
        SetLanguage("en");
        if (NormalItem.Text != "Normal" || Follow.Content as string != "Back to current line")
            throw new InvalidOperationException("English menu");
        SetLanguage(Environment.GetEnvironmentVariable("LAYOUT_LANGUAGE") ?? "en");
        AppWindow.Resize(new(Pixels(510), Pixels(680)));
        Pin.IsChecked = presenter.IsAlwaysOnTop = true;
        RoomLabel.Text = "示例房间";
        Song.Text = "海边的信";
        Find.IsEnabled = true;
        Artist.Text = "示例歌手";
        Album.Text = "海岸音乐会";
        Time.Text = "1:08";
        Duration.Text = "3:12";
        style = new(Translate: true);
        SetProgress(35);
        snapshot = new(new("1","示例房间","1"), null, Transport.Playing, 68000, 0);
        controlState = new("1", new("1", ["1"]), "Pause,Next,Previous,X_DLNA_SeekTime", "NORMAL", 32, false, 192000, "demo");
        RenderControls();
        if (!PlayButton.IsEnabled || !NextButton.IsEnabled || !SeekArea.IsHitTestVisible)
            throw new InvalidOperationException("Transport capabilities");
        controlState = controlState with { Group = new("2", ["1", "2"]), Mode = "SHUFFLE" };
        RenderControls();
        if (!PlayButton.IsEnabled || !NextButton.IsEnabled || !SeekArea.IsHitTestVisible ||
            !ModesButton.IsEnabled || State.Text == Ui.GroupScope) throw new InvalidOperationException("Grouped controls");
        if (new[] { PlayButton, PrevButton, NextButton, StripPlay, StripPrev, StripNext }
                .Any(button => Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(button) != null))
            throw new InvalidOperationException("Transport tooltips should be removed");
        if (!Equals(Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(ModesButton), $"{Ui.Volume} 32"))
            throw new InvalidOperationException("Unexpected modes tooltip");
        controlState = controlState with { Group = new("1", ["1"]), Mode = "NORMAL" };
        RenderControls();
        await DecodeCover(await SampleCover(960), default);
        if (Cover.Source is not BitmapImage { PixelWidth: 960 })
            throw new InvalidOperationException("High resolution source was downsampled");
        await DecodeCover(await SampleCover(), default);
        ShowLyrics(new(Status.Synced, "模拟", [
            new(0, "A green light on the pier", "栈桥亮着一盏绿灯"),
            new(12000, "I fold a little boat", "我折了一艘小船"),
            new(40000, "The tide carries my letter past the last house on the bay", "潮水带着我的信，经过海湾边最后一间小屋"),
            new(67000, "Wait for me at dawn", "请在黎明等我", [new(67000, 0, 4), new(68000, 5, 3), new(69000, 9, 2), new(70000, 12, 4)]),
            new(72000, "Where the boats come home", "在渔船归来的地方"),
            new(91000, "I will bring the morning", "我会带来清晨")
        ]));
        SetCurrent(2, false);
        await Task.Delay(500);
        SetCurrent(3, true);
        await Task.Delay(550);
        if (Math.Abs(Scroll.VerticalOffset - targetOffset) > 2)
            throw new InvalidOperationException("Animated scroll missed the current line");
        await Capture("synced");
        clock.Sample(snapshot with { State = Transport.Paused, SampleMs = Environment.TickCount64 }, seek: true);
        var hotSpot = new Windows.Foundation.Point((Stage.ActualWidth + TimingPanel.Width) / 2 + 8,
            TimingPanel.Margin.Top + TimingPanel.ActualHeight + 8);
        RevealTiming(hotSpot, mouse: true);
        if (!timingDelay.IsEnabled || timingDelay.Interval != TimeSpan.FromSeconds(1))
            throw new InvalidOperationException("Normal timing hover delay");
        if (TimingPanel.IsHitTestVisible || TimingBar.Background != null)
            throw new InvalidOperationException("Timing appeared early or has a normal-mode background");
        if (RevealTiming(new(Stage.ActualWidth / 2, 100), mouse: true) || timingDelay.IsEnabled)
            throw new InvalidOperationException("Timing activation area");
        RevealTiming(hotSpot, mouse: true);
        await Task.Delay(1250);
        if (!TimingPanel.IsHitTestVisible) throw new InvalidOperationException("Timing hover did not reveal controls");
        TimingSlider.Value = 13;
        if (highlighted != 2 || timedLines![3].StartMs != 68300 || displayed!.Lines![3].StartMs != 67000)
            throw new InvalidOperationException("Timing adjustment did not update paused lyrics");
        TimingSlider.Value = 3;
        TimingPreview.Text = TimingNumber(1.5);
        ShowBubble(TimingBubble, TimingSlider, TimingSlider.ActualWidth * .575);
        await Capture("timing");
        if (highlighted != 3 || TimingTrack.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Timing slider missing");
        TimingSlider.Value = 0;
        LayoutTiming();
        if (!TimingPanel.IsHitTestVisible) throw new InvalidOperationException("Timing hidden during hover");
        LeaveTiming();
        if (!timingDelay.IsEnabled || timingDelay.Interval != TimeSpan.FromMilliseconds(500) || !TimingPanel.IsHitTestVisible)
            throw new InvalidOperationException("Normal timing exit delay");
        RevealTiming(hotSpot, mouse: true);
        if (timingDelay.IsEnabled || !TimingPanel.IsHitTestVisible) throw new InvalidOperationException("Re-entry did not cancel timing exit");
        LeaveTiming();
        await Task.Delay(800);
        if (TimingPanel.IsHitTestVisible || TimingPanel.Translation.Y >= 0)
            throw new InvalidOperationException("Timing remained visible after exit");
        await ShowAppearanceAsync();
        CheckLyricFont();
        var normalSize = AppWindow.Size;
        controlState = controlState with { Source = PlaybackSource.Radio };
        RenderControls();
        await Capture("radio");
        if (RadioIndicator.IsHitTestVisible || Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(RadioIndicator) != null)
            throw new InvalidOperationException("Radio indicator should be a passive label");
        if (RadioIndicator.ActualWidth <= 0 || RadioLabel.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Radio label missing");
        AppWindow.Resize(UpdateWindowMinimum());
        await Capture("radio-compact");
        if (!RevealTiming(new(Stage.ActualWidth / 2, 20))) throw new InvalidOperationException("Compact timing hidden");
        await Capture("timing-compact");
        if (TimingTrack.Visibility != Visibility.Collapsed || TimingPanel.ActualWidth < 180 ||
            new[] { EarlierSecondButton, EarlierStepButton, LaterStepButton, LaterSecondButton }
                .Any(b => b.ActualWidth != 36 || b.ActualHeight != 36))
            throw new InvalidOperationException("Compact timing controls");
        HideTiming();
        if (RadioLabel.Visibility != Visibility.Collapsed || RadioIndicator.ActualWidth < 14 ||
            Rooms.ActualWidth < 76 || RadioIndicator.TransformToVisual(ModeButton).TransformPoint(default).X + RadioIndicator.ActualWidth > 0)
            throw new InvalidOperationException("Compact radio indicator crowded the toolbar");
        AppWindow.Resize(normalSize);
        controlState = controlState with { Source = PlaybackSource.Queue };
        RenderControls();
        if (RadioIndicator.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Radio indicator remained on queue playback");
        SearchSongClick(this, new());
        Keywords.Text = "海边";
        PresentSongs(Enumerable.Range(1, 20).Select(i =>
            new CatalogSong(i, $"海边的信 {i}", "示例歌手", "海岸音乐会", 192000)).ToArray());
        var firstActions = (Microsoft.UI.Xaml.Controls.Grid)((Microsoft.UI.Xaml.Controls.Grid)Options.Children[0]).Children[1];
        ShowActions(firstActions);
        await Capture("song-search");
        if (Options.Children.Count != 20 || firstActions.Children.Count != 3 ||
            firstActions.ActualWidth <= 0 || firstActions.ActualHeight < 40 ||
            ForgetButton.Visibility != Visibility.Collapsed || firstActions.ActualWidth != 112)
            throw new InvalidOperationException("Song search actions");
        var songSearchSize = AppWindow.Size;
        AppWindow.Resize(UpdateWindowMinimum());
        await Task.Delay(350);
        await Capture("song-narrow");
        AppWindow.Resize(songSearchSize);
        await Task.Delay(350);
        controlState = controlState with { Source = PlaybackSource.Radio, SourceUri = "x-sonosapi-radio:one" };
        UpdatePicker(null);
        await Capture("song-search-radio");
        if (PickerHint.Text != Ui.RadioActions || firstActions.Children[0].ActualSize.X < firstActions.ActualWidth - 6 ||
            firstActions.Children.Skip(1).Any(button => button.Visibility != Visibility.Collapsed))
            throw new InvalidOperationException("Radio should only offer Play Now");
        var radioSong = new CatalogSong(1, "海边的信", "示例歌手", null, null);
        var requestSong = RequestSong(radioSong, QueueAction.Now);
        if (radioPrompt is not { } prompt || busy || writing != null || pendingSong != null)
            throw new InvalidOperationException("Radio confirmation must leave polling available");
        await Capture("radio-confirm", prompt.Dialog);
        await RequestSong(radioSong, QueueAction.Now).WaitAsync(TimeSpan.FromSeconds(2));
        if (radioPrompt?.Dialog != prompt.Dialog)
            throw new InvalidOperationException("Duplicate radio confirmation");
        controlState = controlState with { SourceUri = "x-sonosapi-radio:two" };
        UpdatePicker(null);
        await requestSong.WaitAsync(TimeSpan.FromSeconds(3));
        if (radioPrompt != null || pendingSong != null || busy || writing != null)
            throw new InvalidOperationException("Changing station must dismiss confirmation");

        // Simulate confirmation while a poll is running, then a stop on the same station.
        var confirmed = prompt.Command with { RadioUri = controlState.SourceUri };
        busy = true;
        SubmitSong(confirmed);
        if (pendingSong != confirmed || writing != null)
            throw new InvalidOperationException("Confirmed song must wait for the active poll");
        var playing = snapshot;
        snapshot = snapshot with { State = Transport.Idle };
        busy = false;
        if (SongRequestCurrent(confirmed)) throw new InvalidOperationException("Stale consent after stop");
        DispatchCommand();
        if (pendingSong != null || busy || writing != null || PickerHint.Text != Ui.QueueUnsupported)
            throw new InvalidOperationException("Dispatcher must reject stale confirmation");
        snapshot = playing;
        ShowActions(firstActions);
        controlState = controlState with { Source = PlaybackSource.Unknown };
        UpdatePicker(null);
        if (firstActions.Children.OfType<Microsoft.UI.Xaml.Controls.Button>().Any(b => b.IsEnabled))
            throw new InvalidOperationException("Unknown source must not allow playback");
        controlState = controlState with { Source = PlaybackSource.Queue };
        UpdatePicker(null);
        if (firstActions.Children.Any(button => button.Visibility != Visibility.Visible))
            throw new InvalidOperationException("Queue actions did not return after radio");
        controlState = controlState with { Source = PlaybackSource.Radio };
        var closingRequest = RequestSong(radioSong, QueueAction.Now);
        await Task.Delay(400);
        if (radioPrompt == null) throw new InvalidOperationException("Missing radio prompt before picker close");
        ClosePicker();
        await closingRequest.WaitAsync(TimeSpan.FromSeconds(3));
        if (radioPrompt != null || pendingSong != null) throw new InvalidOperationException("Orphaned prompt");
        controlState = controlState with { Source = PlaybackSource.Queue, SourceUri = null };
        if (ForgetButton.Visibility != Visibility.Visible || Options.Children.Count != 0)
            throw new InvalidOperationException("Song picker cleanup");
        ShowSeekPreview(SeekArea.ActualWidth / 2, 192000);
        await Capture("seek-preview");
        if (SeekTime.Text != "1:36" || progressValue != 35 || SeekBubble.ActualHeight <= SeekArea.Height)
            throw new InvalidOperationException("Seek hover preview");
        ClearSeek();
        controlState = controlState with { Mode = "SHUFFLE_REPEAT_ONE", Actions = "Pause,Previous,X_DLNA_SeekTime" };
        RenderControls();
        void CheckModesIcon(bool shuffle, int repeat)
        {
            var ink = shuffle ? active : mutedModeBrush;
            if (ModesOpen.Visibility != ShowWhen(repeat != 1) || ModesRepeatAll.Visibility != ShowWhen(repeat == 1) ||
                ModesOneDot.Visibility != ShowWhen(repeat == 2) || ModesOneDot.Width != 6 || ModesOneDot.Height != 6 ||
                ModesArrows.Stroke != ink || ModesOpen.Stroke != ink || ModesClosed.Stroke != ink)
                throw new InvalidOperationException($"Unexpected modes icon for shuffle={shuffle}, repeat={repeat}");
        }
        CheckModesIcon(true, 2);
        if (NextButton.IsEnabled) throw new InvalidOperationException("Next should be disabled");
        ModesFlyout.ShowAt(ModesButton);
        await Task.Delay(500);
        var flyoutPopup = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
            .Select(p => p.Child).OfType<Microsoft.UI.Xaml.Controls.FlyoutPresenter>().SingleOrDefault()
            ?? throw new InvalidOperationException("Modes flyout did not open");
        if (flyoutPopup.ActualWidth <= 0 || flyoutPopup.ActualHeight <= 0)
            throw new InvalidOperationException($"Modes flyout has empty size: {flyoutPopup.ActualWidth}x{flyoutPopup.ActualHeight}");
        await Capture("modes-flyout", ModesFlyoutPanel);
        ModesFlyout.Hide();
        await Task.Delay(200);
        await Capture("modes-repeat-one");
        controlState = controlState with { Mode = "SHUFFLE_NOREPEAT", Actions = "Pause,Next,Previous,X_DLNA_SeekTime" };
        RenderControls();
        CheckModesIcon(true, 0);
        await Capture("modes-shuffle-only");
        controlState = controlState with { Mode = "REPEAT_ALL", Actions = "Pause,Next,Previous,X_DLNA_SeekTime" };
        RenderControls();
        CheckModesIcon(false, 1);
        await Capture("modes-repeat-all");
        controlState = controlState with { Mode = "REPEAT_ONE", Actions = "Pause,Next,Previous,X_DLNA_SeekTime" };
        RenderControls();
        CheckModesIcon(false, 2);
        await Capture("modes-repeat-one-off");
        controlState = controlState with { Mode = "SHUFFLE", Actions = "Pause,Next,Previous,X_DLNA_SeekTime" };
        RenderControls();
        CheckModesIcon(true, 1);
        await Capture("modes-repeat-all-on");
        controlState = controlState with { Mode = "NORMAL", Actions = "Pause,Next,Previous,X_DLNA_SeekTime" };
        RenderControls();
        CheckModesIcon(false, 0);
        await Capture("modes-normal");
        await CheckInterlude();
        await CheckToolbar();
        var initialSize = AppWindow.Size;
        AppWindow.Resize(new(Pixels(510), Pixels(550)));
        await Task.Delay(350);
        await Capture("toolbar");
        await CheckToolbar();
        AppWindow.Resize(initialSize);
        await Task.Delay(350);
        UpdateTiming(68000);
        Browse();
        Scroll.ChangeView(null, 80, null, true);
        await Capture("browse");
        ResumeFollow(this, new());
        UpdateTiming(68000);
        await Task.Delay(500);
        ToggleFocusMode(this, new());
        await Task.Delay(350);
        await Capture("immersive");
        CheckBackgroundMotion(true);
        var firstFrame = await BackgroundFrame();
        await Task.Delay(1500);
        var secondFrame = await BackgroundFrame();
        if (firstFrame.SequenceEqual(secondFrame))
            throw new InvalidOperationException("Immersive background did not move");
        style = style with { Colors = false };
        ApplyPalette();
        await Task.Delay(1100);
        await Capture("immersive-default");
        TrackImmersiveEdges(40);
        if (!TimingPanel.IsHitTestVisible || !ExitFocus.IsHitTestVisible || Footer.IsHitTestVisible || TimingTrack.Visibility != Visibility.Visible ||
            TimingBar.Background != Footer.Background)
            throw new InvalidOperationException("Upper edge should reveal only timing and exit");
        await Capture("timing-immersive");
        TrackImmersiveEdges(TimingPanel.Margin.Top + TimingPanel.ActualHeight - 1);
        if (!hovering) throw new InvalidOperationException("Upper sensing area does not cover the timing panel");
        TrackImmersiveEdges(Stage.ActualHeight / 2);
        if (!TimingPanel.IsHitTestVisible || !ExitFocus.IsHitTestVisible)
            throw new InvalidOperationException("Upper controls disappeared before pointer could reach them");
        upperUntil = 0;
        TrackImmersiveEdges(Stage.ActualHeight - 40);
        UpdateChrome();
        if (TimingPanel.IsHitTestVisible || ExitFocus.IsHitTestVisible || !Footer.IsHitTestVisible)
            throw new InvalidOperationException("Lower edge should reveal only playback controls");
        await Capture("playback-immersive");
        revealControlsUntil = 0;
        LayoutControls();
        if (Footer.IsHitTestVisible) throw new InvalidOperationException("Immersive playback did not hide");
        AppWindow.Resize(UpdateWindowMinimum());
        await Task.Delay(350);
        style = style with { Colors = true };
        ApplyPalette();
        RevealByTouch();
        if (!Footer.IsHitTestVisible || !TimingPanel.IsHitTestVisible) throw new InvalidOperationException("Touch controls missing");
        if (!ExitFocus.IsHitTestVisible || browsing || touchUntil - Environment.TickCount64 < 4900)
            throw new InvalidOperationException("Touch reveal interrupted playback or timing");
        var lyricPosition = rows[highlighted].Group.TransformToVisual(Root).TransformPoint(default);
        await Capture("immersive-controls");
        CheckMinimumLayout();
        Browse();
        touchUntil = Environment.TickCount64;
        revealControlsUntil = 0;
        overControls = overFind = false;
        UpdateChrome();
        Root.UpdateLayout();
        if (!Footer.IsHitTestVisible || !Find.IsHitTestVisible || Follow.Margin.Bottom <= Footer.ActualHeight + 12)
            throw new InvalidOperationException("Follow pill must keep control bar and Find button visible above bar");
        await Capture("immersive-follow");
        ResumeFollow(this, new());
        touchUntil = Environment.TickCount64 + 5000;
        UpdateChrome();
        Root.UpdateLayout();
        var priorSnapshot = snapshot;
        snapshot = snapshot! with { Track = new Track("海边的信 (Live)", "示例歌手", "海岸音乐会", 192000) };
        OpenSearch(this, new());
        if (Picker.Visibility != Visibility.Visible || Toolbar.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Lyrics search modal failed or revealed toolbar in immersive mode");
        await Capture("immersive-search");
        ClosePicker();
        snapshot = priorSnapshot;
        touchUntil = Environment.TickCount64;
        UpdateChrome();
        Root.UpdateLayout();
        if (lyricPosition != rows[highlighted].Group.TransformToVisual(Root).TransformPoint(default))
            throw new InvalidOperationException("Immersive controls moved lyrics");
        if (ExitFocus.IsHitTestVisible) throw new InvalidOperationException("Touch reveal did not expire");
        ToggleFocusMode(this, new());
        AppWindow.Resize(initialSize);
        CheckBackgroundMotion(false);
        clock.Sample(snapshot with { State = Transport.Paused, SampleMs = Environment.TickCount64 }, seek: true);
        ScheduleCue();
        ToggleScreen(this, new());
        await Task.Delay(450);
        await Capture("fullscreen");
        if (!TimingPanel.IsHitTestVisible || !Footer.IsHitTestVisible || TimingBar.Background != null || Find.Background != modeTileTransparent)
            throw new InvalidOperationException("Fullscreen timing or Find background");
        await Capture("timing-fullscreen");
        lastMove = Environment.TickCount64 - 3001;
        LayoutControls();
        if (TimingPanel.IsHitTestVisible || Footer.IsHitTestVisible)
            throw new InvalidOperationException("Fullscreen controls did not hide together");
        CheckBackgroundMotion(true);
        double width = Root.ActualWidth;
        var current = rows[highlighted].Group;
        var point = current.TransformToVisual(Root).TransformPoint(default);
        double coverX = ScreenSleeve.TransformToVisual(Root).TransformPoint(default).X + ScreenSleeve.ActualWidth / 2;
        if (CoverShift(1920) != 50 || CoverShift(2560) != 70 || CoverShift(3840) != 110 ||
            Math.Abs(Stage.ActualWidth - width * .6) > 2 ||
            Math.Abs(coverX - width * .2 - CoverShift(width * Density) / Density) > 2 ||
            Math.Abs(point.X - width * .4375) > 2 ||
            Math.Abs(point.Y + current.ActualHeight / 2 - Root.ActualHeight / 2) > 2)
            throw new InvalidOperationException($"Fullscreen position: cover {coverX}, lyric {point}, height {current.ActualHeight}");
        ToggleScreen(this, new());
        await Task.Delay(450);
        if (!presenter.IsAlwaysOnTop || immersive) throw new InvalidOperationException("Presenter restore failed");
        CheckBackgroundMotion(false);
        await CheckStrip();
        ToggleFocusMode(this, new());
        ToggleScreen(this, new());
        await Task.Delay(350);
        ExitFocusClick(this, new());
        await Task.Delay(350);
        if (mode != DisplayMode.Immersive) throw new InvalidOperationException("Lost prior mode");
        CheckBackgroundMotion(true);
        ToggleFocusMode(this, new());
        var song = new Track("海边的信 (Live)", "示例歌手", "海岸音乐会", 192000);
        snapshot = snapshot with { Track = song };
        ToggleMinimal(this, new());
        await Task.Delay(350);
        var synced = displayed;
        ShowLyrics(new(Status.Instrumental));
        RenderStrip(null);
        if (StripHint.Visibility == Visibility.Visible) throw new InvalidOperationException("Instrumental search prompt");
        ShowLyrics(new(Status.Unavailable));
        RenderStrip(null);
        if (StripSearch.Visibility == Visibility.Visible || StripSearchAction.Visibility == Visibility.Visible) throw new InvalidOperationException("Outage search prompt");
        ShowLyrics(new(Status.Missing));
        RenderStrip(null);
        string title = Song.Text, artist = Artist.Text;
        Artist.Text = "Jay Chou";
        foreach (var (stripWidth, height) in new[] { (660, 40), (360, 40), (360, 60) })
        {
            Song.Text = height == 60 ? string.Join(" · ", Enumerable.Repeat(title, 8)) : "Hair Like Snow";
            AppWindow.Resize(new(Pixels(stripWidth), Pixels(height)));
            await Task.Delay(350);
            RenderStrip(null);
            Root.UpdateLayout();
            SetHover(false);
            await Capture($"minimal-missing-{stripWidth}-{height}");
            if (StripHint.Visibility != Visibility.Collapsed || StripSearchAction.Visibility != Visibility.Visible ||
                StripActions.IsHitTestVisible || StripSearchAction.IsTabStop ||
                Math.Abs(MiniClip.Rect.Width - (Root.ActualWidth - 36)) > 1)
                throw new InvalidOperationException("Compact search reserved space or stayed interactive");
            var origin = MiniCurrent.TransformToVisual(Root).TransformPoint(default);
            SetHover(false, true);
            Root.UpdateLayout();
            if (!StripTransport.IsHitTestVisible || StripPrev.ActualWidth <= 0 || StripNext.ActualWidth <= 0)
                throw new InvalidOperationException($"Unexpected compact transport at height {height}");
            SetHover(true);
            await Capture($"minimal-actions-{stripWidth}-{height}");
            if (!StripActions.IsHitTestVisible || !StripSearchAction.IsTabStop ||
                StripSearchAction.ActualWidth != StripSettings.ActualWidth ||
                StripSearchAction.TransformToVisual(StripActions).TransformPoint(default).X != StripActions.Padding.Left ||
                origin != MiniCurrent.TransformToVisual(Root).TransformPoint(default))
                throw new InvalidOperationException("Compact search must lead the overlay without moving text");
            SetHover(false);
        }
        Song.Text = title;
        Artist.Text = artist;
        AppWindow.Resize(new(AppWindow.Size.Width, Pixels(80)));
        await Task.Delay(350);
        RenderStrip(null);
        await Capture("minimal-missing");
        if (StripHint.Visibility != Visibility.Visible || StripSearch.Visibility != Visibility.Visible ||
            StripSearchAction.Visibility != Visibility.Collapsed || StripStatus.Text != Ui.NotFound) throw new InvalidOperationException("Missing search prompt");
        SearchFromStrip(this, new());
        await Task.Delay(350);
        if (minimal || manualRevision == null || Keywords.Text != song.Title || Backdrop.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Strip search failed");
        ClosePicker();
        ShowLyrics(synced);
        SetCurrent(3, false);
        Candidate[] candidates = [
            new("网易云音乐", "1", song, _ => throw new NotSupportedException()),
            new("网易云音乐", "2", song with { Album = "海岸音乐会 · 现场版", DurationMs = 193000 },
                _ => throw new NotSupportedException())
        ];
        ShowChoice(new MatchChoice(candidates), song);
        await Capture("choice");
        ClosePicker();
        OpenSearch(this, new Microsoft.UI.Xaml.RoutedEventArgs());
        PresentResults(new SearchResults(0, [candidates[0], candidates[1] with { Source = "LRCLIB" }], false));
        await Capture("search");
        SourceFilter.SelectedIndex = 1;
        var previousLanguage = Ui.Preference;
        SetLanguage(previousLanguage == "zh-Hans" ? "en" : "zh-Hans");
        if (SourceFilter.SelectedIndex != 1 || sourceLabels.Count != 1 ||
            sourceLabels[0].Label.Text != Ui.NetEase || Keywords.Text != song.Title)
            throw new InvalidOperationException("Language change lost the active search");
        SetLanguage(previousLanguage);
        ClosePicker();
        var previousSize = AppWindow.Size;
        AppWindow.Resize(UpdateWindowMinimum());
        await Task.Delay(350);
        var longSong = song with { Title = "海边的信 (Live at the Seaside Concert · Acoustic Version)", Album = "海岸音乐会 · 现场录音纪念专辑" };
        snapshot = snapshot with { Track = longSong };
        OpenSearch(this, new());
        var narrowResults = new SearchResults(0, [candidates[0] with { Song = longSong }, candidates[1]], false);
        PresentResults(narrowResults);
        await Capture("search-narrow");
        ShowLocalizedHint(longSong, new("  海边的信\r\n (现场版)", "\t林雨\u200B ", "海岸音乐会"));
        UseLocalizedHint(this, new());
        if (Keywords.Text != "海边的信 (现场版) 林雨") throw new InvalidOperationException("Localized query whitespace");
        if (matches == narrowResults) throw new InvalidOperationException("Localized hint did not start a search");
        search?.Cancel();
        PresentResults(narrowResults);
        await Capture("localized-narrow");
        if (OptionsScroll.ActualHeight <= 0 || OptionsScroll.ScrollableHeight <= 0)
            throw new InvalidOperationException("Narrow search results cannot scroll");
        var trackY = PickerTrack.TransformToVisual(Root).TransformPoint(default).Y;
        OptionsScroll.ChangeView(null, OptionsScroll.ScrollableHeight, null, true);
        await Task.Delay(250);
        if (OptionsScroll.VerticalOffset <= 0 || PickerTrack.TransformToVisual(Root).TransformPoint(default).Y != trackY)
            throw new InvalidOperationException("Search should scroll only the results");
        ClosePicker();
        snapshot = snapshot with { Track = song };
        AppWindow.Resize(previousSize);
        var fixture = Guid.NewGuid().ToString();
        var encrypted = await Protect(fixture);
        if (encrypted == fixture || await Unprotect(encrypted) != fixture)
            throw new InvalidOperationException("Local protection round trip failed");
        sources = new(Apple: true);
        await ShowSourcesAsync();
        await ShowCacheAsync();
        await ShowAboutAsync();
        style = new(Soften: true);
        Restyle();
        Center(false);
        await Capture("original");
        ToggleScreen(this, new());
        await Task.Delay(450);
        ToggleScreen(this, new());
        await Task.Delay(450);
        var activeRow = rows[Math.Max(0, highlighted)].Group;
        double activeCenterY = activeRow.TransformToVisual(Scroll).TransformPoint(new(0, activeRow.ActualHeight / 2)).Y;
        if (Math.Abs(activeCenterY - Scroll.ActualHeight * .45) > 6)
            throw new InvalidOperationException($"Fullscreen exit shifted current line to {activeCenterY:0.#} of {Scroll.ActualHeight:0.#}");
        style = new(Translate: true);
        AppWindow.Resize(UpdateWindowMinimum());
        await Task.Delay(300);
        SetCurrent(2, false);
        Center(false);
        await Capture("compact");
        CheckMinimumLayout();
        await CheckToolbar();
        await CheckLineStability();
        ShowLyrics(new(Status.Plain, Text: "一只船越过了灯塔\n一封信还在路上\n\n海浪推着早班的渡轮\n从窗前缓缓经过"));
        CheckLyricFont();
        await Capture("plain");
        EmptySong.Text = Song.Text;
        EmptyArtist.Text = Artist.Text;
        Message.Text = Ui.Missing;
        ShowLyrics(new(Status.Missing));
        await Capture("missing");
        if (Message.TransformToVisual(Stage).TransformPoint(new(0, Message.ActualHeight)).Y > Stage.ActualHeight)
            throw new InvalidOperationException("Missing lyrics message clipped");
        if (EmptyFind.Visibility != Visibility.Visible || Find.Visibility == Visibility.Visible ||
            EmptyFind.TransformToVisual(Stage).TransformPoint(new(0, EmptyFind.ActualHeight)).Y > Stage.ActualHeight)
            throw new InvalidOperationException("Inline Find lyrics CTA missing or clipped");
        ToggleScreen(this, new());
        await Task.Delay(450);
        await Capture("fullscreen-missing");
        CheckBackgroundMotion(true);
        if (Stage.Visibility == Microsoft.UI.Xaml.Visibility.Visible ||
            Microsoft.UI.Xaml.Controls.Grid.GetColumnSpan(ScreenInfo) != 2 ||
            Math.Abs(ScreenSleeve.TransformToVisual(Root).TransformPoint(default).X +
                ScreenSleeve.ActualWidth / 2 - Root.ActualWidth / 2) > 2)
            throw new InvalidOperationException("Missing lyrics should show artwork alone");
        ToggleScreen(this, new());
        await Task.Delay(450);
        EmptySong.Text = "SonoLyrics";
        EmptyArtist.Text = "";
        Cover.Source = LargeCover.Source = null;
        Tint.Opacity = 0;
        ShowLyrics(null);
        Find.IsEnabled = false;
        State.Text = Message.Text = Ui.Reconnecting;
        await Capture("offline");
        await CheckCueTimer();
        BeginShutdown();
    }

    private async Task<byte[]> BackgroundFrame()
    {
        if (flowRenderer != null) return await flowRenderer.CaptureSample();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(Backdrop, 64, 64);
        return (await bitmap.GetPixelsAsync()).ToArray();
    }

    private void CheckBackgroundMotion(bool enabled)
    {
        if ((flowSession != null) != enabled || (flowRenderer != null) != enabled ||
            (FlowPanel.Visibility == Visibility.Visible) != enabled || Flow.Background != null)
            throw new InvalidOperationException($"Unexpected background in {mode}");
    }

    private void CheckStripBorders()
    {
        if (ExtendsContentIntoTitleBar || AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter
            { IsResizable: true, HasTitleBar: false })
            throw new InvalidOperationException("Strip needs a resizable frame without a title bar");
        var input = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        int w = AppWindow.Size.Width, h = AppWindow.Size.Height, g = Pixels(8);
        void Check(NonClientRegionKind side, Windows.Graphics.RectInt32 expected)
        {
            if (!input.GetRegionRects(side).Contains(expected))
                throw new InvalidOperationException($"Missing or stale strip region: {side}");
        }
        Check(NonClientRegionKind.TopBorder, new(0, 0, w, g));
        Check(NonClientRegionKind.BottomBorder, new(0, h - g, w, g));
        Check(NonClientRegionKind.LeftBorder, new(0, 0, g, h));
        Check(NonClientRegionKind.RightBorder, new(w - g, 0, g, h));
    }

    private async Task CheckStrip()
    {
        var size = AppWindow.Size;
        var origin = AppWindow.Position;
        presenter.IsAlwaysOnTop = false;
        ToggleMinimal(this, new());
        await Task.Delay(500);
        if (((Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter).IsAlwaysOnTop)
            throw new InvalidOperationException("Unpinned strip was forced topmost");
        if (foregroundHook != 0 || captureHook != 0)
            throw new InvalidOperationException("Taskbar hook installed while unpinned");
        CheckStripBorders();
        await Capture("minimal");
        ShowStripSettings(this, new());
        await Task.Delay(500);
        var settings = stripSettings!;
        var content = (FrameworkElement)settings.Content;
        await Capture("strip-settings", content);
        if (Math.Abs(content.ActualWidth - 320) > 1 ||
            content.ActualHeight + 1 < settings.MeasureContentHeight(content.ActualWidth))
            throw new InvalidOperationException($"Clipped strip settings {content.ActualWidth}x{content.ActualHeight}");
        settings.Close();
        CheckBackgroundMotion(false);
        if (!AppWindow.ClientSize.Equals(AppWindow.Size))
            throw new InvalidOperationException("Strip still has a non-client frame");
        if (MiniNext.Text != displayed!.Lines![4].Text || MiniNext.Opacity < .99 ||
            Microsoft.UI.Xaml.Controls.Canvas.GetTop(MiniPreview) + MiniPreview.Height > Root.ActualHeight)
            throw new InvalidOperationException("Missing, blurred or clipped strip preview");
        if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported() &&
            (acrylic == null || Backdrop.Visibility == Visibility.Visible))
            throw new InvalidOperationException("Strip acrylic not attached");
        stripMotion = true;
        stripBackground = 79;
        ApplyStripOpacity();
        UpdateBackgroundMotion();
        CheckBackgroundMotion(false);
        stripBackground = 80;
        ApplyStripOpacity();
        UpdateBackgroundMotion();
        await Task.Delay(350);
        CheckBackgroundMotion(true);
        if (StripTint.Background != null || Math.Abs(StripTint.Opacity - .8) > .001)
            throw new InvalidOperationException("Dynamic strip must apply opacity only once");
        var frame = await BackgroundFrame();
        await Task.Delay(450);
        var nextFrame = await BackgroundFrame();
        if (frame.SequenceEqual(nextFrame))
            throw new InvalidOperationException("Strip background did not move");
        stripMotion = false;
        UpdateBackgroundMotion();
        CheckBackgroundMotion(false);
        stripBackground = 100;
        ApplyStripOpacity();
        if (StripTint.Background is not Microsoft.UI.Xaml.Media.LinearGradientBrush gradient ||
            gradient.GradientStops.Count != 3 || gradient.StartPoint.Y != gradient.EndPoint.Y)
            throw new InvalidOperationException("Expected a horizontal strip gradient after stopping motion");
        await Capture("minimal-static");
        stripBackground = 35;
        ApplyStripOpacity();
        if (MiniLine.Text != displayed!.Lines![3].Text || MiniLine.TextHighlighters.Count != 1 ||
            Root.ActualHeight > 100 || !minimal)
            throw new InvalidOperationException($"Strip mismatch: height={Root.ActualHeight}, mode={mode}, index={highlighted}, syllable={syllable}, marks={MiniLine.TextHighlighters.Count}, browsing={browsing}, karaoke={style.Karaoke}");
        var offset = MiniLine.TransformToVisual(Root).TransformPoint(default);
        SetHover(false, true);
        await Capture("minimal-playback");
        if (StripTransport.Margin.Top != StripActions.Margin.Top || StripTransport.Margin.Left != StripActions.Margin.Right ||
            StripPrev.ActualWidth != StripSettings.ActualWidth || StripNext.ActualWidth != QuitButton.ActualWidth)
            throw new InvalidOperationException("Strip button sizes or margins do not match");
        if (!StripTransport.IsHitTestVisible || StripActions.IsHitTestVisible ||
            MiniLine.TransformToVisual(Root).TransformPoint(default) != offset)
            throw new InvalidOperationException("Strip transport shifted lyrics or overlapped existing actions");
        SetHover(true);
        await Capture("minimal-actions");
        if (StripActions.ActualWidth != StripSettings.ActualWidth + StripActions.Spacing + QuitButton.ActualWidth +
            StripActions.Padding.Left + StripActions.Padding.Right)
            throw new InvalidOperationException("Expected only settings and quit in the synced strip");
        if (!StripActions.IsHitTestVisible || MiniLine.TransformToVisual(Root).TransformPoint(default) != offset)
            throw new InvalidOperationException("Strip controls moved lyrics");
        var start = AppWindow.Position;
        CheckStripExit(new(start.X + AppWindow.Size.Width, start.Y + Pixels(20)));
        await Task.Delay(250);
        if (StripActions.IsHitTestVisible || StripActions.Opacity > .01)
            throw new InvalidOperationException("Actions remained visible after leaving the right edge");
        dragBounds = new(start.X, start.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        dragStart = new(start.X + 100, start.Y + 20);
        for (int step = 1; step <= 12; step++)
        {
            int dx = Pixels(5) + step * 3;
            var point = new Windows.Graphics.PointInt32(dragStart.X + dx, dragStart.Y - step * 2);
            MoveStripTo(point);
            MoveStripTo(point);
            await Task.Delay(16);
            if (AppWindow.Position.X != start.X + dx || AppWindow.Position.Y != start.Y - step * 2)
                throw new InvalidOperationException("Strip drifted during simulated drag");
        }
        dragging = false;
        AppWindow.Move(start);
        SetCurrent(4, true);
        UpdateTiming(72000);
        await Capture("minimal-advanced");
        if (MiniLine.Text != displayed.Lines[4].Text || MiniNext.Text != displayed.Lines[5].Text ||
            MiniNext.Opacity < .99 || MiniLine.Opacity < .99)
            throw new InvalidOperationException("Strip failed to advance");
        SetCurrent(3, false);
        UpdateTiming(68000);
        dragBounds = new(start.X, start.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        edge = verticalEdge = 1;
        MoveStripTo(new(dragStart.X + Pixels(100), dragStart.Y + Pixels(200)));
        await Capture("minimal-large");
        CheckStripBorders();
        if (AppWindow.Size.Height != Pixels(160) || MiniLine.FontSize <= 26 || MiniNext.FontSize <= 18)
            throw new InvalidOperationException("Strip did not scale up");
        MoveStripTo(new(dragStart.X - Pixels(900), dragStart.Y - Pixels(100)));
        dragging = false;
        edge = verticalEdge = 0;
        await Task.Delay(300);
        if (AppWindow.Size.Height != Pixels(40) || MiniLine.FontSize >= 26 ||
            MiniPreview.Visibility != Visibility.Collapsed || StripSleeve.Visibility != Visibility.Collapsed ||
            MiniLine.TransformToVisual(Root).TransformPoint(default).X < 0)
            throw new InvalidOperationException("Strip clipped short lyric");
        clock.Sample(snapshot! with { SampleMs = Environment.TickCount64, PositionMs = 41000 }, seek: true);
        ScheduleCue();
        await Task.Delay(300);
        if (MiniLine.FontSize != 18 || pan.Children.Count != 1)
            throw new InvalidOperationException("Long line was not fitted and animated");
        clock.Sample(snapshot! with { SampleMs = Environment.TickCount64, PositionMs = 68000, State = Transport.Paused }, seek: true);
        ScheduleCue();
        ToggleMinimal(this, new());
        await Task.Delay(400);
        if (mode != DisplayMode.Normal || presenter.IsAlwaysOnTop || !AppWindow.Size.Equals(size) ||
            !AppWindow.Position.Equals(origin)) throw new InvalidOperationException("Strip restore failed");
        presenter.Maximize();
        await Task.Delay(400);
        ToggleMinimal(this, new());
        await Task.Delay(400);
        if (Math.Abs(AppWindow.Size.Width - Pixels(360)) > 1 || AppWindow.Size.Height != Pixels(40))
            throw new InvalidOperationException("Lost strip width");
        CheckStripBorders();
        ToggleMinimal(this, new());
        await Task.Delay(400);
        if (presenter.State != Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
            throw new InvalidOperationException("Maximized restore failed");
        presenter.Restore();
        await Task.Delay(400);
        presenter.IsAlwaysOnTop = true;
        var savedStrip = stripBounds;
        var checkDisplay = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
        var outer = checkDisplay.OuterBounds;
        var work = checkDisplay.WorkArea;
        int stripH = Pixels(MinStripHeight);
        int stripW = Pixels(360);
        int targetX = outer.X + (outer.Width - stripW) / 2;
        int targetY = outer.Y + (outer.Height - stripH) / 2;
        bool testTaskbarBounds = false;
        if (work.Y + work.Height < outer.Y + outer.Height) { targetY = outer.Y + outer.Height - stripH; testTaskbarBounds = true; }
        else if (work.Y > outer.Y) { targetY = outer.Y; testTaskbarBounds = true; }
        else if (work.X > outer.X) { targetX = outer.X; testTaskbarBounds = true; }
        else if (work.X + work.Width < outer.X + outer.Width) { targetX = outer.X + outer.Width - stripW; testTaskbarBounds = true; }
        stripBounds = new(targetX, targetY, 360, MinStripHeight);
        ToggleMinimal(this, new());
        await Task.Delay(400);
        if (!((Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter).IsAlwaysOnTop)
            throw new InvalidOperationException("Pinned strip was not topmost");
        if (foregroundHook == 0 || captureHook == 0)
            throw new InvalidOperationException("Taskbar hook missing while pinned");
        if (testTaskbarBounds && (AppWindow.Position.X != targetX || AppWindow.Position.Y != targetY))
            throw new InvalidOperationException($"Strip was clamped off taskbar: expected {targetX},{targetY}, got {AppWindow.Position.X},{AppWindow.Position.Y}");
        ToggleMinimal(this, new());
        await Task.Delay(400);
        if (foregroundHook != 0 || captureHook != 0)
            throw new InvalidOperationException("Taskbar hook leaked after leaving minimal mode");
        stripBounds = savedStrip;
    }

    private async Task CheckInterlude()
    {
        // The current line starts at 67s and the next at 72s. Use an explicit end
        // time in a temporary fixture to exercise a gap without waiting for playback.
        var lines = displayed!.Lines!;
        var original = lines[highlighted];
        lines[highlighted] = original with { EndMs = 68500 };
        UpdateTiming(68500);
        await Task.Delay(350);
        await Capture("interlude");
        UpdateTiming(69300);
        await Task.Delay(350);
        await Capture("interlude-second");
        if (breathingStep != 1 || Interlude.Visibility != Microsoft.UI.Xaml.Visibility.Visible)
            throw new InvalidOperationException("Interlude did not advance");
        var playing = snapshot!;
        snapshot = playing with { State = Transport.Paused };
        UpdateTiming(70050);
        await Task.Delay(150);
        if (!breathingPaused) throw new InvalidOperationException("Interlude did not pause");
        snapshot = playing;
        UpdateTiming(70100);
        if (breathingPaused || breathingStep != 2) throw new InvalidOperationException("Interlude did not resume");
        lines[highlighted] = original;
        UpdateTiming(68000);
        if (Interlude.Visibility != Microsoft.UI.Xaml.Visibility.Collapsed)
            throw new InvalidOperationException("Interlude remained visible");
    }

    private async Task CheckCueTimer()
    {
        // The 250 ms progress timer is never started in this test build.
        ShowLyrics(new(Status.Synced, "模拟", [
            new(0, "清晨", Syllables: [new(0, 0, 1), new(200, 1, 1)]),
            new(1000, "傍晚"), new(1500, "深夜")
        ]));
        var sample = snapshot! with { SampleMs = Environment.TickCount64, PositionMs = 0 };
        clock.Sample(sample, seek: true);
        ScheduleCue();
        await Task.Delay(500);
        if (highlighted != 0 || syllable != 1) throw new InvalidOperationException("Missed syllable");
        clock.Sample(sample with { SampleMs = Environment.TickCount64, State = Transport.Paused, PositionMs = 500 });
        ScheduleCue();
        await Task.Delay(650);
        if (highlighted != 0 || cueTimer.IsEnabled) throw new InvalidOperationException("Cue ran while paused");
        clock.Sample(sample with { SampleMs = Environment.TickCount64, PositionMs = 900 });
        ScheduleCue();
        await Task.Delay(850);
        if (highlighted != 2 || cueTimer.IsEnabled) throw new InvalidOperationException("Missed resume or final line");
    }

    private async Task CheckLineStability()
    {
        // The middle line wraps at the active font size in the compact window.
        style = new(Size: 32);
        ShowLyrics(new(Status.Synced, "模拟", [
            new(47390, "一二三四五六七八九十甲"),
            new(53210, "一二三四五六七八九十甲乙"),
            new(56080, "一二三四五六七"),
            new(58240, "一二三四五六")
        ]));
        SetCurrent(0, false);
        await Task.Delay(450);
        var offsets = rows.Select(r => r.Group.ActualOffset.Y).ToArray();
        for (int i = 1; i < rows.Count; i++)
        {
            SetCurrent(i, true);
            await Task.Delay(550);
            if (!offsets.SequenceEqual(rows.Select(r => r.Group.ActualOffset.Y)))
                throw new InvalidOperationException("Highlighting reflowed the lyric stack");
            if (Math.Abs(Scroll.VerticalOffset - targetOffset) > 2)
                throw new InvalidOperationException("Current line drifted after wrapping");
        }
        style = new(Translate: true);
    }

    private void CheckMinimumLayout()
    {
        FrameworkElement[] controls = immersive
            ? [ExitFocus, Find, SeekArea, ModesButton, PrevButton, PlayButton, NextButton, SearchSongButton]
            : [Rooms, ModeLabel, Pin, SettingsButton, Sleeve, Credits, Find, SeekArea,
                ModesButton, PrevButton, PlayButton, NextButton, SearchSongButton];
        foreach (var control in controls)
        {
            var origin = control.TransformToVisual(Root).TransformPoint(default);
            if (control.Visibility != Visibility.Visible || control.ActualWidth <= 0 || control.ActualHeight <= 0 ||
                origin.X < -1 || origin.Y < -1 || origin.X + control.ActualWidth > Root.ActualWidth + 1 ||
                origin.Y + control.ActualHeight > Root.ActualHeight + 1)
                throw new InvalidOperationException($"{control.Name} hidden or clipped at minimum size in {mode}");
        }
    }

    private async Task CheckToolbar()
    {
        if (Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(Root) != null ||
            Toolbar.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ButtonBase>()
                .Where(button => button.Visibility == Visibility.Visible)
                .Any(button => button.CornerRadius != new CornerRadius(8) || Math.Abs(button.ActualHeight - 36) > 1 ||
                    button.FontSize != 14 || button.Padding != new Thickness(10, 0, 10, 0) ||
                    button.Content is Microsoft.UI.Xaml.Controls.FontIcon icon && icon.FontSize != 16))
            throw new InvalidOperationException("Unexpected root tooltip or toolbar style");

        await CheckMenu(Rooms);
        await CheckMenu(ModeButton);
        await CheckMenu(SettingsButton);
        if (Rooms.ActualWidth < 76 || Pin.Visibility != Visibility.Visible || ModeLabel.ActualWidth <= 0)
            throw new InvalidOperationException("Toolbar actions crowded the room selector");
    }

    private async Task CheckMenu(Microsoft.UI.Xaml.Controls.Button button)
    {
        var menu = button.Flyout;
        menu.ShowAt(button);
        await Task.Delay(400);
        var popup = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
            .Select(p => p.Child).OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutPresenter>().SingleOrDefault()
            ?? throw new InvalidOperationException($"{button.Name} menu did not open");
        var point = popup.TransformToVisual(null).TransformPoint(default);
        if (point.X < 0 || point.Y < 0 || point.X + popup.ActualWidth > Root.ActualWidth + 1 ||
            point.Y + popup.ActualHeight > Root.ActualHeight + 1)
            throw new InvalidOperationException($"{button.Name} menu {point} {popup.ActualWidth}x{popup.ActualHeight} outside {Root.ActualWidth}x{Root.ActualHeight}");
        if (popup.Background is not Microsoft.UI.Xaml.Media.SolidColorBrush brush ||
            brush.Color != ((Microsoft.UI.Xaml.Media.SolidColorBrush)Root.Resources["ToolbarMenuBackground"]).Color)
            throw new InvalidOperationException($"{button.Name} menu background differs from toolbar style");
        if (button == SettingsButton)
            await Capture(AppWindow.Size.Width == Pixels(400) ? "settings-compact" : "settings", popup);
        if (button == ModeButton)
        {
            if (NormalItem.Icon == null || !MinimalItem.IsEnabled)
                throw new InvalidOperationException("Unexpected display mode menu state");
            await Capture(AppWindow.Size.Width == Pixels(400) ? "modes-compact" : "modes", popup);
        }
        menu.Hide();
        await Task.Delay(200);
    }

    // A small synthetic sunset exercises the artwork decoder without contacting a music service.
    private static async Task<byte[]> SampleCover(int size = 240)
    {
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            double t = y / 151d;
            (int r, int g, int b) = y > 151 ? (28, 54, 91) :
                ((int)(86 + 169 * t), (int)(62 + 88 * t), (int)(148 - 48 * t));
            if (Math.Pow(x - 151, 2) + Math.Pow(y - 119, 2) < 33 * 33) (r, g, b) = (255, 227, 159);
            if (y > 151 && Math.Abs(x - 151 + 7 * Math.Sin(y * 4)) < (235 - y) * .32 && y % 5 < 2)
                (r, g, b) = (242, 154, 98);
            if (y > 107 + x * .43 + 6 * Math.Sin(x * .09) || y > 264 - x * .53)
                (r, g, b) = (29, 26, 59);
            int i = (y * size + x) * 4;
            pixels[i] = (byte)b;
            pixels[i + 1] = (byte)g;
            pixels[i + 2] = (byte)r;
            pixels[i + 3] = 255;
        }
        using var buffer = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, buffer);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)size, (uint)size, 96, 96, pixels);
        await encoder.FlushAsync();
        buffer.Seek(0);
        using var output = new MemoryStream();
        await buffer.AsStreamForRead().CopyToAsync(output);
        return output.ToArray();
    }

    private async Task Capture(string name, Microsoft.UI.Xaml.UIElement? element = null)
    {
        await Task.Delay(400);
        var target = element ?? Root;
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(target);
        if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
            throw new InvalidOperationException($"Capture '{name}' produced empty bitmap ({bitmap.PixelWidth}x{bitmap.PixelHeight}) for {target.GetType().Name} ({target.ActualSize.X}x{target.ActualSize.Y})");
        var pixels = await bitmap.GetPixelsAsync();
        if (name == "minimal" && acrylic != null && Math.Abs(pixels.ToArray()[3] - 89) > 2)
            throw new InvalidOperationException("Album wash should be 65% transparent");
        using var buffer = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, buffer);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
        buffer.Seek(0);
        using var output = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        await buffer.AsStreamForRead().CopyToAsync(output);
    }
}
#endif
