using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private StripSettingsWindow? stripSettings;
    private int stripBackground = 35, stripFont = 100;
    private bool stripMotion;
    internal const int StripMotionThreshold = 80;
    private bool UseStripMotion => minimal && stripMotion && stripBackground >= StripMotionThreshold;

    private void UpdateStripTint()
    {
        if (!minimal) return;
        StripTint.Background = UseStripMotion ? null :
            style.Colors && coverColors != null ? StripGradient(coverColors) : Backdrop.Background;
    }

    private static LinearGradientBrush StripGradient(byte[] bgra)
    {
        // Collapse the 3x3 cover samples vertically so a bright row cannot span the strip.
        var brush = new LinearGradientBrush { StartPoint = new(0, .5), EndPoint = new(1, .5) };
        for (int column = 0; column < 3; column++)
        {
            double Average(int channel)
            {
                int i = column * 4 + channel;
                return (bgra[i] + bgra[i + 12] + bgra[i + 24]) / 3d;
            }

            double r = Average(2), g = Average(1), b = Average(0);
            // Compress highlights with a common multiplier to preserve the hue.
            double luma = .2126 * r + .7152 * g + .0722 * b;
            double scale = .85 / (1 + luma / 185);
            byte Tone(double value) => (byte)Math.Round(value * scale);
            brush.GradientStops.Add(new GradientStop
            {
                Offset = column / 2d,
                Color = Color.FromArgb(255, Tone(r), Tone(g), Tone(b))
            });
        }
        return brush;
    }

    private void ApplyStripOpacity()
    {
        StripTint.Opacity = stripBackground / 100d;
        MiniCanvas.Opacity = StripHint.Opacity = stripFont / 100d;
    }

    private void ShowStripSettings(object sender, RoutedEventArgs args)
    {
        if (stripSettings != null)
        {
            stripSettings.Activate();
            return;
        }

        var window = new StripSettingsWindow(Ui, stripBackground, stripFont, stripMotion, (background, font, motion) =>
        {
            bool wasMoving = UseStripMotion;
            stripBackground = background;
            stripFont = font;
            stripMotion = motion;
            ApplyStripOpacity();
            if (wasMoving != UseStripMotion) UpdateBackgroundMotion();
        });
        stripSettings = window;
        window.Closed += (_, _) =>
        {
            stripSettings = null;
#if !LAYOUT_CHECK
            Save();
#endif
        };

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var origin = AppWindow.Position;
        var size = AppWindow.Size;
        // Move to the strip monitor before measuring against the tool window's own DPI.
        ((OverlappedPresenter)window.AppWindow.Presenter).IsAlwaysOnTop = presenter.IsAlwaysOnTop;
        window.AppWindow.Move(origin);
        window.ShowAtStrip(area, origin, size);
    }
}
