using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private bool lineSeek = true, seekSent;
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
        double width = SeekArea.ActualWidth;
        double x = Math.Clamp(e.GetCurrentPoint(SeekArea).Position.X, 0, width);
        int duration = controlState.DurationMs!.Value;
        seekSeconds = Math.Min((duration - 1) / 1000, (int)(duration * (x / width) / 1000));
        SeekTime.Text = Format(seekSeconds * 1000L);
        SeekBubble.RenderTransform = new TranslateTransform { X = Math.Clamp(x - 24, 0, Math.Max(0, width - 52)), Y = -30 };
        SeekDot.RenderTransform = new TranslateTransform { X = x - 5 };
        SeekBubble.Visibility = SeekDot.Visibility = Visibility.Visible;
        Progress.Height = 5;
        if (seekTarget != null) Progress.Value = 100 * x / width;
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
        Progress.Height = 3;
        if (captured) SeekArea.ReleasePointerCaptures();
    }
}
