using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private static readonly string SourcesFile = Path.Combine(Folder, "sources.json");
    private record SavedSources(SourceSettings Options, string? ProtectedToken, bool UseSonosCredits = false,
        string? SongRegion = null);
    private static readonly string[] SongRegions = ["US", "CN", "HK", "TW", "DE", "GB", "JP", "KR", "CA", "AU", "SG"];
    private static string SystemSongRegion =>
        System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } code ? code : "US";
    private string? songRegion;
    private bool useSonosCredits;
    private SourceSettings sources = new();
    private string? appleToken;
    private bool rememberToken;
    private bool sourceWarning;

    private async Task LoadSources()
    {
        try
        {
            if (File.Exists(SourcesFile))
            {
                var saved = JsonSerializer.Deserialize<SavedSources>(await File.ReadAllTextAsync(SourcesFile));
                sources = saved?.Options ?? new();
                songRegion = SongRegions.Contains(saved?.SongRegion) ? saved!.SongRegion : null;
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
            sourceWarning = true;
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
        var region = new ComboBox
        {
            Header = Ui.Storefront, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = SongRegions.Select(code => new System.Globalization.RegionInfo(code).DisplayName)
                .Prepend($"{Ui.SystemDefault} ({SystemSongRegion})").ToArray(),
            SelectedIndex = Array.IndexOf(SongRegions, songRegion) + 1
        };
        var apple = new CheckBox { Content = "Apple Music", IsChecked = sources.Apple };
        var netease = new CheckBox { Content = Ui.NetEase, IsChecked = sources.NetEase };
        var input = new PasswordBox
        {
            PlaceholderText = appleToken == null ? Ui.MediaUserToken : Ui.KeepToken,
            PasswordRevealMode = PasswordRevealMode.Hidden, MaxLength = 8192
        };
        var save = new CheckBox { Content = Ui.SaveToken, IsChecked = rememberToken };
        string[] names = ["Apple Music", Ui.NetEase, "LRCLIB"];
        var first = new ComboBox { Header = Ui.Preferred, ItemsSource = names,
            SelectedIndex = Enum.IsDefined(sources.First) ? (int)sources.First : 2,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = sourceWarning ? Ui.SourceWarning : "" };
        var original = new CheckBox { Content = Ui.OriginalCredits, IsChecked = !useSonosCredits };
        var panel = new StackPanel { Spacing = 6, Children = { region, first, apple, input, save, netease, hint, original, error } };
        var dialog = new ContentDialog
        {
            Title = Ui.Sources, XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            PrimaryButtonText = Ui.SaveRetry, CloseButtonText = Ui.Cancel,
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
            hint.Text = string.Join(" → ", order) + Ui.SourceHint;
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
                    error.Text = Ui.InvalidToken;
                    e.Cancel = true;
                    return;
                }
                var options = new SourceSettings(enabled, netease.IsChecked == true, (Source)first.SelectedIndex);
                string? encrypted = null;
                if (token != null && save.IsChecked == true)
                {
                    encrypted = await Protect(token);
                }
                var stored = new SavedSources(options with { Apple = encrypted != null }, encrypted, original.IsChecked != true,
                    region.SelectedIndex > 0 ? SongRegions[region.SelectedIndex - 1] : null);
                await File.WriteAllTextAsync(SourcesFile, JsonSerializer.Serialize(stored));
                songRegion = stored.SongRegion;
                useSonosCredits = stored.UseSonosCredits;
                sources = options;
                appleToken = token;
                rememberToken = encrypted != null;
                sourceWarning = false;
                playback.ConfigureSources(sources.Create(appleToken));
            }
            catch (Exception)
            {
                error.Text = Ui.SaveFailed;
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
