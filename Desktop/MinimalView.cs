using Microsoft.UI.Windowing;
using Microsoft.UI.Input;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Composition;
using WinRT;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private sealed record StripBounds(int X, int Y, double Width, double Height = 80);
    private const int MinStripHeight = 40;
    private StripBounds? stripBounds;
    private RectInt32 previousWindow;
    private bool wasMaximized;
    private bool minimal => mode == DisplayMode.Minimal;
    private double Density => Root.XamlRoot.RasterizationScale;
    private int Pixels(double dip) => (int)Math.Round(dip * Density);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);

    private delegate nint FrameProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    private FrameProc? stripFrame;

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint hwnd, FrameProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hwnd, FrameProc proc, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public PointInt32 Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out WindowRect bounds);

    private nint HandleStripFrame(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x0083) return 0; // WM_NCCALCSIZE: draw across the full window.
        if (message == 0x0084 && GetWindowRect(hwnd, out var rect)) // WM_NCHITTEST
        {
            int x = (short)lParam, y = (short)(lParam >> 16);
            int grip = Pixels(8);
            int horizontal = x < rect.Left + grip ? -1 : x >= rect.Right - grip ? 1 : 0;
            int vertical = y < rect.Top + grip ? -1 : y >= rect.Bottom - grip ? 1 : 0;
            return StripHit(horizontal, vertical);
        }
        var result = DefSubclassProc(hwnd, message, wParam, lParam);
        if (message == 0x0232) QueueResizeBorders(); // WM_EXITSIZEMOVE
        if (message == 0x0024) // WM_GETMINMAXINFO
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int maxWidth = (int)(area.Width * .9), maxHeight = Math.Min(area.Height, Pixels(160));
            var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            limits.MinTrackSize = new(Math.Min(Pixels(360), maxWidth), Math.Min(Pixels(MinStripHeight), maxHeight));
            limits.MaxTrackSize = new(maxWidth, maxHeight);
            Marshal.StructureToPtr(limits, lParam, false);
        }
        return result;
    }

    private static int StripHit(int horizontal, int vertical) => (horizontal, vertical) switch
    {
        (-1, -1) => 13, (0, -1) => 12, (1, -1) => 14, // HTTOPLEFT, HTTOP, HTTOPRIGHT
        (-1, 0) => 10, (1, 0) => 11,                 // HTLEFT, HTRIGHT
        (-1, 1) => 16, (0, 1) => 15, (1, 1) => 17,   // HTBOTTOMLEFT, HTBOTTOM, HTBOTTOMRIGHT
        _ => 1 // HTCLIENT
    };

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    private void SetStripBorder(bool hidden)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        stripFrame ??= HandleStripFrame;
        if (hidden)
        {
            SetWindowSubclass(hwnd, stripFrame, 1, 0);
            Strip.SizeChanged += ResizeBorders;
            QueueResizeBorders();
        }
        else
        {
            RemoveWindowSubclass(hwnd, stripFrame, 1);
            Strip.SizeChanged -= ResizeBorders;
            var input = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            foreach (var side in new[] { NonClientRegionKind.TopBorder, NonClientRegionKind.BottomBorder,
                NonClientRegionKind.LeftBorder, NonClientRegionKind.RightBorder }) input.ClearRegionRects(side);
        }
        // FRAMECHANGED | NOACTIVATE | NOZORDER | NOMOVE | NOSIZE
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, 0x37);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const int cornerPreference = 33; // DWMWA_WINDOW_CORNER_PREFERENCE
        uint corner = hidden ? 2u : 0u; // ROUND / DEFAULT
        DwmSetWindowAttribute(hwnd, cornerPreference, ref corner, sizeof(uint));
        const int borderColor = 34; // DWMWA_BORDER_COLOR
        uint color = hidden ? 0xFFFFFFFEu : 0xFFFFFFFFu; // NONE / DEFAULT
        DwmSetWindowAttribute(hwnd, borderColor, ref color, sizeof(uint));
    }

    private void ResizeBorders(object sender, SizeChangedEventArgs args) => QueueResizeBorders();

    // Let WinUI finish recalculating the title bar before registering the new borders.
    private void QueueResizeBorders() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (!minimal || lifetime.IsCancellationRequested) return;
        int w = AppWindow.Size.Width, h = AppWindow.Size.Height, g = Pixels(8);
        var input = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        input.SetRegionRects(NonClientRegionKind.TopBorder, [new(0, 0, w, g)]);
        input.SetRegionRects(NonClientRegionKind.BottomBorder, [new(0, h - g, w, g)]);
        input.SetRegionRects(NonClientRegionKind.LeftBorder, [new(0, 0, g, h)]);
        input.SetRegionRects(NonClientRegionKind.RightBorder, [new(w - g, 0, g, h)]);
    });

    private DesktopAcrylicController? acrylic;
    private readonly Microsoft.UI.Xaml.Media.Brush normalBackground;

    private void SetStripBackdrop(bool enabled)
    {
        acrylic?.Dispose();
        acrylic = null;
        if (enabled && DesktopAcrylicController.IsSupported())
        {
            // Let the strip supply the colour, with system blur behind it.
            var controller = new DesktopAcrylicController();
            controller.SetSystemBackdropConfiguration(new SystemBackdropConfiguration { IsInputActive = true });
            controller.TintOpacity = 0;
            controller.LuminosityOpacity = 0;
            controller.FallbackColor = Windows.UI.Color.FromArgb(255, 40, 50, 60);
            if (controller.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>()))
                acrylic = controller;
            else controller.Dispose();
        }
        Root.Background = acrylic == null ? normalBackground : null;
        Backdrop.Visibility = Shade.Visibility = ShowWhen(!enabled);
        if (!enabled) StripTint.Opacity = 1;
        if (!enabled) StripTint.Background = null;
    }

    private static void AddTextShadow(Grid host, TextBlock text)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        var shadow = compositor.CreateDropShadow();
        shadow.Mask = text.GetAlphaMask();
        shadow.BlurRadius = 5;
        shadow.Opacity = .85f;
        shadow.Offset = new(0, 1, 0);
        var visual = compositor.CreateSpriteVisual();
        visual.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        visual.Shadow = shadow;
        ElementCompositionPreview.SetElementChildVisual(host, visual);
    }

    private void RememberStrip()
    {
        stripBounds = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width / Density, AppWindow.Size.Height / Density);
    }

    private void ToggleMinimal(object sender, RoutedEventArgs args)
    {
        if (minimal)
        {
            stripSettings?.Close();
            pan.Stop();
            turn.Stop();
            SetStripBackdrop(false);
            syllable = -1;
            if (highlighted >= 0) rows[highlighted].Original.TextHighlighters.Clear();
            RememberStrip();
            SetStripBorder(false);
            AppWindow.SetPresenter(presenter);
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                ExtendsContentIntoTitleBar = true;
                SetTitleBar(DragArea);
            }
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
        int width = Math.Min((int)(area.Width * .9), Pixels(Math.Max(stripBounds?.Width ?? 760, 360)));
        int height = Math.Min(area.Height, Pixels(Math.Clamp(stripBounds?.Height ?? 80, MinStripHeight, 160)));
        int x = stripBounds?.X ?? area.X + (area.Width - width) / 2;
        int y = stripBounds?.Y ?? area.Y + area.Height - height - Pixels(48);
        var floating = OverlappedPresenter.Create();
        // The extended WinUI title bar otherwise leaves a one-pixel line above the acrylic.
        if (ExtendsContentIntoTitleBar)
        {
            SetTitleBar(null);
            ExtendsContentIntoTitleBar = false;
        }
        floating.IsMaximizable = floating.IsMinimizable = false;
        floating.IsResizable = true;
        floating.SetBorderAndTitleBar(true, false);
        floating.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(floating);
        AppWindow.MoveAndResize(new(Math.Clamp(x, area.X, area.X + area.Width - width),
            Math.Clamp(y, area.Y, area.Y + area.Height - height), width, height));
        SetStripBorder(true);
        SetStripBackdrop(true);
        ApplyStripOpacity();
        ModeChanged();
        ScheduleCue();
    }

    private uint? dragPointer;
    private PointInt32 dragStart;
    private RectInt32 dragBounds;
    private int edge, verticalEdge;
    private bool dragging;

    private void CheckStripExit(PointInt32 mouse)
    {
        var origin = AppWindow.Position;
        if (mouse.X < origin.X || mouse.Y < origin.Y ||
            mouse.X >= origin.X + AppWindow.Size.Width || mouse.Y >= origin.Y + AppWindow.Size.Height)
            SetHover(false);
    }

    private void SearchFromStrip(object sender, RoutedEventArgs args)
    {
        if (!minimal || displayed?.Status != Status.Missing || snapshot?.Track == null) return;
        ToggleMinimal(sender, args);
        OpenSearch(sender, args);
    }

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
        if (!point.Properties.IsLeftButtonPressed || dragPointer != null || !Grip.CapturePointer(e.Pointer)) return;
        dragPointer = e.Pointer.PointerId;
        dragBounds = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        dragStart = new(dragBounds.X + Pixels(point.Position.X), dragBounds.Y + Pixels(point.Position.Y));
        edge = point.Position.X < 8 ? -1 : point.Position.X > Strip.ActualWidth - 8 ? 1 : 0;
        verticalEdge = point.Position.Y < 8 ? -1 : point.Position.Y > Strip.ActualHeight - 8 ? 1 : 0;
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
        if (edge == 0 && verticalEdge == 0)
        {
            var target = new PointInt32(bounds.X + dx, bounds.Y + dy);
            if (!AppWindow.Position.Equals(target)) AppWindow.Move(target);
        }
        else
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min((int)(area.Width * .9), Math.Max(Pixels(360), bounds.Width + edge * dx));
            int height = Math.Min(area.Height, Math.Clamp(bounds.Height + verticalEdge * dy, Pixels(MinStripHeight), Pixels(160)));
            if (edge < 0) bounds.X += bounds.Width - width;
            if (verticalEdge < 0) bounds.Y += bounds.Height - height;
            bounds.Width = width;
            bounds.Height = height;
            if (width != AppWindow.Size.Width || height != AppWindow.Size.Height) AppWindow.MoveAndResize(bounds);
        }
    }

    private void ReleaseDrag(object sender, PointerRoutedEventArgs e)
    {
        MoveStrip(sender, e);
        EndDrag(sender, e);
    }

    private void EndDrag(object sender, PointerRoutedEventArgs e)
    {
        if (dragPointer != e.Pointer.PointerId) return;
        dragPointer = null;
        dragging = false;
        Grip.ReleasePointerCapture(e.Pointer);
    }

    private readonly Storyboard pan = new();
    private (string Text, string Next, string Hint, double Width, double Height, int Index, Transport? State)? stripLayout;

    private void RenderStrip(long? position)
    {
        if (!minimal || Root.ActualWidth <= 36 || Root.ActualHeight <= 0) return;
        var lines = displayed?.Lines;
        int index = lines != null && position.HasValue ? highlighted : -1;
        string text = lines == null || position == null
            ? snapshot?.Track == null ? Message.Text : Song.Text + (Artist.Text.Length == 0 ? "" : " · " + Artist.Text)
            : index < 0 || position >= LyricCursor.GapStart(lines, index) ? "♫" : lines[index].Text;
        double height = Root.ActualHeight;
        bool single = height <= 60;
        bool showCover = !single && Cover.Source != null;
        bool searchOnly = single && displayed?.Status == Status.Missing;
        double inset = StripSleeve.Margin.Left;
        double coverSize = height - 2 * inset;
        double left = showCover ? inset + coverSize + 14 : searchOnly ? 48 : 18;
        double width = Root.ActualWidth - left - 18;
        if (width <= 0) return;
        string next = !single && lines != null && position != null && index + 1 < lines.Length
            ? lines[index + 1].Text : "";
        string hint = single || snapshot?.Track == null ? "" : displayed?.Status switch
        {
            Status.Missing => Ui.NotFound,
            Status.Unavailable => Ui.Unavailable,
            null => lyrics.Pending == null ? Ui.Loading : Ui.Choosing,
            _ => ""
        };
        var layout = (text, next, hint, width, height, index, snapshot?.State);
        if (stripLayout == layout) return;
        bool changed = stripLayout?.Text != text || stripLayout?.Index != index || stripLayout?.Hint != hint;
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
        StripSleeve.Visibility = ShowWhen(showCover);
        if (showCover) StripSleeve.Width = StripSleeve.Height = coverSize;
        MiniCanvas.Margin = new(left, 0, 18, 0);
        MiniClip.Rect = new(0, 0, width, height);
        StripTransport.Margin = new(8, Math.Min(8, (height - 28) / 2), 0, 0);
        StripActions.Margin = new(0, Math.Min(8, (height - 28) / 2), 8, 0);
        if (changed)
        {
            syllable = -1;
            MiniLine.TextHighlighters.Clear();
            MiniLine.Text = text;
        }
        StripHint.Visibility = ShowWhen(searchOnly || hint.Length > 0);
        StripHint.HorizontalAlignment = searchOnly ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        StripStatus.Visibility = SearchLabel.Visibility = ShowWhen(!single);
        StripSearch.Visibility = ShowWhen(displayed?.Status == Status.Missing);
        if (searchOnly)
        {
            StripHint.Margin = new(12, 0, 0, 0);
            StripHint.Height = height;
        }
        else if (hint.Length > 0)
        {
            StripStatus.Text = hint;
            StripStatus.FontSize = SearchLabel.FontSize = Math.Clamp(Math.Round(height * .2), 13, 20);
            StripHint.Margin = new(left, height * .5, 18, 0);
            StripHint.Height = height * .46;
        }
        MiniLine.FontSize = single ? Math.Clamp(Math.Round(height * .45), 18, 24)
            : Math.Clamp(Math.Round(height * 26 / 80), 18, 52);
        var unlimited = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        MiniLine.Measure(unlimited);
        if (MiniLine.DesiredSize.Width > width)
        {
            MiniLine.FontSize = Math.Max(18, Math.Floor(MiniLine.FontSize * width / MiniLine.DesiredSize.Width));
            MiniLine.Measure(unlimited);
        }
        double overflow = MiniLine.DesiredSize.Width - width;
        Canvas.SetLeft(MiniCurrent, Math.Max(0, -overflow / 2));
        double center = next.Length == 0 && hint.Length == 0 ? height / 2 : height * .3125;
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
