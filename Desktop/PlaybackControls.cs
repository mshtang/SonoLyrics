using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private record Command(ControlState Target, ControlAction Action, int Value);
    private Command? pendingCommand;
    private ControlState? controlState;
    private bool ControlsVisible => sonos.ReadControls && controlState != null;
    private CancellationTokenSource? writing;
    private bool updatingLevel, draggingLevel;
    private long failedUntil, lastVolumeWrite;
    private readonly DispatcherTimer levelTimer = new();

    private void ChangeControls(object sender, RoutedEventArgs e)
    {
        mediaKeys = MediaKeysItem.IsChecked;
        lineSeek = LineSeekItem.IsChecked;
        if (sonos.ReadControls != AllowControlItem.IsChecked)
        {
            ResetControls();
            sonos.ReadControls = LineSeekItem.IsEnabled = MediaKeysItem.IsEnabled = AllowControlItem.IsChecked;
            RenderControls();
            UpdateChrome();
#if !LAYOUT_CHECK
            OnPlaybackEvent();
#endif
        }
#if !LAYOUT_CHECK
        Save();
#endif
    }

    private void InitializeControls(Preferences prefs)
    {
        sonos.ReadControls = AllowControlItem.IsChecked = prefs.AllowControls;
        LineSeekItem.IsEnabled = MediaKeysItem.IsEnabled = prefs.AllowControls;
        lineSeek = LineSeekItem.IsChecked = prefs.LineSeek;
        mediaKeys = MediaKeysItem.IsChecked = prefs.MediaKeys;
        InitializeMediaKeys();
        Footer.PointerEntered += (_, e) => overControls = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        Footer.PointerExited += (_, _) =>
        {
            overControls = false;
            if (immersive) revealControlsUntil = Environment.TickCount64 + 800;
        };
        Footer.SizeChanged += (_, _) => { if (immersive && !fullscreen) LayoutFind(); };
        SeekArea.SizeChanged += (_, _) => UpdateProgressFill();
        Find.PointerEntered += (_, e) => overFind = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        Find.PointerExited += (_, _) =>
        {
            overFind = false;
            if (immersive) revealControlsUntil = Environment.TickCount64 + 800;
        };
        ControlBar.SizeChanged += (_, e) =>
        {
            // Keep the five hit targets separate even in a narrow, high-DPI window.
            double width = e.NewSize.Width;
            TransportButtons.Spacing = Math.Clamp((width - 200) / 2, 0, 8);
            foreach (var button in new[] { ModesButton, PrevButton, PlayButton, NextButton, SearchSongButton })
            {
                button.MinWidth = button.Width = Math.Min(36, Math.Floor(width / 5));
                button.Padding = new(0);
            }
        };
        levelTimer.Tick += (_, _) => { levelTimer.Stop(); DispatchCommand(); };
        RoomLevel.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => draggingLevel = true), true);
        RoomLevel.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => draggingLevel = false), true);
        RoomLevel.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => draggingLevel = false), true);
        Closed += (_, _) => ResetControls();
    }

    private long revealControlsUntil;
    private bool overControls, overFind;
    private bool HoldingControls => overControls || overFind || draggingLevel || seekTarget != null ||
        ModesFlyout.IsOpen || (immersive && !fullscreen && Follow.Visibility == Visibility.Visible);

    private void LayoutControls()
    {
        bool overlay = immersive && ControlsVisible;
        Footer.Visibility = ShowWhen(overlay || mode == DisplayMode.Normal &&
            (Empty.Visibility == Visibility.Collapsed || ControlsVisible));
        Grid.SetRow(Footer, overlay ? 3 : 4);
        Footer.VerticalAlignment = VerticalAlignment.Bottom;
        Footer.Padding = overlay ? new(14, 6, 14, 12) : new(26, 6, 26, 14);
        Footer.CornerRadius = new(8);
        Footer.Background = overlay && !fullscreen ? (Microsoft.UI.Xaml.Media.Brush)Root.Resources["OverlaySurfaceBackground"] : null;
        if (fullscreen && overlay)
        {
            bool solo = Empty.Visibility == Visibility.Visible;
            double span = Root.ActualWidth * (solo ? 1 : .4);
            double offset = solo ? 0 : CoverShift(Root.ActualWidth * Density) / Density;
            double width = Math.Min(Root.ActualWidth, Math.Clamp(ScreenSleeve.Width + 28, 252, 600));
            Footer.HorizontalAlignment = HorizontalAlignment.Left;
            Footer.Width = width;
            Footer.Margin = new(Math.Max(0, span / 2 + offset - width / 2), 0, 0, 16);
        }
        else
        {
            Footer.HorizontalAlignment = HorizontalAlignment.Stretch;
            Footer.Width = double.NaN;
            Footer.Margin = overlay ? new(12, 0, 12, 12) : new(0);
        }
        long now = Environment.TickCount64;
        bool visible = !overlay || HoldingControls || now < Math.Max(touchUntil, revealControlsUntil) ||
            fullscreen && now - lastMove < 3000;
        Footer.IsHitTestVisible = visible;
        Footer.Opacity = visible ? 1 : 0;
        foreach (var button in new[] { ModesButton, PrevButton, PlayButton, NextButton, SearchSongButton })
            button.IsTabStop = visible;
        LayoutFind(visible);
    }

    private bool ShowInlineFind => mode == DisplayMode.Normal && Empty.Visibility == Visibility.Visible &&
        displayed?.Status == Status.Missing && snapshot?.Track != null;

    private void LayoutFind(bool? controlsVisible = null)
    {
        bool overlay = immersive && ControlsVisible;
        bool visible = controlsVisible ?? Footer.IsHitTestVisible;
        if (minimal)
        {
            EmptyFind.Visibility = Visibility.Collapsed;
            EmptyFind.Opacity = 0;
            EmptyFind.IsHitTestVisible = EmptyFind.IsTabStop = false;
            Find.Visibility = Visibility.Collapsed;
            Find.IsHitTestVisible = Find.IsTabStop = false;
            return;
        }
        if (immersive)
        {
            EmptyFind.Visibility = Visibility.Collapsed;
            EmptyFind.Opacity = 0;
            EmptyFind.IsHitTestVisible = EmptyFind.IsTabStop = false;
            Find.Visibility = ShowWhen(overlay);
            Find.Background = (Microsoft.UI.Xaml.Media.Brush)Root.Resources["OverlaySurfaceBackground"];
            Find.Resources["ButtonBackgroundPointerOver"] = Root.Resources["OverlaySurfaceBackgroundPointerOver"];
            Find.Resources["ButtonBackgroundPressed"] = Root.Resources["OverlaySurfaceBackgroundPressed"];
            double barHeight = Footer.ActualHeight > 0 ? Footer.ActualHeight : 88;
            if (fullscreen)
            {
                Find.HorizontalAlignment = HorizontalAlignment.Right;
                Find.Margin = new(0, 0, Math.Max(20, Root.ActualWidth * .0375), 16);
                Follow.Margin = new(12);
            }
            else
            {
                Find.HorizontalAlignment = HorizontalAlignment.Left;
                Find.Margin = new(12, 0, 0, 12 + barHeight + 8);
                Follow.Margin = new(12, 0, 12, overlay ? 12 + barHeight + 8 : 12);
            }
            Find.Opacity = visible ? (Find.IsEnabled ? 1 : .45) : 0;
            Find.IsHitTestVisible = Find.IsTabStop = overlay && visible;
        }
        else
        {
            bool inlineFind = ShowInlineFind;
            EmptyFind.Visibility = Visibility.Visible;
            EmptyFind.Opacity = inlineFind ? 1 : 0;
            EmptyFind.IsHitTestVisible = EmptyFind.IsTabStop = inlineFind;
            Find.Visibility = ShowWhen(!inlineFind);
            Find.HorizontalAlignment = HorizontalAlignment.Left;
            Find.Background = modeTileTransparent;
            Find.Resources.Remove("ButtonBackgroundPointerOver");
            Find.Resources.Remove("ButtonBackgroundPressed");
            Find.Margin = new(26, 0, 0, Footer.Visibility == Visibility.Visible ? 6 : 12);
            Follow.Margin = new(12);
            Find.Opacity = Find.IsEnabled ? 1 : .45;
            Find.IsHitTestVisible = Find.IsTabStop = !inlineFind;
        }
    }

    private void ResetControls()
    {
        if (songTarget != null) ClosePicker();
        pendingSong = null;
        draggingLevel = false;
        failedUntil = 0;
        ClearSeek();
        seekSent = false;
        controlState = null;
        pendingCommand = null;
        writing?.Cancel();
        levelTimer.Stop();
        ModesFlyout.Hide();
    }

    private void MuteClick(object sender, RoutedEventArgs e) =>
        Send(ControlAction.Mute, controlState?.Muted == true ? 0 : 1);

    private void RenderMuteIcon(int volume)
    {
        MuteIcon.Glyph = controlState?.Muted == true ? "\uE74F"
            : volume <= 0 ? "\uE992"
            : volume < 34 ? "\uE993"
            : volume < 67 ? "\uE994"
            : "\uE995";
    }

    private void VolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (updatingLevel || controlState == null) return;
        RenderMuteIcon((int)e.NewValue);
        UpdateModesDescription(controlState, (int)e.NewValue);
        Send(ControlAction.Volume, (int)e.NewValue);
    }

    private void TransportClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        Send(button == PrevButton || button == StripPrev ? ControlAction.Previous :
            button == NextButton || button == StripNext ? ControlAction.Next :
            snapshot?.State == Transport.Playing ? ControlAction.Pause : ControlAction.Play);
    }

    private void Send(ControlAction action, int value = 0)
    {
#if LAYOUT_CHECK
        return;
#else
        if (!ControlsVisible || !controlState!.Can(action) || lifetime.IsCancellationRequested) return;
        if (pendingCommand != null && (pendingCommand.Action != ControlAction.Volume || action != ControlAction.Volume)) return;
        pendingCommand = new(controlState, action, value);
        calibrating?.Cancel();
        DispatchCommand();
#endif
    }

    private async void DispatchCommand()
    {
        if (busy || lifetime.IsCancellationRequested) return;
        if (pendingSong is { } song)
        {
            pendingSong = null;
            if (SongRequestCurrent(song))
            {
                await QueueSong(song);
                return;
            }
            if (ReferenceEquals(songTarget, song.Target)) SetHint(ui => ui.QueueUnsupported);
        }
        if (pendingCommand is not { } cmd) return;
        if (!ControlsVisible || controlState!.RoomId != cmd.Target.RoomId)
        {
            pendingCommand = null;
            return;
        }
        if (cmd.Action == ControlAction.Volume)
        {
            long remaining = lastVolumeWrite + 100 - Environment.TickCount64;
            if (remaining > 0)
            {
                levelTimer.Stop();
                levelTimer.Interval = TimeSpan.FromMilliseconds(remaining);
                levelTimer.Start();
                return;
            }
            lastVolumeWrite = Environment.TickCount64;
        }
        pendingCommand = null;
        busy = true;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        writing = request;
        try
        {
            await Task.Run(() => sonos.ExecuteAsync(cmd.Target, cmd.Action, cmd.Value, request.Token));
            if (!request.IsCancellationRequested && cmd.Action == ControlAction.Seek) seekSent = true;
        }
        catch (Exception)
        {
            if (!request.IsCancellationRequested) failedUntil = Environment.TickCount64 + 3000;
        }
        finally
        {
            writing = null;
            busy = false;
            nextPoll = 0;
            if (!lifetime.IsCancellationRequested)
            {
                if (pendingCommand != null || pendingSong != null) DispatchCommand();
                else await Poll();
            }
        }
    }

    private void Describe(Button button, string name, bool enabled, bool showToolTip = false)
    {
        button.IsEnabled = enabled;
        AutomationProperties.SetName(button, name);
        string hint = !enabled ? Ui.Unsupported : controlState?.Grouped == true ? $"{name} · {Ui.GroupScope}" : name;
        AutomationProperties.SetHelpText(button, hint);
        if (!showToolTip)
        {
            if (ToolTipService.GetToolTip(button) != null) ToolTipService.SetToolTip(button, null);
            return;
        }
        if (!Equals(ToolTipService.GetToolTip(button), hint)) ToolTipService.SetToolTip(button, hint);
    }

    private void RenderControls()
    {
        if (controlState?.Can(ControlAction.Seek) != true || seekTarget != null &&
            (seekTarget.Uri != controlState.Uri || seekTarget.RoomId != controlState.RoomId ||
             seekTarget.Group != controlState.Group)) ClearSeek();
        ControlBar.Visibility = ShowWhen(ControlsVisible);
        SeekArea.Height = ControlsVisible ? 18 : 3;
        SeekArea.IsHitTestVisible = ControlsVisible && controlState!.Can(ControlAction.Seek);
        if (!ControlsVisible || controlState is not { } state)
        {
            ModesFlyout.Hide();
            return;
        }
        bool playing = snapshot?.State == Transport.Playing;
        PlayIcon.Glyph = playing ? "\uE769" : "\uE768";
        Describe(PlayButton, playing ? Ui.Pause : Ui.Play, state.Can(playing ? ControlAction.Pause : ControlAction.Play));
        Describe(PrevButton, Ui.PrevTrack, state.Can(ControlAction.Previous));
        Describe(NextButton, Ui.NextTrack, state.Can(ControlAction.Next));
        StripPlayIcon.Glyph = PlayIcon.Glyph;
        Describe(StripPlay, playing ? Ui.Pause : Ui.Play, PlayButton.IsEnabled);
        Describe(StripPrev, Ui.PrevTrack, PrevButton.IsEnabled);
        Describe(StripNext, Ui.NextTrack, NextButton.IsEnabled);
        Describe(MuteButton, state.Muted == true ? Ui.Unmute : Ui.Mute, state.Muted != null, showToolTip: true);
        RoomLevel.IsEnabled = state.Volume != null;
        if (!draggingLevel && writing == null && pendingCommand == null)
        {
            updatingLevel = true;
            RoomLevel.Value = state.Volume ?? 0;
            updatingLevel = false;
        }
        RenderMuteIcon(draggingLevel ? (int)RoomLevel.Value : state.Volume ?? 0);
        RenderPlayModes(state);
        if (failedUntil > Environment.TickCount64) State.Text = Ui.ControlFailed;
    }
}
