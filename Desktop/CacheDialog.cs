using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private async void OpenCache(object sender, RoutedEventArgs args) => await ShowCacheAsync();

    private async Task ShowCacheAsync()
    {
        var enabled = new ToggleSwitch { Header = Ui.DiskCache, OnContent = Ui.On, OffContent = Ui.Off };
        var usage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var size = new ProgressBar { HorizontalAlignment = HorizontalAlignment.Stretch };
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13,
            Text = Ui.CacheHint };
        var clear = new Button { Content = Ui.ClearCache };
        var all = new Button { Content = Ui.DeleteAll };
        var confirm = new CheckBox { Content = Ui.DeleteChoices, Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Width = DialogContentWidth, Spacing = 10, Children = { enabled, usage, size, details, hint, clear, confirm, all, status } };
        var dialog = new ContentDialog
        {
            Title = Ui.Cache, XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            CloseButtonText = Ui.Close,
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, Root.ActualHeight - 190) }
        };

        bool busy = false;
        async Task Update(Func<Task>? change = null)
        {
            if (busy) return;
            busy = true;
            enabled.IsEnabled = clear.IsEnabled = all.IsEnabled = false;
            try
            {
                if (change != null) await change();
#if LAYOUT_CHECK
                CacheStats info = new(true, 33792000, 1270, 1594, 28, DateTimeOffset.Now, null, 36);
#else
                var info = await lyrics.CacheInfoAsync();
#endif
                enabled.IsOn = info.Enabled;
                size.Maximum = info.Capacity / 1048576d;
                size.Value = info.Bytes / 1048576d;
                usage.Text = Ui.Usage(size.Value, size.Maximum);
                var last = info.Cleaned?.ToLocalTime().ToString("g") ?? Ui.Never;
                details.Text = Ui.Details(info, last);
                status.Text = Ui.Warning(info.Warning) ?? (change == null ? "" : Ui.Updated);
                confirm.IsChecked = false;
                confirm.Visibility = Visibility.Collapsed;
                all.Content = Ui.DeleteAll;
            }
            finally
            {
                enabled.IsEnabled = clear.IsEnabled = all.IsEnabled = true;
                busy = false;
            }
        }
        enabled.Toggled += async (_, _) => await Update(() => lyrics.ClearCacheAsync(enabled: enabled.IsOn));
        clear.Click += async (_, _) => await Update(() => lyrics.ClearCacheAsync());
        all.Click += async (_, _) =>
        {
            if (confirm.IsChecked == true) await Update(() => lyrics.ClearCacheAsync(true));
            else
            {
                confirm.Visibility = Visibility.Visible;
                all.Content = Ui.ConfirmDelete;
                status.Text = Ui.Irreversible;
            }
        };
        dialog.Opened += async (_, _) =>
        {
            await Update();
#if LAYOUT_CHECK
            await Capture("cache", dialog);
            dialog.Hide();
#endif
        };
        await dialog.ShowAsync();
    }
}
