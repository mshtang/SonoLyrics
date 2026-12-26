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
    private bool updatingLevel, draggingLevel, touchingVolume;
    private long failedUntil, lastVolumeWrite;
    private readonly DispatcherTimer levelTimer = new();
    private readonly DispatcherTimer volumeHover = new();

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
        ControlBar.SizeChanged += (_, _) => { if (controlState != null) RenderPlayModes(controlState); };
        levelTimer.Tick += (_, _) => { levelTimer.Stop(); DispatchCommand(); };
        volumeHover.Tick += (_, _) =>
        {
            volumeHover.Stop();
            ShowVolume(VolumePanel.Visibility != Visibility.Visible);
        };
        VolumeButton.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) ScheduleVolume(true);
        };
        VolumeButton.PointerExited += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) ScheduleVolume(false);
        };
        VolumePanel.PointerEntered += (_, _) => volumeHover.Stop();
        VolumePanel.PointerExited += (_, e) =>
        {
            if (!draggingLevel && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) ScheduleVolume(false);
        };
        VolumeButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
            touchingVolume = e.Pointer.PointerDeviceType != PointerDeviceType.Mouse), true);
        VolumeButton.PointerWheelChanged += (_, e) =>
        {
            if (controlState?.Volume == null) return;
            ShowVolume(true);
            RoomLevel.Value = Math.Clamp(RoomLevel.Value + 2 * Math.Sign(e.GetCurrentPoint(Root).Properties.MouseWheelDelta), 0, 100);
            e.Handled = true;
        };
        RoomLevel.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => draggingLevel = true), true);
        RoomLevel.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => draggingLevel = false), true);
        RoomLevel.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            draggingLevel = false;
            var p = e.GetCurrentPoint(VolumePanel).Position;
            if (p.X < 0 || p.Y < 0 || p.X > VolumePanel.ActualWidth || p.Y > VolumePanel.ActualHeight)
                ScheduleVolume(false);
        }), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (VolumePanel.Visibility != Visibility.Visible) return;
            var p = e.GetCurrentPoint(VolumePanel).Position;
            if (p.X < 0 || p.Y < 0 || p.X > VolumePanel.ActualWidth || p.Y > VolumePanel.ActualHeight)
                ShowVolume(false);
        }), true);
        Closed += (_, _) => ResetControls();
    }

    private long revealControlsUntil;
    private bool overControls;
    private bool HoldingControls => overControls || draggingLevel || seekTarget != null ||
        VolumePanel.Visibility == Visibility.Visible || MoreModes.Flyout.IsOpen;

    private void LayoutControls()
    {
        bool overlay = immersive && ControlsVisible;
        Footer.Visibility = ShowWhen(overlay || mode == DisplayMode.Normal &&
            (Empty.Visibility == Visibility.Collapsed || ControlsVisible));
        Grid.SetRow(Footer, overlay ? 3 : 4);
        Footer.VerticalAlignment = VerticalAlignment.Bottom;
        Footer.Padding = overlay ? new(14, 6, 14, 12) : Compact ? new(18, 4, 18, 8) : new(26, 6, 26, 14);
        Footer.CornerRadius = new(18);
        Footer.Background = overlay && !fullscreen ? (Microsoft.UI.Xaml.Media.Brush)Root.Resources["ToolbarMenuBackground"] : null;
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
        foreach (var button in new[] { PlayButton, NextButton, PrevButton, VolumeButton, MoreModes, ShuffleButton, RepeatButton })
            button.IsTabStop = visible;
    }

    private void ResetControls()
    {
        draggingLevel = false;
        failedUntil = 0;
        ClearSeek();
        seekSent = false;
        controlState = null;
        pendingCommand = null;
        writing?.Cancel();
        levelTimer.Stop();
        ShowVolume(false);
    }

    private void ScheduleVolume(bool open)
    {
        volumeHover.Stop();
        if (open == (VolumePanel.Visibility == Visibility.Visible)) return;
        volumeHover.Interval = TimeSpan.FromMilliseconds(open ? 250 : 500);
        volumeHover.Start();
    }

    private void ShowVolume(bool open)
    {
        volumeHover.Stop();
        if (open && ControlsVisible && !minimal && Picker.Visibility == Visibility.Collapsed)
        {
            var point = VolumeButton.TransformToVisual(Root).TransformPoint(new(0, 0));
            VolumePanel.Margin = new(0, 0, Math.Max(0, Root.ActualWidth - point.X - 42), Math.Max(0, Root.ActualHeight - point.Y));
            VolumePanel.Visibility = Visibility.Visible;
        }
        else VolumePanel.Visibility = Visibility.Collapsed;
    }

    private void VolumeClick(object sender, RoutedEventArgs e)
    {
        if (touchingVolume || controlState?.Muted == null) ShowVolume(true);
        else MuteClick(sender, e);
        touchingVolume = false;
    }

    private void MuteClick(object sender, RoutedEventArgs e) =>
        Send(ControlAction.Mute, controlState?.Muted == true ? 0 : 1);

    private void VolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (updatingLevel || controlState == null) return;
        VolumeLabel.Text = ((int)e.NewValue).ToString();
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
        if (busy || pendingCommand is not { } cmd || lifetime.IsCancellationRequested) return;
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
                if (pendingCommand != null) DispatchCommand();
                else await Poll();
            }
        }
    }

    private void Describe(Button button, string name, bool enabled)
    {
        button.IsEnabled = enabled;
        AutomationProperties.SetName(button, name);
        string hint = !enabled ? Ui.Unsupported : controlState?.Grouped == true ? $"{name} · {Ui.GroupScope}" : name;
        AutomationProperties.SetHelpText(button, hint);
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
            ShowVolume(false);
            return;
        }
        bool playing = snapshot?.State == Transport.Playing;
        RenderPlayModes(state);
        PlayIcon.Glyph = playing ? "\uE769" : "\uE768";
        Describe(PlayButton, playing ? Ui.Pause : Ui.Play, state.Can(playing ? ControlAction.Pause : ControlAction.Play));
        Describe(PrevButton, Ui.PrevTrack, state.Can(ControlAction.Previous));
        Describe(NextButton, Ui.NextTrack, state.Can(ControlAction.Next));
        StripPlayIcon.Glyph = PlayIcon.Glyph;
        Describe(StripPlay, playing ? Ui.Pause : Ui.Play, PlayButton.IsEnabled);
        Describe(StripPrev, Ui.PrevTrack, PrevButton.IsEnabled);
        Describe(StripNext, Ui.NextTrack, NextButton.IsEnabled);
        Describe(VolumeButton, Ui.RoomVolume, state.Volume != null || state.Muted != null);
        Describe(MuteButton, state.Muted == true ? Ui.Unmute : Ui.Mute, state.Muted != null);
        VolumeIcon.Glyph = state.Muted == true || state.Volume == 0 ? "\uE74F" :
            state.Volume < 34 ? "\uE993" : state.Volume < 67 ? "\uE994" : "\uE995";
        MuteIcon.Glyph = state.Muted == true ? "\uE767" : "\uE74F";
        RoomLevel.IsEnabled = state.Volume != null;
        if (!draggingLevel && writing == null && pendingCommand == null)
        {
            updatingLevel = true;
            RoomLevel.Value = state.Volume ?? 0;
            VolumeLabel.Text = state.Volume?.ToString() ?? "—";
            updatingLevel = false;
        }
        if (state.Grouped) State.Text = Ui.GroupScope;
        if (failedUntil > Environment.TickCount64) State.Text = Ui.ControlFailed;
    }
}
