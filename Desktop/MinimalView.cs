using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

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

    private void RememberStrip()
    {
        stripBounds = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width / Density);
    }

    private void ToggleMinimal(object sender, RoutedEventArgs args)
    {
        if (minimal)
        {
            RememberStrip();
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
        mode = DisplayMode.Minimal;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(area.Width * .9), Pixels(Math.Clamp(stripBounds?.Width ?? 760, 360, 4096)));
        int height = Math.Min(area.Height, Pixels(style.Size * 2 + 16));
        int x = stripBounds?.X ?? area.X + (area.Width - width) / 2;
        int y = stripBounds?.Y ?? area.Y + area.Height - height - Pixels(48);
        var floating = OverlappedPresenter.Create();
        floating.SetBorderAndTitleBar(false, false);
        floating.IsMaximizable = floating.IsMinimizable = floating.IsResizable = false;
        floating.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(floating);
        AppWindow.MoveAndResize(new(Math.Clamp(x, area.X, area.X + area.Width - width),
            Math.Clamp(y, area.Y, area.Y + area.Height - height), width, height));
        MiniLine.Text = Song.Text;
        ModeChanged();
    }
}
