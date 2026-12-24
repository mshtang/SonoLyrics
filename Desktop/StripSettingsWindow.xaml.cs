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
            MotionHint.Visibility = enabled && tint < MainWindow.StripMotionThreshold
                ? Visibility.Visible : Visibility.Collapsed;
            preview(tint, text, enabled);
        }
    }

    internal void ShowAtStrip(RectInt32 area, PointInt32 origin, SizeInt32 strip)
    {
        void Fit(bool anchor)
        {
            double scale = SettingsPanel.XamlRoot.RasterizationScale;
            int Pixels(double dip) => (int)Math.Ceiling(dip * scale);
            var position = AppWindow.Position;
            var bounds = anchor ? area : DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int frameWidth = AppWindow.Size.Width - AppWindow.ClientSize.Width;
            int frameHeight = AppWindow.Size.Height - AppWindow.ClientSize.Height;
            int width = Math.Min(Pixels(320), bounds.Width - frameWidth);
            int height = Math.Min(Pixels(MeasureContentHeight(width / scale)), bounds.Height - frameHeight);
            AppWindow.ResizeClient(new(width, height));
            var size = AppWindow.Size;
            if (anchor)
            {
                int above = origin.Y - Pixels(8) - size.Height;
                int below = origin.Y + strip.Height + Pixels(8);
                position.X = origin.X + strip.Width - size.Width;
                position.Y = above >= area.Y || area.Y - above <= below + size.Height - (area.Y + area.Height)
                    ? above : below;
            }
            AppWindow.Move(new(
                Math.Clamp(position.X, bounds.X, bounds.X + Math.Max(0, bounds.Width - size.Width)),
                Math.Clamp(position.Y, bounds.Y, bounds.Y + Math.Max(0, bounds.Height - size.Height))));
        }

        SettingsPanel.Loaded += (_, _) =>
        {
            Fit(true);
            double scale = SettingsPanel.XamlRoot.RasterizationScale;
            SettingsPanel.XamlRoot.Changed += (root, _) =>
            {
                if (scale == root.RasterizationScale) return;
                scale = root.RasterizationScale;
                Fit(false);
            };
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
