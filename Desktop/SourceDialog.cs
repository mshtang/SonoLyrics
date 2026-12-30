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
    private string? protectedToken;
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
                    protectedToken = blob;
                    appleToken = await Unprotect(blob);
                }
            }
        }
        catch (Exception)
        {
            sourceWarning = true;
        }
        if (appleToken == null) sources = sources with { Apple = false };
        playback.ConfigureSources(sources.Create(appleToken, songRegion));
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
        Source[] visibleSources = [Source.NetEase, Source.LrcLib];
        string[] names = [Ui.NetEase, "LRCLIB"];
        var netease = new CheckBox { Content = Ui.NetEase, IsChecked = sources.NetEase };
        int initialFirst = Array.IndexOf(visibleSources, sources.First);
        var first = new ComboBox
        {
            Header = Ui.Preferred, ItemsSource = names,
            SelectedIndex = initialFirst >= 0 ? initialFirst : (sources.NetEase ? 0 : 1),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = sourceWarning ? Ui.SourceWarning : "" };
        var original = new CheckBox { Content = Ui.OriginalCredits, IsChecked = !useSonosCredits };
        var panel = new StackPanel
        {
            Width = DialogContentWidth, Spacing = 6,
            Children = { region, first, netease, hint, original, error }
        };
        var dialog = new ContentDialog
        {
            Title = Ui.Sources, XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            PrimaryButtonText = Ui.SaveRetry, CloseButtonText = Ui.Cancel,
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, Root.ActualHeight - 190) }
        };
        void Update()
        {
            if (first.SelectedIndex < 0 || first.SelectedIndex == 0 && netease.IsChecked != true)
                first.SelectedIndex = netease.IsChecked == true ? 0 : 1;
            var order = names.Where((_, i) => i == 1 || netease.IsChecked == true)
                .OrderByDescending(name => name == names[first.SelectedIndex]);
            hint.Text = string.Join(" → ", order) + Ui.SourceHint;
        }
        netease.Click += (_, _) => Update();
        first.SelectionChanged += (_, _) =>
        {
            if (first.SelectedIndex == 0) netease.IsChecked = true;
            Update();
        };
        Update();
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                var options = new SourceSettings(sources.Apple, netease.IsChecked == true,
                    visibleSources[first.SelectedIndex]);
                var stored = new SavedSources(options with { Apple = protectedToken != null && sources.Apple },
                    protectedToken, original.IsChecked != true,
                    region.SelectedIndex > 0 ? SongRegions[region.SelectedIndex - 1] : null);
                await File.WriteAllTextAsync(SourcesFile, JsonSerializer.Serialize(stored));
                songRegion = stored.SongRegion;
                useSonosCredits = stored.UseSonosCredits;
                sources = options;
                sourceWarning = false;
                playback.ConfigureSources(sources.Create(appleToken, songRegion));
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
        await dialog.ShowAsync();
    }
}
