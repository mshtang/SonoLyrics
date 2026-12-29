using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private static readonly HttpClient Images = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 6 * 1024 * 1024 };
    private Uri? artwork;
    private CancellationTokenSource? loadingArt;
    private CancellationTokenSource? loadingLarge;
    private bool triedLarge;
    private string? coverKey;
    private byte[]? coverColors;
    private ImageBrush? palette;

    private async void UpdateArtwork(Uri? uri)
    {
        if (uri == artwork) return;
        artwork = uri;
        loadingArt?.Cancel();
        loadingLarge?.Cancel();
        triedLarge = false;
        coverKey = null;
        coverColors = null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loadingArt = request;
        try
        {
            if (uri != null)
            {
                using var response = await Images.GetAsync(uri, request.Token);
                response.EnsureSuccessStatusCode();
                var bytes = await response.Content.ReadAsByteArrayAsync(request.Token);
                await DecodeCover(bytes, request.Token);
                request.Token.ThrowIfCancellationRequested();
                coverKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                return;
            }
        }
        catch (Exception)
        {
            // Artwork is optional. Only clear the cover if this is still the latest request.
            if (request.IsCancellationRequested) return;
        }
        finally { if (loadingArt == request) loadingArt = null; }
        palette = null;
        ApplyPalette();
        OldCover.Source = OldLargeCover.Source = Cover.Source = LargeCover.Source = null;
        if (minimal) RenderStrip(clock.Position(Environment.TickCount64));
        UpdateChrome();
    }

    private async void UpgradeCover()
    {
        if (triedLarge || loadingArt != null || artwork is not { } source || coverKey is not { } key ||
            snapshot?.Track is not { } track ||
            Cover.Source is not BitmapImage image || image.PixelWidth >= Math.Min(1200, Pixels(ScreenSleeve.Width)))
            return;
        triedLarge = true;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loadingLarge = request;
        try
        {
            await lyrics.LoadLargeCoverAsync(key, async token =>
            {
                var uri = await AppleArtwork.FindAsync(Images, track, source, token);
                if (uri == null) return null;
                using var response = await Images.GetAsync(uri, token);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsByteArrayAsync(token);
            }, (bytes, token) => DecodeCover(bytes, token, image.PixelWidth), request.Token);
        }
        catch (Exception) { /* Keep the Sonos image on lookup, network or decoding failure. */ }
        finally { if (loadingLarge == request) loadingLarge = null; }
    }

    private async Task<bool> DecodeCover(byte[] bytes, CancellationToken token, int replacingWidth = 0)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if ((ulong)decoder.PixelWidth * decoder.PixelHeight > 25000000) throw new InvalidDataException();

        // Downsampling before linear interpolation gives a soft wash without a live GPU blur.
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform { ScaledWidth = 3, ScaledHeight = 3, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var colors = pixels.DetachPixelData();
        token.ThrowIfCancellationRequested();
        if (replacingWidth > 0 && (decoder.PixelWidth <= replacingWidth || coverColors == null ||
            !AppleArtwork.Similar(coverColors, colors))) return false;
        var swatches = new WriteableBitmap(3, 3);
        using (var buffer = swatches.PixelBuffer.AsStream()) buffer.Write(colors);
        swatches.Invalidate();
        stream.Seek(0);
        var image = new BitmapImage { DecodePixelWidth = (int)Math.Min(2048u, decoder.PixelWidth) };
        await image.SetSourceAsync(stream);
        token.ThrowIfCancellationRequested();
        coverColors = colors;
        OldCover.Source = OldLargeCover.Source = Cover.Source;
        Cover.Source = LargeCover.Source = image;
        if (minimal) RenderStrip(clock.Position(Environment.TickCount64));
        UpdateChrome();
        Fade(Cover);
        Fade(LargeCover);
        palette = new ImageBrush { ImageSource = swatches, Stretch = Stretch.Fill };
        ApplyPalette();
        return true;
    }

    private void ApplyPalette()
    {
        UpdateFlowColors();
        UpdateStripTint();
        UpdatePickerBackdrop();
        if (!style.Colors || palette == null) { Tint.Opacity = 0; return; }
        var previous = Tint.Children.OfType<Grid>().FirstOrDefault()?.Background;
        Tint.Background = previous;
        Tint.Children.Clear();
        var wash = new Grid { Background = palette };
        Tint.Children.Add(wash);
        Tint.Children.Add(new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(170, 6, 9, 18)) });
        if (previous != null) Fade(wash);
        Tint.Opacity = 1;
    }
}
