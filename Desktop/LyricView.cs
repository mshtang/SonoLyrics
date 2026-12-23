using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using Windows.System;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private sealed record Row(Grid Group, StackPanel Content, TextBlock Original, TextBlock Translation, Image Soft);
    private readonly List<Row> rows = [];
    private readonly List<Storyboard> breaths = [];
    private long breathingStep = -1;
    private bool breathingPaused;
    private StackPanel Lines = new() { Margin = new(26, 0, 26, 0), Spacing = 24 };
    private readonly DispatcherTimer motion = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly SolidColorBrush white = new(Microsoft.UI.Colors.White);
    private bool browsing;
    private int syllable = -1;
    private long startedScroll;
    private double fromOffset, targetOffset, scrollMs;
    private double FontSizeForView => Math.Clamp(style.Size, 24, 42) *
        (Compact ? .77 : immersive ? Math.Clamp(LyricWidth / 760, 1.15, 1.65) : 1);

    private void SetupScrolling()
    {
        foreach (var dot in Interlude.Children)
        {
            var lift = new TranslateTransform();
            dot.RenderTransform = lift;
            var breath = new Storyboard();
            AddPulse(breath, lift, "Y", -5);
            AddPulse(breath, dot, "Opacity", 1);
            breaths.Add(breath);
        }
        Scroll.Content = Lines;
        Scroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => Browse()), true);
        Scroll.DirectManipulationStarted += (_, _) => Browse();
        Scroll.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageDown or VirtualKey.PageUp
                or VirtualKey.Home or VirtualKey.End) Browse();
        }), true);
        Scroll.ViewChanged += (_, _) => FadeEdges();
        motion.Tick += (_, _) =>
        {
            double t = Math.Min(1, (Environment.TickCount64 - startedScroll) / scrollMs);
            Scroll.ChangeView(null, targetOffset + (fromOffset - targetOffset) * Math.Pow(1 - t, 3), null, true);
            if (t >= 1) { motion.Stop(); FadeEdges(); }
        };
    }

    private void Browse()
    {
        if (rows.Count == 0 || snapshot?.PositionMs == null || browsing) return;
        motion.Stop();
        browsing = true;
        cueTimer.Stop();
        UpdateInterlude(null);
        if (highlighted >= 0) rows[highlighted].Original.TextHighlighters.Clear();
        syllable = -1;
        Follow.Visibility = Visibility.Visible;
        Restyle();
    }

    private void ResumeFollow(object sender, RoutedEventArgs args)
    {
        browsing = false;
        Follow.Visibility = Visibility.Collapsed;
        ScheduleCue();
        Restyle();
        Center(true);
    }

    private void ShowLyrics(Lyrics? value)
    {
        cueTimer.Stop();
        motion.Stop();
        browsing = false;
        Follow.Visibility = Visibility.Collapsed;
        UpdateInterlude(null);
        stripLayout = null;
        displayed = value;
        rows.Clear();
        if (Lines.Children.Count != 0)
        {
            double offset = Scroll.VerticalOffset;
            var old = Lines;
            Lines = new StackPanel { Margin = old.Margin, Spacing = old.Spacing };
            Scroll.Content = Lines;
            Outgoing.Content = old;
            Outgoing.UpdateLayout();
            Outgoing.ChangeView(null, offset, null, true);
            Fade(Outgoing, () =>
            {
                if (ReferenceEquals(Outgoing.Content, old)) Outgoing.Content = null;
            });
        }
        cursor.Reset();
        syllable = highlighted = -1;
        Empty.Visibility = ShowWhen(value?.Status is not (Status.Synced or Status.Plain));
        UpdateChrome();
        if (value?.Lines is { } lines)
        {
            foreach (var line in lines)
            {
                var original = new TextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = white };
                var translation = new TextBlock { Text = line.Translation ?? "", TextWrapping = TextWrapping.Wrap,
                    Opacity = .8, Foreground = white };
                var content = new StackPanel { Spacing = 4, Children = { original, translation } };
                var soft = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
                var group = new Grid { Children = { content, soft },
                    ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(320) },
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(270) } };
                group.SizeChanged += static (sender, e) =>
                    ((Grid)sender).CenterPoint = new(0, (float)e.NewSize.Height / 2, 0);
                rows.Add(new(group, content, original, translation, soft));
                Lines.Children.Add(group);
            }
        }
        else if (value?.Text is string text)
            Lines.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = white });
        Restyle();
        Scroll.ChangeView(null, 0, null, true);
        Center(false);
        Fade(Lines);
    }

    private void Restyle()
    {
        if (Lines.Children.FirstOrDefault() is TextBlock plain)
        {
            plain.FontSize = FontSizeForView * .77;
            plain.LineHeight = plain.FontSize * 1.65;
        }
        // Measure once at full size. Changing font metrics when the cursor moves can
        // wrap a line and displace everything below it before scrolling even starts.
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            row.Original.FontSize = FontSizeForView;
            row.Translation.FontSize = Math.Clamp(style.TranslationSize, 14, 26) * (Compact ? .86 : 1);
            row.Translation.Visibility = ShowWhen(style.Translate && row.Translation.Text.Length > 0);
            StyleLine(i);
        }
    }

    private void StyleLine(int index)
    {
        var row = rows[index];
        int distance = Math.Abs(index - highlighted);
        bool current = distance == 0 && !browsing;
        float scale = current ? 1 : .82f;
        row.Group.Scale = new Vector3(scale, scale, 1);
        row.Group.Opacity = browsing || snapshot?.PositionMs == null ? .85 :
            current ? 1 : fullscreen ? distance switch
            {
                1 => .64, 2 => .5, 3 => .4, 4 => .32, 5 => .26, _ => .22
            } : distance <= 1 ? .57 : .33;
        row.Soft.Source = null;
        row.Content.Opacity = 1;
    }

    private void SetCurrent(int index, bool smooth)
    {
        int previous = highlighted;
        if (previous >= 0) rows[previous].Original.TextHighlighters.Clear();
        highlighted = index;
        syllable = -1;
        if (browsing || minimal) return;
        int radius = fullscreen ? 5 : 1;
        for (int i = Math.Max(0, previous - radius); i <= Math.Min(rows.Count - 1, previous + radius); i++)
            StyleLine(i);
        for (int i = Math.Max(0, index - radius); i <= Math.Min(rows.Count - 1, index + radius); i++)
            if (Math.Abs(i - previous) > radius) StyleLine(i);
        Center(smooth);
    }

    private void Center(bool animate)
    {
        if (browsing || minimal) return;
        motion.Stop();
        double h = Scroll.ActualHeight;
        bool timed = rows.Count > 0 && snapshot?.PositionMs != null;
        double anchor = h * (fullscreen ? .5 : .45);
        Lines.Padding = timed ? new(0, anchor, 0, h - anchor) : new(0, 18, 0, 18);
        if (!timed || h == 0) return;
        Lines.UpdateLayout();
        var block = rows[Math.Max(0, highlighted)].Group;
        var y = block.ActualOffset.Y;
        targetOffset = Math.Clamp(y - Math.Max(0, anchor - block.ActualHeight / 2), 0, Scroll.ScrollableHeight);
        if (animate && highlighted >= 0 && displayed?.Lines is { } lines)
        {
            scrollMs = highlighted + 1 < lines.Length ?
                Math.Clamp((lines[highlighted + 1].StartMs - lines[highlighted].StartMs) * .5, 80, 420) : 420;
            startedScroll = Environment.TickCount64;
            fromOffset = Scroll.VerticalOffset;
            motion.Start();
        }
        else Scroll.ChangeView(null, targetOffset, null, true);
        FadeEdges();
    }

    private void FadeEdges()
    {
        double height = Scroll.ActualHeight;
        if (height <= 0 || rows.Count == 0) return;
        double fade = fullscreen ? height * .15 : Math.Min(44, height * .16);
        double offset = Scroll.VerticalOffset;
        int low = 0, high = rows.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (rows[mid].Group.ActualOffset.Y < offset) low = mid + 1;
            else high = mid;
        }
        for (int i = Math.Max(0, low - 1); i < rows.Count; i++)
        {
            var row = rows[i];
            double y = row.Group.ActualOffset.Y - offset;
            if (y > height) break;
            bool top = y < fade && offset > 1;
            bool bottom = y + row.Group.ActualHeight > height - fade && offset < Scroll.ScrollableHeight - 1;
            foreach (var text in new[] { row.Original, row.Translation })
            {
                if (!top && !bottom) { text.Foreground = white; continue; }
                double start = -y - text.ActualOffset.Y;
                var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new(0, start), EndPoint = new(0, start + height) };
                var clear = Windows.UI.Color.FromArgb(0, 255, 255, 255);
                brush.GradientStops.Add(new() { Offset = 0, Color = top ? clear : Microsoft.UI.Colors.White });
                brush.GradientStops.Add(new() { Offset = fade / height, Color = Microsoft.UI.Colors.White });
                brush.GradientStops.Add(new() { Offset = 1 - fade / height, Color = Microsoft.UI.Colors.White });
                brush.GradientStops.Add(new() { Offset = 1, Color = bottom ? clear : Microsoft.UI.Colors.White });
                text.Foreground = brush;
            }
            if (top || bottom)
            {
                row.Soft.Source = null;
                row.Content.Opacity = 1;
            }
            else if (style.Soften && !browsing && Math.Abs(i - highlighted) > 1 && row.Soft.Source == null
                && snapshot?.PositionMs != null && !motion.IsEnabled) Soften(row);
        }
    }

    private async void Soften(Row row)
    {
        var reduced = new RenderTargetBitmap();
        row.Soft.Source = reduced;
        try
        {
            await reduced.RenderAsync(row.Content, Math.Max(1, (int)(row.Content.ActualWidth * .55)), 0);
            if (row.Soft.Source == reduced) row.Content.Opacity = 0;
        }
        catch (Exception) { row.Soft.Source = null; }
    }

    private static void AddPulse(Storyboard breath, DependencyObject target, string property, double peak)
    {
        var animation = new DoubleAnimation
        {
            To = peak, AutoReverse = true, Duration = TimeSpan.FromMilliseconds(LyricCursor.InterludeStepMs),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        breath.Children.Add(animation);
    }

    private void UpdateInterlude(long? elapsed)
    {
        if (elapsed is not >= 0)
        {
            if (Interlude.Visibility == Visibility.Collapsed) return;
            foreach (var breath in breaths) breath.Stop();
            Interlude.Visibility = Visibility.Collapsed;
            breathingStep = -1;
            breathingPaused = false;
            return;
        }
        Interlude.Visibility = Visibility.Visible;
        bool paused = snapshot?.State != Transport.Playing;
        if (paused != breathingPaused)
        {
            foreach (var breath in breaths)
            {
                if (breath.GetCurrentState() != ClockState.Active) continue;
                if (paused) breath.Pause(); else breath.Resume();
            }
            breathingPaused = paused;
        }
        long step = elapsed.Value / LyricCursor.InterludeStepMs;
        if (paused || step == breathingStep) return;
        breathingStep = step;
        breaths[(int)(step % breaths.Count)].Begin();
    }

    private void UpdateTiming(long? position)
    {
        RenderStrip(position);
        if (position == null || displayed?.Lines is not { Length: > 0 } lines || browsing)
        {
            UpdateInterlude(null);
            return;
        }
        var line = highlighted >= 0 ? lines[highlighted] : null;
        var elapsed = position - LyricCursor.GapStart(lines, highlighted);
        bool gap = elapsed >= 0;
        UpdateInterlude(minimal ? null : elapsed);
        if (line?.Syllables is not { } parts) return;
        int current = style.Karaoke && !gap ? Array.FindLastIndex(parts, p => p.StartMs <= position) : -1;
        if (syllable == current) return;
        syllable = current;
        var ranges = (minimal ? MiniLine : rows[highlighted].Original).TextHighlighters;
        ranges.Clear();
        if (current < 0) return;
        var mark = new TextHighlighter { Foreground = active, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        mark.Ranges.Add(new TextRange { StartIndex = parts[current].Offset, Length = parts[current].Length });
        ranges.Add(mark);
    }
}
