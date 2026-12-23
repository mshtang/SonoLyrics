using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private async void OpenCache(object sender, RoutedEventArgs args) => await ShowCacheAsync();

    private async Task ShowCacheAsync()
    {
        var enabled = new ToggleSwitch { Header = "磁盘缓存", OnContent = "已开启", OffContent = "已关闭" };
        var usage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var size = new ProgressBar { HorizontalAlignment = HorizontalAlignment.Stretch };
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13,
            Text = "每天自动清理。关闭磁盘缓存或清理缓存会移除歌词、高清封面和自动匹配，保留你确认的版本。" };
        var clear = new Button { Content = "清理缓存" };
        var all = new Button { Content = "删除全部缓存和确认记录" };
        var confirm = new CheckBox { Content = "同时删除我确认的所有版本", Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 10, Children = { enabled, usage, size, details, hint, clear, confirm, all, status } };
        var dialog = new ContentDialog
        {
            Title = "缓存管理", XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            CloseButtonText = "关闭",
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
                usage.Text = $"已用 {size.Value:F2} / {size.Maximum:F0} MiB";
                var last = info.Cleaned?.ToLocalTime().ToString("g") ?? "尚未清理";
                details.Text = $"歌词 {info.Songs} 首 · 高清封面 {info.Covers} 张\n自动匹配 {info.Matches} 条 · 已确认 {info.Choices} 条\n上次清理 {last}";
                status.Text = info.Warning ?? (change == null ? "" : "已更新");
                confirm.IsChecked = false;
                confirm.Visibility = Visibility.Collapsed;
                all.Content = "删除全部缓存和确认记录";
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
                all.Content = "确认全部删除";
                status.Text = "此操作无法撤销。请勾选确认后再删除。";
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
