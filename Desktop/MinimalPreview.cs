using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private readonly Storyboard turn = new();
    private int previewRevision;

    private void LayoutPreview(string next, double width, double height, double center, bool advance, bool changed)
    {
        int revision = ++previewRevision;
        double scale = MiniNext.FontSize / MiniLine.FontSize;
        double previewCenter = height / 2 + 19;
        RisingBlur.Source = advance && !MiniNext.IsTextTrimmed ? MiniBlur.Source : null;
        RisingBlur.Width = MiniLine.DesiredSize.Width;
        RisingBlur.Height = MiniLine.DesiredSize.Height;
        MiniBlur.Source = null;
        MiniNext.Opacity = 1;
        MiniNext.Text = next;
        MiniPreview.Visibility = ShowWhen(next.Length > 0);
        if (next.Length > 0)
        {
            MiniNext.FontSize = 18;
            MiniNext.MaxWidth = double.PositiveInfinity;
            MiniNext.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            if (MiniNext.DesiredSize.Width > width)
                MiniNext.FontSize = Math.Max(12, Math.Floor(18 * width / MiniNext.DesiredSize.Width));
            MiniNext.MaxWidth = width;
            MiniNext.Measure(new(width, double.PositiveInfinity));
            MiniPreview.Width = MiniNext.DesiredSize.Width;
            MiniPreview.Height = MiniNext.DesiredSize.Height;
            Canvas.SetLeft(MiniPreview, (width - MiniPreview.Width) / 2);
            Canvas.SetTop(MiniPreview, previewCenter - MiniPreview.Height / 2);
            DispatcherQueue.TryEnqueue(() => BlurPreview(revision));
        }

        if (!changed) return;
        turn.Children.Clear();
        void Animate(DependencyObject target, string property, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, Duration = TimeSpan.FromMilliseconds(320),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            turn.Children.Add(animation);
        }
        if (advance)
        {
            Animate(OldShift, "Y", 0, -34);
            Animate(MiniOld, "Opacity", 1, 0);
            Animate(MiniRise, "TranslateY", previewCenter - center, 0);
            Animate(MiniRise, "ScaleX", scale, 1);
            Animate(MiniRise, "ScaleY", scale, 1);
            Animate(PreviewShift, "Y", 34, 0);
        }
        if (RisingBlur.Source != null)
        {
            Animate(RisingBlur, "Opacity", .68, 0);
            Animate(MiniLine, "Opacity", 0, 1);
        }
        else Animate(MiniCurrent, "Opacity", advance ? .68 : 0, 1);
        Animate(MiniPreview, "Opacity", 0, .68);
        turn.Begin();
    }

    private async void BlurPreview(int revision)
    {
        if (revision != previewRevision || !minimal) return;
        try
        {
            MiniPreview.UpdateLayout();
            var source = new RenderTargetBitmap();
            await source.RenderAsync(MiniNext);
            if (revision != previewRevision) return;
            var pixels = (await source.GetPixelsAsync()).ToArray();
            if (revision != previewRevision) return;
            int w = source.PixelWidth, h = source.PixelHeight;
            if (w == 0 || h == 0) return;
            double density = Density;
            await Task.Run(() => BlurWhiteText(pixels, w, h, density));
            if (revision != previewRevision || !minimal || lifetime.IsCancellationRequested) return;
            var result = new WriteableBitmap(w, h);
            using (var stream = result.PixelBuffer.AsStream()) stream.Write(pixels);
            result.Invalidate();
            MiniBlur.Source = result;
            MiniNext.Opacity = 0;
        }
        catch (Exception) when (revision != previewRevision || !minimal) { }
        catch (System.Runtime.InteropServices.COMException) { } // Keep plain text if capture is unavailable.
    }

    // Work on the white glyph mask once per line, outside the UI thread.
    private static void BlurWhiteText(byte[] pixels, int width, int height, double density)
    {
        var mask = new float[width * height];
        int top = height, bottom = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (pixels[4 * i + 3] == 0) continue;
            top = Math.Min(top, i / width);
            bottom = i / width;
        }
        for (int pass = 0; pass < 2; pass++)
        for (int y = 0; y < height; y++)
        {
            double sigma = density * (.2 + Math.Clamp((y - top) / (double)Math.Max(1, bottom - top), 0, 1));
            int radius = (int)Math.Ceiling(3 * sigma);
            var weights = new double[2 * radius + 1];
            for (int d = -radius; d <= radius; d++)
                weights[d + radius] = Math.Exp(-d * d / (2 * sigma * sigma));
            double sum = weights.Sum();
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                double value = 0;
                for (int d = -radius; d <= radius; d++)
                {
                    if (pass == 0 && (uint)(x + d) < width)
                        value += weights[d + radius] * pixels[4 * (i + d) + 3];
                    if (pass == 1 && (uint)(y + d) < height)
                        value += weights[d + radius] * mask[i + d * width];
                }
                if (pass == 0) mask[i] = (float)(value / sum);
                else pixels.AsSpan(4 * i, 4).Fill((byte)Math.Round(value / sum));
            }
        }
    }
}
