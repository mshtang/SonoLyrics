using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.UI;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private CancellationTokenSource? flowSession;
    private FlowRenderer? flowRenderer;
    private string? lastFlowDevice;
    private readonly record struct FlowPalette(Vector3 Light, Vector3 Dark, Vector3 Accent)
    {
        public FlowPalette Blend(FlowPalette next, float amount) => new(
            Vector3.Lerp(Light, next.Light, amount),
            Vector3.Lerp(Dark, next.Dark, amount),
            Vector3.Lerp(Accent, next.Accent, amount));
    }

    private FlowPalette flowFrom, flowTo;
    private long flowFadeStart;

    private FlowPalette CurrentFlowColors(long now) =>
        flowFrom.Blend(flowTo, Math.Clamp((now - flowFadeStart) / 950f, 0, 1));

    private void UpdateFlowColors(bool animate = true)
    {
        if (flowSession == null) return;
        Color[] colors = [Color.FromArgb(255, 33, 161, 155), Color.FromArgb(255, 43, 82, 148),
            Color.FromArgb(255, 50, 124, 136)];
        if (style.Colors && coverColors is { } pixels)
        {
            var samples = Enumerable.Range(0, pixels.Length / 4).Select(i =>
                Color.FromArgb(255, pixels[i * 4 + 2], pixels[i * 4 + 1], pixels[i * 4])).ToArray();
            static int Distance(Color a, Color b) =>
                Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
            colors[0] = samples.MaxBy(c => c.R + c.G + c.B);
            colors[1] = samples.MaxBy(c => Distance(c, colors[0]));
            colors[2] = samples.MaxBy(c => Math.Min(Distance(c, colors[0]), Distance(c, colors[1])));
        }

        static Vector3 Tone(Color c, float intensity)
        {
            float mean = (c.R + c.G + c.B) / 3f;
            float Channel(byte value) => 12 + Math.Clamp(value + .65f * (value - mean), 0, 255) * intensity;
            return new(Channel(c.B), Channel(c.G), Channel(c.R));
        }

        long now = Environment.TickCount64;
        flowFrom = CurrentFlowColors(now);
        flowTo = new(Tone(colors[0], .46f), Tone(colors[1], .23f), Tone(colors[2], .46f));
        if (!animate) flowFrom = flowTo;
        flowFadeStart = now;
    }

    private void UpdateBackgroundMotion()
    {
        if (minimal) UpdateStripTint();
        if (!immersive && !UseStripMotion) { StopBackgroundMotion(); return; }
        if (flowSession != null) return;
        flowSession = new();
        UpdateFlowColors(animate: false);
        RunBackground(flowSession);
    }

    private void StopBackgroundMotion()
    {
        flowSession?.Cancel();
        flowSession = null;
        ReleaseFlowRenderer();
        Flow.Background = null;
    }

    private void ReleaseFlowRenderer()
    {
        var renderer = flowRenderer;
        flowRenderer = null;
        FlowPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        renderer?.Dispose();
    }

    private async void RunBackground(CancellationTokenSource session)
    {
        var token = session.Token;
        long start = Environment.TickCount64;
        WriteableBitmap? bitmap = null;
        byte[] pixels = [];
        try
        {
            bool useGpu = true;
            while (!token.IsCancellationRequested)
            {
                if (!AppWindow.IsVisible || IsIconic(WinRT.Interop.WindowNative.GetWindowHandle(this)) ||
                    Root.ActualWidth <= 0 || Root.ActualHeight <= 0)
                {
                    await Task.Delay(200, token);
                    continue;
                }
                long now = Environment.TickCount64;
                var colors = CurrentFlowColors(now);
                if (useGpu)
                {
                    try
                    {
                        flowRenderer ??= new FlowRenderer(FlowPanel);
                        flowRenderer.Draw((uint)Math.Max(1, Pixels(Root.ActualWidth)),
                            (uint)Math.Max(1, Pixels(Root.ActualHeight)), (float)Density,
                            colors.Light, colors.Dark, colors.Accent, now - start);
                        if (FlowPanel.Visibility != Microsoft.UI.Xaml.Visibility.Visible)
                        {
                            lastFlowDevice = flowRenderer.AdapterName;
                            FlowPanel.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                        }
                    }
                    catch (Exception error)
                    {
                        System.Diagnostics.Debug.WriteLine($"Background falling back to CPU: {error}");
                        lastFlowDevice = "CPU";
#if LAYOUT_CHECK
                        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "flow-error.txt"), error.ToString());
#endif
                        ReleaseFlowRenderer();
                        useGpu = false;
                        continue;
                    }
                    await Task.Delay(Math.Max(1, 34 - (int)(Environment.TickCount64 - now)), token);
                    continue;
                }

                // Software fallback keeps at most one frame in flight.
                bool wide = minimal || Root.ActualWidth >= Root.ActualHeight;
                int width = wide ? 1152 : 640, height = minimal ? 160 : wide ? 640 : 1152;
                if (pixels.Length == 0) pixels = new byte[width * height * 4];
                float seconds = (now - start) / 1000f;
                await Task.Run(() => DrawFlow(pixels, width, height, colors, seconds, token), token);
                token.ThrowIfCancellationRequested();

                if (bitmap == null || bitmap.PixelWidth != width)
                {
                    bitmap = new WriteableBitmap(width, height);
                    Flow.Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.Fill };
                }
                using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
                bitmap.Invalidate();
                int elapsed = (int)(Environment.TickCount64 - now);
                await Task.Delay(Math.Max(1, 50 - elapsed), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (flowSession == session) StopBackgroundMotion();
            session.Dispose();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    // A stationary interleaved gradient noise threshold keeps adjacent pixels from
    // rounding together. Use the same threshold for B, G and R to avoid color speckles.
    private static readonly float[] FlowThresholds = CreateFlowThresholds();

    private static float[] CreateFlowThresholds()
    {
        static double Fraction(double x) => x - Math.Floor(x);
        var thresholds = new float[128 * 128];
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
            thresholds[y * 128 + x] = (float)Fraction(52.9829189 * Fraction(.06711056 * x + .00583715 * y));
        return thresholds;
    }

    private static void DrawFlow(byte[] pixels, int width, int height, FlowPalette colors,
        float seconds, CancellationToken token)
    {
        // Warp a continuous color field on a coarse grid. Keep the entire blend in
        // floating point until the final opaque BGRA write, including the base color.
        const int cell = 16;
        int columns = width / cell;
        Span<Vector3> top = stackalloc Vector3[columns + 1];
        Span<Vector3> bottom = stackalloc Vector3[columns + 1];
        float a = seconds * MathF.Tau / 23, b = seconds * MathF.Tau / 29, c = seconds * MathF.Tau / 37;

        void SampleRow(Span<Vector3> row, float v)
        {
            for (int i = 0; i <= columns; i++)
            {
                float u = (float)i / columns;
                float x = u + .19f * MathF.Sin(4.5f * v + b) + .09f * MathF.Cos(5 * u - c);
                float y = v + .17f * MathF.Cos(4 * u - a) + .08f * MathF.Sin(5 * v + c);
                float light = .5f + .5f * MathF.Cos(4.2f * x + 2.3f * y - a);
                float accent = .35f + .35f * MathF.Sin(4.7f * y - 2.1f * x + b);
                var mix = Vector3.Lerp(Vector3.Lerp(colors.Dark, colors.Light, light), colors.Accent, accent);
                row[i] = mix * (.83f + .12f * MathF.Cos(3 * x - 4 * y + c));
            }
        }

        SampleRow(top, 0);
        for (int y = 0; y < height; y += cell)
        {
            token.ThrowIfCancellationRequested();
            SampleRow(bottom, (float)(y + cell) / height);
            for (int dy = 0; dy < cell; dy++)
            {
                int p = (y + dy) * width * 4;
                int noiseRow = ((y + dy) & 127) * 128;
                float t = (float)dy / cell;
                var left = Vector3.Lerp(top[0], bottom[0], t);
                for (int i = 0; i < columns; i++)
                {
                    var right = Vector3.Lerp(top[i + 1], bottom[i + 1], t);
                    var step = (right - left) / cell;
                    var value = left;
                    for (int dx = 0; dx < cell; dx++, value += step)
                    {
                        float threshold = FlowThresholds[noiseRow + ((i * cell + dx) & 127)];
                        pixels[p++] = (byte)(value.X + threshold);
                        pixels[p++] = (byte)(value.Y + threshold);
                        pixels[p++] = (byte)(value.Z + threshold);
                        pixels[p++] = 255;
                    }
                    left = right;
                }
            }
            bottom.CopyTo(top);
        }
    }
}
