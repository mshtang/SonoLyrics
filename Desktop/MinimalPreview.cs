using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private readonly Storyboard turn = new();

    private void LayoutPreview(string next, double width, double height, double center, bool advance, bool changed)
    {
        double scale = MiniNext.FontSize / MiniLine.FontSize;
        double previewCenter = height * .7375;
        MiniNext.Text = next;
        MiniPreview.Visibility = ShowWhen(next.Length > 0);
        if (next.Length > 0)
        {
            MiniNext.FontSize = Math.Clamp(Math.Round(height * 18 / 80), 13, 36);
            MiniNext.MaxWidth = double.PositiveInfinity;
            MiniNext.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            if (MiniNext.DesiredSize.Width > width)
                MiniNext.FontSize = Math.Max(13, Math.Floor(MiniNext.FontSize * width / MiniNext.DesiredSize.Width));
            MiniNext.MaxWidth = width;
            MiniNext.Measure(new(width, double.PositiveInfinity));
            MiniPreview.Width = MiniNext.DesiredSize.Width;
            MiniPreview.Height = MiniNext.DesiredSize.Height;
            Canvas.SetLeft(MiniPreview, (width - MiniPreview.Width) / 2);
            Canvas.SetTop(MiniPreview, previewCenter - MiniPreview.Height / 2);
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
            Animate(OldShift, "Y", 0, -height * .425);
            Animate(MiniOld, "Opacity", 1, 0);
            Animate(MiniRise, "TranslateY", previewCenter - center, 0);
            Animate(MiniRise, "ScaleX", scale, 1);
            Animate(MiniRise, "ScaleY", scale, 1);
            Animate(PreviewShift, "Y", height * .425, 0);
        }
        Animate(MiniCurrent, "Opacity", advance ? .68 : 0, 1);
        Animate(MiniPreview, "Opacity", 0, .68);
        turn.Begin();
    }
}
