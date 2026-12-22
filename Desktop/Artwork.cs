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
    private ImageBrush? palette;

    private async void UpdateArtwork(Uri? uri)
    {
        if (uri == artwork) return;
        artwork = uri;
        loadingArt?.Cancel();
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
        Tint.Opacity = 0;
        OldCover.Source = OldLargeCover.Source = Cover.Source = LargeCover.Source = null;
    }

    private async Task DecodeCover(byte[] bytes, CancellationToken token)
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
        var swatches = new WriteableBitmap(3, 3);
        using (var buffer = swatches.PixelBuffer.AsStream()) buffer.Write(pixels.DetachPixelData());
        swatches.Invalidate();
        stream.Seek(0);
        var image = new BitmapImage { DecodePixelWidth = 480, DecodePixelHeight = 480 };
        await image.SetSourceAsync(stream);
        token.ThrowIfCancellationRequested();
        OldCover.Source = OldLargeCover.Source = Cover.Source;
        Cover.Source = LargeCover.Source = image;
        Fade(Cover);
        Fade(LargeCover);
        palette = new ImageBrush { ImageSource = swatches, Stretch = Stretch.Fill };
        ApplyPalette();
    }

    private void ApplyPalette()
    {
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
