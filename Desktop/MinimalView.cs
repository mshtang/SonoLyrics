using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private sealed record StripBounds(int X, int Y, double Width);
    private StripBounds? stripBounds;
    private RectInt32 previousWindow;
    private bool wasMaximized;
    private bool minimal => mode == DisplayMode.Minimal;
    private double Density => Root.XamlRoot.RasterizationScale;
    private int Pixels(double dip) => (int)Math.Round(dip * Density);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);

    private delegate nint FrameProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    private static readonly FrameProc StripFrame = HandleStripFrame;

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint hwnd, FrameProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hwnd, FrameProc proc, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    // WinUI retains WS_DLGFRAME on fixed-size presenters. Use the entire window
    // as client area during WM_NCCALCSIZE, including when moving between displays.
    private static nint HandleStripFrame(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
        => message == 0x0083 ? 0 : DefSubclassProc(hwnd, message, wParam, lParam);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    private void SetStripBorder(bool hidden)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hidden) SetWindowSubclass(hwnd, StripFrame, 1, 0);
        else RemoveWindowSubclass(hwnd, StripFrame, 1);
        // FRAMECHANGED | NOACTIVATE | NOZORDER | NOMOVE | NOSIZE
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, 0x37);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const int borderColor = 34; // DWMWA_BORDER_COLOR
        uint color = hidden ? 0xFFFFFFFEu : 0xFFFFFFFFu; // NONE / DEFAULT
        DwmSetWindowAttribute(hwnd, borderColor, ref color, sizeof(uint));
    }

    private void RememberStrip()
    {
        stripBounds = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width / Density);
    }

    private void ToggleMinimal(object sender, RoutedEventArgs args)
    {
        if (minimal)
        {
            pan.Stop();
            turn.Stop();
            previewRevision++;
            syllable = -1;
            if (highlighted >= 0) rows[highlighted].Original.TextHighlighters.Clear();
            RememberStrip();
            SetStripBorder(false);
            AppWindow.SetPresenter(presenter);
            AppWindow.MoveAndResize(previousWindow);
            if (wasMaximized) presenter.Maximize();
            mode = DisplayMode.Normal;
            ModeChanged();
            ScheduleCue();
            return;
        }
        if (mode != DisplayMode.Normal || manualRevision != null) return;
        ClosePicker();
        if (browsing) ResumeFollow(this, new());
        motion.Stop();
        wasMaximized = presenter.State == OverlappedPresenterState.Maximized;
        if (wasMaximized) presenter.Restore();
        previousWindow = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        restoredSize = AppWindow.Size;
        syllable = -1;
        UpdateInterlude(null);
        mode = DisplayMode.Minimal;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(area.Width * .9), Pixels(Math.Clamp(stripBounds?.Width ?? 760, 360, 4096)));
        int height = Math.Min(area.Height, Pixels(80));
        int x = stripBounds?.X ?? area.X + (area.Width - width) / 2;
        int y = stripBounds?.Y ?? area.Y + area.Height - height - Pixels(48);
        var floating = OverlappedPresenter.Create();
        floating.IsMaximizable = floating.IsMinimizable = floating.IsResizable = false;
        floating.SetBorderAndTitleBar(false, false);
        floating.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(floating);
        AppWindow.MoveAndResize(new(Math.Clamp(x, area.X, area.X + area.Width - width),
            Math.Clamp(y, area.Y, area.Y + area.Height - height), width, height));
        SetStripBorder(true);
        ModeChanged();
        ScheduleCue();
    }

    private uint? dragPointer;
    private PointInt32 dragStart;
    private RectInt32 dragBounds;
    private int edge;
    private bool dragging;

    private void CloseApp(object sender, RoutedEventArgs args) => Close();

    private void RestoreStrip(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
            ToggleMinimal(sender, e);
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointInt32 point);

    [DllImport("user32.dll")]
    private static extern bool GetPointerInfo(uint pointerId, out PointerInfo info);

    // POINTER_INFO on the desktop project's x64 target. Only ptPixelLocation is needed.
    [StructLayout(LayoutKind.Explicit, Size = 96)]
    private struct PointerInfo
    {
        [FieldOffset(32)] public PointInt32 PixelLocation;
    }

    private static bool ScreenPoint(PointerRoutedEventArgs e, out PointInt32 point)
    {
        // A queued client coordinate may predate the last AppWindow.Move.
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
            return GetCursorPos(out point);
        bool found = GetPointerInfo(e.Pointer.PointerId, out var info);
        point = info.PixelLocation;
        return found;
    }

    private void BeginDrag(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Strip);
        if (!point.Properties.IsLeftButtonPressed || dragPointer != null ||
            !ScreenPoint(e, out dragStart) || !Grip.CapturePointer(e.Pointer)) return;
        dragPointer = e.Pointer.PointerId;
        dragBounds = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        edge = point.Position.X < 10 ? -1 : point.Position.X > Strip.ActualWidth - 10 ? 1 : 0;
    }

    private void MoveStrip(object sender, PointerRoutedEventArgs e)
    {
        if (dragPointer != e.Pointer.PointerId || !ScreenPoint(e, out var point)) return;
        MoveStripTo(point);
    }

    private void MoveStripTo(PointInt32 point)
    {
        int dx = point.X - dragStart.X, dy = point.Y - dragStart.Y;
        if (!dragging && Math.Max(Math.Abs(dx), Math.Abs(dy)) < Pixels(5)) return;
        dragging = true;
        if (touchUntil > 0) { touchUntil = 0; UpdateChrome(); }
        SetHover(false);
        var bounds = dragBounds;
        if (edge == 0)
        {
            var target = new PointInt32(bounds.X + dx, bounds.Y + dy);
            if (!AppWindow.Position.Equals(target)) AppWindow.Move(target);
        }
        else
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min(area.Width, Math.Max(Pixels(360), bounds.Width + edge * dx));
            if (edge < 0) bounds.X += bounds.Width - width;
            bounds.Width = width;
            if (width != AppWindow.Size.Width) AppWindow.MoveAndResize(bounds);
        }
    }

    private void EndDrag(object sender, PointerRoutedEventArgs e)
    {
        if (dragPointer != e.Pointer.PointerId) return;
        dragPointer = null;
        dragging = false;
        Grip.ReleasePointerCapture(e.Pointer);
    }

    private readonly Storyboard pan = new();
    private (string Text, string Next, double Width, double Height, int Index, Transport? State)? stripLayout;

    private void RenderStrip(long? position)
    {
        if (!minimal || Root.ActualWidth <= 36 || Root.ActualHeight <= 0) return;
        var lines = displayed?.Lines;
        int index = lines != null && position.HasValue ? highlighted : -1;
        string text = lines == null || position == null
            ? snapshot?.Track == null ? Message.Text : Song.Text + (Artist.Text.Length == 0 ? "" : " · " + Artist.Text)
            : index < 0 || position >= LyricCursor.GapStart(lines, index) ? "♫" : lines[index].Text;
        double width = Root.ActualWidth - 36, height = Root.ActualHeight;
        string next = lines != null && position != null && index + 1 < lines.Length
            ? lines[index + 1].Text : "";
        var layout = (text, next, width, height, index, snapshot?.State);
        if (stripLayout == layout) return;
        bool changed = stripLayout?.Text != text || stripLayout?.Index != index;
        bool advance = stripLayout is { } old && old.Index + 1 == index && old.Next == text
            && old.Width == width && old.Height == height && text.Length > 0;
        bool relayout = changed || stripLayout?.Next != next || stripLayout?.Width != width || stripLayout?.Height != height;
        stripLayout = layout;
        if (relayout) turn.Stop();
        if (advance)
        {
            MiniOld.Text = MiniLine.Text;
            MiniOld.FontSize = MiniLine.FontSize;
            Canvas.SetLeft(MiniOld, Canvas.GetLeft(MiniCurrent) + MiniShift.X);
            Canvas.SetTop(MiniOld, Canvas.GetTop(MiniCurrent));
        }
        pan.Stop();
        pan.Children.Clear();
        MiniClip.Rect = new(0, 0, width, height);
        if (changed)
        {
            MiniLine.TextHighlighters.Clear();
            MiniLine.Text = text;
        }
        MiniLine.FontSize = 26;
        var unlimited = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        MiniLine.Measure(unlimited);
        if (MiniLine.DesiredSize.Width > width)
        {
            MiniLine.FontSize = Math.Max(18, Math.Floor(MiniLine.FontSize * width / MiniLine.DesiredSize.Width));
            MiniLine.Measure(unlimited);
        }
        double overflow = MiniLine.DesiredSize.Width - width;
        Canvas.SetLeft(MiniCurrent, Math.Max(0, -overflow / 2));
        double center = next.Length == 0 ? height / 2 : height / 2 - 15;
        Canvas.SetTop(MiniCurrent, center - MiniLine.DesiredSize.Height / 2);
        if (relayout) LayoutPreview(next, width, height, center, advance, changed);
        MiniShift.X = 0;
        if (overflow <= 0) return;
        double elapsed = 0, duration = Math.Max(4000, overflow * 30);
        if (index >= 0 && lines != null)
        {
            var line = lines[index];
            elapsed = Math.Max(0, position!.Value - line.StartMs);
            long end = LyricCursor.GapStart(lines, index) ?? line.EndMs ??
                (index + 1 < lines.Length ? lines[index + 1].StartMs : line.StartMs + (long)duration);
            duration = end - line.StartMs;
        }
        duration = Math.Max(500, duration - 500);
        MiniShift.X = -overflow * Math.Clamp(elapsed / duration, 0, 1);
        if (elapsed >= duration || snapshot?.State == Transport.Paused) return;
        var slide = new DoubleAnimation { To = -overflow, Duration = TimeSpan.FromMilliseconds(duration - elapsed) };
        Storyboard.SetTarget(slide, MiniShift);
        Storyboard.SetTargetProperty(slide, "X");
        pan.Children.Add(slide);
        pan.Begin();
    }
}
