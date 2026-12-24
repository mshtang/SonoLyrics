using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace SonoLyrics;

public sealed partial class StripSettingsWindow : Window
{
    internal StripSettingsWindow(int background, int font, bool dynamicBackground, Action<int, int, bool> preview)
    {
        InitializeComponent();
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
