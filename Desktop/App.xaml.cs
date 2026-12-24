using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;

namespace SonoLyrics;

public sealed partial class App : Application
{
    private Window? window;
    public App() => InitializeComponent();

    internal static void ConfigureTitleBar(Window target, FrameworkElement dragArea)
    {
        target.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "SonoLyrics.ico"));
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            dragArea.Visibility = Visibility.Collapsed;
            return;
        }
        target.ExtendsContentIntoTitleBar = true;
        target.SetTitleBar(dragArea);
        var bar = target.AppWindow.TitleBar;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = bar.ButtonInactiveForegroundColor = Microsoft.UI.Colors.White;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        window.Activate();
    }
}
