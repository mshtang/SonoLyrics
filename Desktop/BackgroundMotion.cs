using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using Windows.UI;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private readonly List<CompositionRadialGradientBrush> flowBrushes = [];

    private void UpdateBackgroundMotion()
    {
        if (!immersive)
        {
            StopBackgroundMotion();
            return;
        }
        if (flowBrushes.Count != 0) return;

        var compositor = ElementCompositionPreview.GetElementVisual(Flow).Compositor;
        var group = compositor.CreateContainerVisual();
        group.RelativeSizeAdjustment = Vector2.One;
        // Relative coordinates keep the same motion through resizes and F9/F11 switches.
        AddLayer(new(.15f, .22f), new(.82f, .32f), new(.48f, .95f), 23);
        AddLayer(new(.93f, .74f), new(.24f, .84f), new(.62f, .04f), 29);
        AddLayer(new(.32f, .94f), new(.08f, .36f), new(.88f, .12f), 37);
        UpdateFlowColors(animate: false);
        ElementCompositionPreview.SetElementChildVisual(Flow, group);

        void AddLayer(Vector2 start, Vector2 middle, Vector2 end, int seconds)
        {
            var brush = compositor.CreateRadialGradientBrush();
            brush.EllipseRadius = new(.78f, .81f);
            brush.ColorStops.Add(compositor.CreateColorGradientStop(0, default));
            brush.ColorStops.Add(compositor.CreateColorGradientStop(1, default));
            flowBrushes.Add(brush);
            var path = compositor.CreateVector2KeyFrameAnimation();
            path.InsertKeyFrame(0, start);
            path.InsertKeyFrame(.33f, middle);
            path.InsertKeyFrame(.67f, end);
            path.InsertKeyFrame(1, start);
            path.Duration = TimeSpan.FromSeconds(seconds);
            path.IterationBehavior = AnimationIterationBehavior.Forever;
            brush.StartAnimation(nameof(brush.EllipseCenter), path);
            var layer = compositor.CreateSpriteVisual();
            layer.RelativeSizeAdjustment = Vector2.One;
            layer.Brush = brush;
            group.Children.InsertAtTop(layer);
        }
    }

    private void UpdateFlowColors(bool animate = true)
    {
        if (flowBrushes.Count == 0) return;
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

        for (int i = 0; i < flowBrushes.Count; i++)
        {
            var brush = flowBrushes[i];
            var c = colors[i];
            // Restore some saturation lost in downsampling, keeping white covers dark enough for lyrics.
            double mean = (c.R + c.G + c.B) / 3d;
            double intensity = i == 1 ? .23 : .46;
            byte Channel(byte value) =>
                (byte)(12 + Math.Clamp(value + .65 * (value - mean), 0, 255) * intensity);
            foreach (var stop in brush.ColorStops)
            {
                var color = Color.FromArgb(stop.Offset == 0 ? (byte)221 : (byte)0,
                    Channel(c.R), Channel(c.G), Channel(c.B));
                if (!animate) { stop.Color = color; continue; }
                var fade = brush.Compositor.CreateColorKeyFrameAnimation();
                fade.InsertKeyFrame(1, color);
                fade.Duration = TimeSpan.FromMilliseconds(950);
                stop.StartAnimation(nameof(stop.Color), fade);
            }
        }
    }

    private void StopBackgroundMotion()
    {
        if (flowBrushes.Count == 0) return;
        ElementCompositionPreview.SetElementChildVisual(Flow, null);
        foreach (var brush in flowBrushes)
        {
            brush.StopAnimation(nameof(brush.EllipseCenter));
            brush.Dispose();
        }
        flowBrushes.Clear();
    }
}
