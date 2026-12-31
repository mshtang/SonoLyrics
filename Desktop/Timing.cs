using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private Line[]? timedLines;
    private string? timingPath;
    private int offsetMs;
    private bool overTiming, draggingTiming, timingDirty;
    private readonly DispatcherTimer timingDelay = new();

    private void LoadTiming(Lyrics? value)
    {
        SaveTiming();
        HideTiming();
        timingPath = null;
        offsetMs = 0;
        if (value is { Status: Status.Synced, Lines.Length: > 0 } && snapshot?.Track is { } track)
        {
            timingPath = Path.Combine(Folder, "timing", LyricTiming.Key(track, value));
            try
            {
                if (File.Exists(timingPath) && int.TryParse(File.ReadAllText(timingPath), out int ms)
                    && ms is >= -LyricTiming.Limit and <= LyricTiming.Limit && ms % 100 == 0) offsetMs = ms;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        timedLines = value?.Lines is { } lines ? LyricTiming.Shift(lines, offsetMs) : null;
        TimingSlider.Value = offsetMs / 100;
        TimingNotice.Text = Ui.TimingSeconds(offsetMs / 1000d);
    }

    private void SaveTiming()
    {
        if (!timingDirty || timingPath == null) return;
        timingDirty = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(timingPath)!);
            if (offsetMs == 0) File.Delete(timingPath);
            else
            {
                File.WriteAllText(timingPath + ".tmp", offsetMs.ToString());
                File.Move(timingPath + ".tmp", timingPath, true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void SetupTiming()
    {
        TimingPanel.Translation = new(0, -8, 0);
        TimingPanel.TranslationTransition = new() { Duration = TimeSpan.FromMilliseconds(180) };
        timingDelay.Tick += (_, _) =>
        {
            timingDelay.Stop();
            if (mode != DisplayMode.Normal || draggingTiming) return;
            if (overTiming && CanAdjustTiming) ShowTiming();
            else HideTiming();
        };
        Closed += (_, _) => timingDelay.Stop();
        TimingPanel.PointerEntered += (_, e) =>
        {
            if (fullscreen && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) overTiming = true;
        };
        TimingPanel.PointerExited += (_, _) =>
        {
            if (fullscreen && overTiming)
            {
                overTiming = false;
                revealControlsUntil = Environment.TickCount64 + 800;
            }
        };
        TimingSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            draggingTiming = true;
            PreviewTiming(e);
        }), true);
        TimingSlider.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => PreviewTiming(e)), true);
        TimingSlider.PointerExited += (_, _) => { if (!draggingTiming) TimingBubble.Visibility = Visibility.Collapsed; };
        TimingSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(EndTiming), true);
        TimingSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(EndTiming), true);
        TimingSlider.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(EndTiming), true);
    }

    private void EndTiming(object sender, PointerRoutedEventArgs e)
    {
        draggingTiming = false;
        TimingBubble.Visibility = Visibility.Collapsed;
        if (fullscreen) revealControlsUntil = Environment.TickCount64 + 800;
        else if (immersive) upperUntil = Environment.TickCount64 + 800;
        else if (!overTiming) DelayTiming(e.Pointer.PointerDeviceType == PointerDeviceType.Mouse ? 500 : 3000);
        SaveTiming();
    }

    private void DelayTiming(int milliseconds)
    {
        timingDelay.Stop();
        timingDelay.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timingDelay.Start();
    }

    private void PreviewTiming(PointerRoutedEventArgs e)
    {
        if (!TimingPanel.IsHitTestVisible || TimingSlider.ActualWidth <= 20) return;
        double x = e.GetCurrentPoint(TimingSlider).Position.X;
        double steps = draggingTiming ? TimingSlider.Value :
            Math.Round(Math.Clamp((x - 10) / (TimingSlider.ActualWidth - 20), 0, 1) * 200 - 100);
        TimingPreview.Text = TimingNumber(steps / 10);
        ShowBubble(TimingBubble, TimingSlider, x);
    }

    private static string TimingNumber(double seconds) => seconds.ToString("+0.0;-0.0;0.0");

    private bool CanAdjustTiming => !minimal && !browsing && snapshot?.PositionMs != null &&
        displayed?.Status == Status.Synced && timedLines is { Length: > 0 } && Picker.Visibility != Visibility.Visible;

    private void LayoutTiming()
    {
        TimingBar.Background = mode == DisplayMode.Immersive
            ? (Microsoft.UI.Xaml.Media.Brush)Root.Resources["OverlaySurfaceBackground"] : null;
        double width = Stage.ActualWidth - (immersive ? 112 : 24);
        bool compact = Stage.ActualWidth < 420;
        TimingTrack.Visibility = ShowWhen(!compact);
        TimingPanel.Width = compact ? 180 : Math.Min(480, width);
        TimingPanel.Margin = new(0, immersive ? 32 : 4, 0, 0);
        if (compact) TimingBubble.Visibility = Visibility.Collapsed;
        if (!CanAdjustTiming || mode == DisplayMode.Immersive && !ExitFocus.IsHitTestVisible ||
            fullscreen && (Footer.Visibility != Visibility.Visible || !Footer.IsHitTestVisible))
            HideTiming();
        else if (immersive) ShowTiming();
    }

    private void HideTiming()
    {
        overTiming = false;
        timingDelay.Stop();
        if (!TimingPanel.IsHitTestVisible) return;
        if (draggingTiming)
        {
            draggingTiming = false;
            SaveTiming();
        }
        TimingPanel.IsHitTestVisible = false;
        TimingPanel.Translation = new(0, -8, 0);
        TimingPanel.Opacity = 0;
        TimingBubble.Visibility = Visibility.Collapsed;
        FadeEdges();
    }

    private void LeaveTiming()
    {
        if (!overTiming) return;
        overTiming = false;
        if (TimingPanel.IsHitTestVisible) DelayTiming(500);
        else timingDelay.Stop();
    }

    private bool RevealTiming(Point p, bool mouse = false)
    {
        const double padding = 12;
        bool inside = Math.Abs(p.X - Stage.ActualWidth / 2) <= TimingPanel.Width / 2 + padding &&
            p.Y >= 0 && p.Y <= TimingPanel.Margin.Top + TimingPanel.ActualHeight + padding;
        if (!inside || !CanAdjustTiming)
        {
            if (mouse) LeaveTiming();
            else if (!draggingTiming) HideTiming();
            return false;
        }
        if (mouse)
        {
            if (!overTiming)
            {
                overTiming = true;
                if (TimingPanel.IsHitTestVisible) timingDelay.Stop();
                else DelayTiming(1000);
            }
            return TimingPanel.IsHitTestVisible;
        }
        overTiming = false;
        DelayTiming(3000);
        ShowTiming();
        return true;
    }

    private void ShowTiming()
    {
        if (TimingPanel.IsHitTestVisible) return;
        TimingSlider.Value = offsetMs / 100;
        TimingPanel.IsHitTestVisible = true;
        TimingPanel.Translation = default;
        TimingPanel.Opacity = 1;
        FadeEdges();
    }

    private void NudgeTiming(object sender, RoutedEventArgs e) =>
        TimingSlider.Value = Math.Clamp(TimingSlider.Value + int.Parse((string)((Button)sender).Tag), -100, 100);

    private void TimingChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        int ms = (int)Math.Round(e.NewValue) * 100;
        if (ms == offsetMs || displayed?.Lines is not { } lines || !TimingPanel.IsHitTestVisible) return;
        offsetMs = ms;
        timedLines = LyricTiming.Shift(lines, ms);
        TimingNotice.Text = Ui.TimingSeconds(ms / 1000d);
        if (!immersive && !overTiming && !draggingTiming) DelayTiming(3000);
        timingDirty = timingPath != null;
        ScheduleCue();
        if (!draggingTiming) SaveTiming();
    }
}
