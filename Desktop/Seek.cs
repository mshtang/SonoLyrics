using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private bool seekSent;
    private ControlState? seekTarget;
    private uint seekPointer;
    private int seekSeconds;

    private void BeginSeek(object sender, PointerRoutedEventArgs e)
    {
        if (seekTarget != null || controlState?.Can(ControlAction.Seek) != true ||
            !e.GetCurrentPoint(SeekArea).Properties.IsLeftButtonPressed || !SeekArea.CapturePointer(e.Pointer)) return;
        seekTarget = controlState;
        seekPointer = e.Pointer.PointerId;
        PreviewSeek(sender, e);
        e.Handled = true;
    }

    private void PreviewSeek(object sender, PointerRoutedEventArgs e)
    {
        if (controlState?.Can(ControlAction.Seek) != true || SeekArea.ActualWidth <= 0 ||
            seekTarget != null && seekPointer != e.Pointer.PointerId) return;
        ShowSeekPreview(e.GetCurrentPoint(SeekArea).Position.X, controlState.DurationMs!.Value);
    }

    private double progressValue;

    private void SetProgress(double percent)
    {
        progressValue = Math.Clamp(percent, 0, 100);
        UpdateProgressFill();
    }

    private void UpdateProgressFill()
    {
        double width = SeekArea.ActualWidth;
        ProgressFill.Width = width > 0 ? width * (progressValue / 100d) : 0;
    }

    private void ShowSeekPreview(double pointerX, int duration)
    {
        double width = SeekArea.ActualWidth;
        double x = Math.Clamp(pointerX, 0, width);
        seekSeconds = Math.Min((duration - 1) / 1000, (int)(duration * (x / width) / 1000));
        SeekTime.Text = Format(seekSeconds * 1000L);
        ShowBubble(SeekBubble, SeekArea, x);
        SeekDot.RenderTransform = new TranslateTransform { X = x - 5 };
        SeekDot.Visibility = Visibility.Visible;
        ProgressTrack.Height = 5;
        ProgressTrack.CornerRadius = ProgressFill.CornerRadius = new(2.5);
        if (seekTarget != null) SetProgress(100 * x / width);
    }

    private void ShowBubble(FrameworkElement bubble, FrameworkElement area, double x)
    {
        double width = area.ActualWidth;
        var origin = area.TransformToVisual(Root).TransformPoint(new(0, 0));
        bubble.Visibility = Visibility.Visible;
        bubble.Measure(new(width, double.PositiveInfinity));
        var size = bubble.DesiredSize;
        bubble.RenderTransform = new TranslateTransform
        {
            X = origin.X + Math.Clamp(x - size.Width / 2, 0, Math.Max(0, width - size.Width)),
            Y = Math.Max(0, origin.Y - size.Height - 2)
        };
    }

    private void FinishSeek(object sender, PointerRoutedEventArgs e)
    {
        if (seekTarget == null || seekPointer != e.Pointer.PointerId) return;
        PreviewSeek(sender, e);
        if (seekTarget.RoomId == controlState?.RoomId && seekTarget.Group == controlState.Group &&
            seekTarget.Uri == controlState.Uri)
            Send(ControlAction.Seek, seekSeconds);
        ClearSeek();
        e.Handled = true;
    }

    private void LeaveSeek(object sender, PointerRoutedEventArgs e)
    {
        if (seekTarget == null) ClearSeek();
    }

    private void CancelSeek(object sender, PointerRoutedEventArgs e) => ClearSeek();

    private void ClearSeek()
    {
        bool captured = seekTarget != null;
        seekTarget = null;
        SeekBubble.Visibility = SeekDot.Visibility = Visibility.Collapsed;
        ProgressTrack.Height = 3;
        ProgressTrack.CornerRadius = ProgressFill.CornerRadius = new(1.5);
        if (captured) SeekArea.ReleasePointerCaptures();
    }
}
