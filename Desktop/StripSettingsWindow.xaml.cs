using Microsoft.UI.Windowing;
using Windows.Graphics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace SonoLyrics;

public sealed partial class StripSettingsWindow : Window
{
    private LocalizationService Ui { get; }

    internal StripSettingsWindow(LocalizationService ui, int background, int font, bool dynamicBackground, Action<int, int, bool> preview)
    {
        Ui = ui;
        InitializeComponent();
        Title = Ui.StripSettings;
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.IsResizable = presenter.IsMinimizable = presenter.IsMaximizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.IsShownInSwitchers = false;
        App.ConfigureTitleBar(this, DragArea);

        StripBackgroundSlider.Value = background;
        StripFontSlider.Value = font;
        DynamicBackground.IsChecked = dynamicBackground;
        DynamicBackground.Checked += (_, _) => UpdatePreview();
        DynamicBackground.Unchecked += (_, _) => UpdatePreview();
        StripBackgroundSlider.ValueChanged += (_, _) => UpdatePreview();
        StripFontSlider.ValueChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        void UpdatePreview()
        {
            int tint = (int)StripBackgroundSlider.Value, text = (int)StripFontSlider.Value;
            StripBackgroundValue.Text = $"{tint}%";
            StripFontValue.Text = $"{text}%";
            bool enabled = DynamicBackground.IsChecked == true;
            MotionHint.Opacity = enabled && tint < MainWindow.StripMotionThreshold ? .75 : 0;
            preview(tint, text, enabled);
        }
    }

    internal void ShowAtStrip(RectInt32 area, PointInt32 origin, SizeInt32 strip)
    {
        SettingsPanel.Loaded += (_, _) =>
        {
            double scale = SettingsPanel.XamlRoot.RasterizationScale;
            int Pixels(double dip) => (int)Math.Ceiling(dip * scale);
            int width = Pixels(320);
            int height = Pixels(MeasureContentHeight(320));
            AppWindow.ResizeClient(new(width, height));
            // WinUI 3 ResizeClient can add a standard caption height when content extends into the title bar.
            int extraWidth = AppWindow.ClientSize.Width - width;
            int extraHeight = AppWindow.ClientSize.Height - height;
            if (extraWidth > 0 || extraHeight > 0)
                AppWindow.Resize(new(
                    Math.Max(1, AppWindow.Size.Width - Math.Max(0, extraWidth)),
                    Math.Max(1, AppWindow.Size.Height - Math.Max(0, extraHeight))));
            var size = AppWindow.Size;
            int above = origin.Y - Pixels(8) - size.Height;
            int below = origin.Y + strip.Height + Pixels(8);
            int x = origin.X + strip.Width - size.Width;
            int y = above >= area.Y || area.Y - above <= below + size.Height - (area.Y + area.Height)
                ? above : below;
            AppWindow.Move(new(
                Math.Clamp(x, area.X, area.X + Math.Max(0, area.Width - size.Width)),
                Math.Clamp(y, area.Y, area.Y + Math.Max(0, area.Height - size.Height))));
        };
        Activate();
    }

    internal double MeasureContentHeight(double width)
    {
        SettingsPanel.Measure(new(width, double.PositiveInfinity));
        return SettingsPanel.DesiredSize.Height + (ExtendsContentIntoTitleBar ? DragArea.Height : 0);
    }

    private void ResetStripOpacity(object sender, RoutedEventArgs args)
    {
        DynamicBackground.IsChecked = false;
        StripBackgroundSlider.Value = 35;
        StripFontSlider.Value = 100;
    }

    private void Dismiss(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Close();
    }
}
