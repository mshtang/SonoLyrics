using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private static readonly string SourcesFile = Path.Combine(Folder, "sources.json");
    private record SavedSources(SourceSettings Options, string? ProtectedToken, bool UseSonosCredits = false);
    private bool useSonosCredits;
    private SourceSettings sources = new();
    private string? appleToken;
    private bool rememberToken;
    private string? sourceWarning;

    private async Task LoadSources()
    {
        try
        {
            if (File.Exists(SourcesFile))
            {
                var saved = JsonSerializer.Deserialize<SavedSources>(await File.ReadAllTextAsync(SourcesFile));
                sources = saved?.Options ?? new();
                useSonosCredits = saved?.UseSonosCredits ?? false;
                if (saved?.ProtectedToken is { } blob)
                {
                    appleToken = await Unprotect(blob);
                    rememberToken = true;
                }
            }
        }
        catch (Exception)
        {
            sourceWarning = "上次的来源设置无法读取，请重新配置。";
        }
        if (appleToken == null) sources = sources with { Apple = false };
        playback.ConfigureSources(sources.Create(appleToken));
    }

    private static async Task<string> Protect(string token)
    {
        var data = CryptographicBuffer.ConvertStringToBinary(token, BinaryStringEncoding.Utf8);
        return CryptographicBuffer.EncodeToBase64String(
            await new DataProtectionProvider("LOCAL=user").ProtectAsync(data));
    }

    private static async Task<string> Unprotect(string blob)
    {
        var bytes = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.DecodeFromBase64String(blob));
        return CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, bytes);
    }

    private async void OpenSources(object sender, RoutedEventArgs args) => await ShowSourcesAsync();

    private async Task ShowSourcesAsync()
    {
        var apple = new CheckBox { Content = "Apple Music", IsChecked = sources.Apple };
        var netease = new CheckBox { Content = "网易云音乐", IsChecked = sources.NetEase };
        var input = new PasswordBox
        {
            PlaceholderText = appleToken == null ? "Media User Token" : "留空沿用当前令牌",
            PasswordRevealMode = PasswordRevealMode.Hidden, MaxLength = 8192
        };
        var save = new CheckBox { Content = "用当前 Windows 账户加密保存令牌", IsChecked = rememberToken };
        string[] names = ["Apple Music", "网易云音乐", "LRCLIB"];
        var first = new ComboBox { Header = "首选来源", ItemsSource = names,
            SelectedIndex = Enum.IsDefined(sources.First) ? (int)sources.First : 2,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = sourceWarning ?? "" };
        var original = new CheckBox { Content = "优先显示歌曲原文信息", IsChecked = !useSonosCredits };
        var panel = new StackPanel { Spacing = 6, Children = { first, apple, input, save, netease, hint, original, error } };
        var dialog = new ContentDialog
        {
            Title = "歌词来源", XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            PrimaryButtonText = "保存并重试", CloseButtonText = "取消",
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, Root.ActualHeight - 190) }
        };
        void Update()
        {
            bool enabled = apple.IsChecked == true;
            input.Visibility = save.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (first.SelectedIndex < 0 || first.SelectedIndex == 0 && !enabled || first.SelectedIndex == 1 && netease.IsChecked != true)
                first.SelectedIndex = enabled ? 0 : netease.IsChecked == true ? 1 : 2;
            var order = names.Where((_, i) =>
                i == 2 || i == 0 && enabled || i == 1 && netease.IsChecked == true)
                .OrderByDescending(name => name == names[first.SelectedIndex]);
            hint.Text = string.Join(" → ", order) + "\n未命中或服务出错时自动切换。关闭 Apple Music 并保存会删除已保存的令牌。";
        }
        apple.Click += (_, _) =>
        {
            if (apple.IsChecked == true) first.SelectedIndex = 0;
            Update();
        };
        netease.Click += (_, _) => Update();
        first.SelectionChanged += (_, _) =>
        {
            if (first.SelectedIndex == 0) apple.IsChecked = true;
            if (first.SelectedIndex == 1) netease.IsChecked = true;
            Update();
        };
        Update();
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                bool enabled = apple.IsChecked == true;
                string? token = enabled ? (input.Password.Length == 0 ? appleToken : input.Password.Trim()) : null;
                if (enabled && !AppleMusicProvider.ValidToken(token))
                {
                    error.Text = "请在此设备输入有效的 Media User Token，或关闭 Apple Music。";
                    e.Cancel = true;
                    return;
                }
                var options = new SourceSettings(enabled, netease.IsChecked == true, (Source)first.SelectedIndex);
                string? encrypted = null;
                if (token != null && save.IsChecked == true)
                {
                    encrypted = await Protect(token);
                }
                var stored = new SavedSources(options with { Apple = encrypted != null }, encrypted, original.IsChecked != true);
                await File.WriteAllTextAsync(SourcesFile, JsonSerializer.Serialize(stored));
                useSonosCredits = stored.UseSonosCredits;
                sources = options;
                appleToken = token;
                rememberToken = encrypted != null;
                sourceWarning = null;
                playback.ConfigureSources(sources.Create(appleToken));
            }
            catch (Exception)
            {
                error.Text = "保存失败。请检查本地设置目录的写入权限或取消保存令牌。";
                e.Cancel = true;
            }
            finally { deferral.Complete(); }
        };
#if LAYOUT_CHECK
        dialog.Opened += async (_, _) =>
        {
            await Capture("sources", dialog);
            dialog.Hide();
        };
#endif
        try { await dialog.ShowAsync(); }
        finally { input.Password = ""; }
    }
}
