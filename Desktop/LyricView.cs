using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Numerics;
using Windows.System;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private const float BlurPad = 18f;

    private sealed class Row(Grid group, StackPanel content, TextBlock original, TextBlock translation, Grid softHost)
    {
        public Grid Group { get; } = group;
        public StackPanel Content { get; } = content;
        public TextBlock Original { get; } = original;
        public TextBlock Translation { get; } = translation;
        public Grid SoftHost { get; } = softHost;
        public CompositionVisualSurface? Surface { get; set; }
        public CompositionSurfaceBrush? SurfaceBrush { get; set; }
        public CompositionEffectBrush? BlurBrush { get; set; }
        public CompositionLinearGradientBrush? FadeMask { get; set; }
        public CompositionColorGradientStop? TopEdge { get; set; }
        public CompositionColorGradientStop? TopInner { get; set; }
        public CompositionColorGradientStop? BottomInner { get; set; }
        public CompositionColorGradientStop? BottomEdge { get; set; }
        public CompositionMaskBrush? MaskBrush { get; set; }
        public SpriteVisual? SoftVisual { get; set; }
        public float BlurAmount { get; set; } = -1;
        public bool Blurred { get; set; }
    }

    private readonly List<Row> rows = [];
    private readonly List<Storyboard> breaths = [];
    private long breathingStep = -1;
    private bool breathingPaused;
    private StackPanel Lines = new() { Margin = new(26, 0, 26, 0), Spacing = 24 };
    private readonly DispatcherTimer motion = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly SolidColorBrush white = new(Microsoft.UI.Colors.White);
    private Compositor? lyricCompositor;
    private CompositionEffectFactory? blurFactory;
    private bool browsing;
    private int syllable = -1;
    private long startedScroll;
    private double fromOffset, targetOffset, scrollMs;
    private double FontSizeForView => Math.Clamp(style.Size, 24, 42) *
        (immersive ? Math.Clamp(LyricWidth / 760, 1.15, 1.65) : 1);

    private static float BlurForDistance(int distance) => distance switch
    {
        <= 1 => 0f,
        2 => 2.2f,
        3 => 3.8f,
        4 => 5.2f,
        _ => 6.4f
    };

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
        Closed += (_, _) =>
        {
            DisposeRows(rows);
            blurFactory?.Dispose();
            blurFactory = null;
        };
        motion.Tick += (_, _) =>
        {
            double t = Math.Min(1, (Environment.TickCount64 - startedScroll) / scrollMs);
            Scroll.ChangeView(null, targetOffset + (fromOffset - targetOffset) * Math.Pow(1 - t, 3), null, true);
            if (t >= 1) { motion.Stop(); FadeEdges(); }
        };
    }

    private Compositor GetLyricCompositor() =>
        lyricCompositor ??= ElementCompositionPreview.GetElementVisual(Scroll).Compositor;

    private CompositionEffectFactory GetBlurFactory()
    {
        if (blurFactory != null) return blurFactory;
        var effect = new GaussianBlurEffect
        {
            Name = "Blur",
            BlurAmount = 3f,
            BorderMode = EffectBorderMode.Soft,
            Optimization = EffectOptimization.Balanced,
            Source = new CompositionEffectSourceParameter("source")
        };
        blurFactory = GetLyricCompositor().CreateEffectFactory(effect, (string[])["Blur.BlurAmount"]);
        return blurFactory;
    }

    private void EnsureRowBlur(Row row)
    {
        if (row.SoftVisual != null) return;
        var compositor = GetLyricCompositor();
        var surface = compositor.CreateVisualSurface();
        surface.SourceVisual = ElementCompositionPreview.GetElementVisual(row.Content);
        var surfaceBrush = compositor.CreateSurfaceBrush(surface);
        surfaceBrush.Stretch = CompositionStretch.None;
        surfaceBrush.HorizontalAlignmentRatio = 0;
        surfaceBrush.VerticalAlignmentRatio = 0;
        surfaceBrush.Offset = new(BlurPad, BlurPad);
        var blurBrush = GetBlurFactory().CreateBrush();
        blurBrush.SetSourceParameter("source", surfaceBrush);
        var visual = compositor.CreateSpriteVisual();
        visual.Brush = blurBrush;
        ElementCompositionPreview.SetElementChildVisual(row.SoftHost, visual);
        row.Surface = surface;
        row.SurfaceBrush = surfaceBrush;
        row.BlurBrush = blurBrush;
        row.SoftVisual = visual;
        SyncRowBlurSize(row);
    }

    private void EnsureRowFadeMask(Row row)
    {
        if (row.MaskBrush != null || row.BlurBrush == null) return;
        var compositor = GetLyricCompositor();
        var gradient = compositor.CreateLinearGradientBrush();
        gradient.MappingMode = CompositionMappingMode.Absolute;
        var topEdge = compositor.CreateColorGradientStop(0f, Microsoft.UI.Colors.White);
        var topInner = compositor.CreateColorGradientStop(0.15f, Microsoft.UI.Colors.White);
        var bottomInner = compositor.CreateColorGradientStop(0.85f, Microsoft.UI.Colors.White);
        var bottomEdge = compositor.CreateColorGradientStop(1f, Microsoft.UI.Colors.White);
        gradient.ColorStops.Add(topEdge);
        gradient.ColorStops.Add(topInner);
        gradient.ColorStops.Add(bottomInner);
        gradient.ColorStops.Add(bottomEdge);
        var maskBrush = compositor.CreateMaskBrush();
        maskBrush.Source = row.BlurBrush;
        maskBrush.Mask = gradient;
        row.FadeMask = gradient;
        row.TopEdge = topEdge;
        row.TopInner = topInner;
        row.BottomInner = bottomInner;
        row.BottomEdge = bottomEdge;
        row.MaskBrush = maskBrush;
    }

    private static void SyncRowBlurSize(Row row)
    {
        if (row.Surface == null || row.SoftVisual == null) return;
        float w = (float)row.Content.ActualWidth;
        float h = (float)row.Content.ActualHeight;
        if (w <= 0 || h <= 0) return;
        row.Surface.SourceOffset = Vector2.Zero;
        row.Surface.SourceSize = new(w, h);
        row.SoftVisual.Offset = new(-BlurPad, -BlurPad, 0);
        row.SoftVisual.Size = new(w + BlurPad * 2, h + BlurPad * 2);
    }

    private static void DisposeRows(IEnumerable<Row> items)
    {
        foreach (var row in items)
        {
            if (row.SoftVisual != null)
            {
                ElementCompositionPreview.SetElementChildVisual(row.SoftHost, null);
                row.SoftVisual.Dispose();
                row.SoftVisual = null;
            }
            row.MaskBrush?.Dispose(); row.MaskBrush = null;
            row.FadeMask?.Dispose(); row.FadeMask = null;
            row.TopEdge?.Dispose(); row.TopEdge = null;
            row.TopInner?.Dispose(); row.TopInner = null;
            row.BottomInner?.Dispose(); row.BottomInner = null;
            row.BottomEdge?.Dispose(); row.BottomEdge = null;
            row.BlurBrush?.Dispose(); row.BlurBrush = null;
            row.SurfaceBrush?.Dispose(); row.SurfaceBrush = null;
            row.Surface?.Dispose(); row.Surface = null;
        }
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
        LayoutControls();
    }

    private void ResumeFollow(object sender, RoutedEventArgs args)
    {
        browsing = false;
        Follow.Visibility = Visibility.Collapsed;
        ScheduleCue();
        Restyle();
        LayoutControls();
        Center(true);
    }

    private void ShowLyrics(Lyrics? value)
    {
        cueTimer.Stop();
        motion.Stop();
        browsing = false;
        bool wasFollowing = Follow.Visibility == Visibility.Visible;
        Follow.Visibility = Visibility.Collapsed;
        if (wasFollowing) LayoutControls();
        UpdateInterlude(null);
        stripLayout = null;
        displayed = value;
        LoadTiming(value);
        var oldRows = rows.ToArray();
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
                DisposeRows(oldRows);
            });
        }
        else DisposeRows(oldRows);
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
                var softHost = new Grid { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
                var group = new Grid { Children = { content, softHost },
                    ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(320) },
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(270) } };
                group.SizeChanged += static (sender, e) =>
                    ((Grid)sender).CenterPoint = new(0, (float)e.NewSize.Height / 2, 0);
                var row = new Row(group, content, original, translation, softHost);
                int lineIndex = rows.Count;
                group.DoubleTapped += (_, e) =>
                {
                    if (minimal || displayed != value || value.Status != Status.Synced ||
                        controlState?.Can(ControlAction.Seek) != true) return;
                    int seconds = Math.Max(0, timedLines![lineIndex].StartMs / 1000);
                    if (controlState.DurationMs is int duration) seconds = Math.Min(seconds, (duration - 1) / 1000);
                    Send(ControlAction.Seek, seconds);
                    e.Handled = true;
                };
                content.SizeChanged += (_, _) => SyncRowBlurSize(row);
                rows.Add(row);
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

    // Keep family names stable when the UI language changes.
    private static string[] LyricFonts() =>
        Microsoft.Graphics.Canvas.Text.CanvasTextFormat.GetSystemFontFamilies(new[] { "en-US" })
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

    private static void SetFont(TextBlock text, FontFamily? family)
    {
        if (family != null) text.FontFamily = family;
        else if (text.ReadLocalValue(TextBlock.FontFamilyProperty) != DependencyProperty.UnsetValue)
            text.ClearValue(TextBlock.FontFamilyProperty);
    }

    private FontFamily? lyricFamily;

    private void Restyle()
    {
        if (lyricFamily?.Source != style.LyricFont)
        {
            lyricFamily = style.LyricFont is string name ? new FontFamily(name) : null;
            SetFont(MiniLine, lyricFamily);
            SetFont(MiniNext, lyricFamily);
            SetFont(MiniOld, lyricFamily);
            stripLayout = null;
        }
        if (Lines.Children.FirstOrDefault() is TextBlock plain)
        {
            SetFont(plain, lyricFamily);
            plain.FontSize = FontSizeForView * .77;
            plain.LineHeight = plain.FontSize * 1.65;
        }
        // Measure once at full size. Changing font metrics when the cursor moves can
        // wrap a line and displace everything below it before scrolling even starts.
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            SetFont(row.Original, lyricFamily);
            SetFont(row.Translation, lyricFamily);
            row.Original.FontSize = FontSizeForView;
            row.Translation.FontSize = Math.Clamp(style.TranslationSize, 14, 26);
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
        float blur = style.Soften && !browsing && snapshot?.PositionMs != null
            ? BlurForDistance(distance) : 0f;
        if (blur > 0f)
        {
            EnsureRowBlur(row);
            if (row.BlurAmount != blur)
            {
                row.BlurBrush!.Properties.InsertScalar("Blur.BlurAmount", blur);
                row.BlurAmount = blur;
            }
            SyncRowBlurSize(row);
            row.Content.Opacity = 0;
            row.SoftHost.Visibility = Visibility.Visible;
            row.Blurred = true;
            return;
        }
        row.Content.Opacity = 1;
        row.SoftHost.Visibility = Visibility.Collapsed;
        row.Blurred = false;
    }

    private void SetCurrent(int index, bool smooth)
    {
        int previous = highlighted;
        if (previous >= 0) rows[previous].Original.TextHighlighters.Clear();
        highlighted = index;
        syllable = -1;
        if (browsing || minimal) return;
        int radius = 5;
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
        Scroll.UpdateLayout();
        var block = rows[Math.Max(0, highlighted)].Group;
        double centerY = block.TransformToVisual(Lines).TransformPoint(new(0, block.ActualHeight / 2)).Y;
        double y = centerY - block.ActualHeight / 2;
        targetOffset = Math.Clamp(y - Math.Max(0, anchor - block.ActualHeight / 2), 0, Scroll.ScrollableHeight);
        if (animate && highlighted >= 0 && timedLines is { } lines)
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
        float ratio = (float)Math.Clamp(fade / height, 0, .5);
        float covered = TimingPanel.IsHitTestVisible
            ? (float)Math.Min(.5, (TimingPanel.Margin.Top + TimingPanel.ActualHeight + 4) / height) : 0;
        double offset = Scroll.VerticalOffset;
        var clear = Windows.UI.Color.FromArgb(0, 255, 255, 255);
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
            float edge = i == highlighted ? 0 : covered;
            float inner = Math.Min(1 - ratio, edge + ratio);
            bool top = y < inner * height && (offset > 1 || edge > 0);
            bool bottom = y + row.Group.ActualHeight > height - fade && offset < Scroll.ScrollableHeight - 1;
            if (row.Blurred && row.SoftVisual != null && row.BlurBrush != null)
            {
                if (!top && !bottom)
                {
                    row.SoftVisual.Brush = row.BlurBrush;
                }
                else
                {
                    EnsureRowFadeMask(row);
                    float scale = row.Group.Scale.Y;
                    if (scale <= 0) scale = 1f;
                    double rowTop = y + row.Group.ActualHeight * (1 - scale) / 2;
                    row.FadeMask!.StartPoint = new(0, (float)((0 - rowTop) / scale + BlurPad));
                    row.FadeMask.EndPoint = new(0, (float)((height - rowTop) / scale + BlurPad));
                    row.TopEdge!.Color = top ? clear : Microsoft.UI.Colors.White;
                    row.TopEdge.Offset = edge;
                    row.TopInner!.Offset = inner;
                    row.BottomInner!.Offset = 1 - ratio;
                    row.BottomEdge!.Color = bottom ? clear : Microsoft.UI.Colors.White;
                    row.SoftVisual.Brush = row.MaskBrush;
                }
                row.Original.Foreground = row.Translation.Foreground = white;
                continue;
            }
            foreach (var text in new[] { row.Original, row.Translation })
            {
                if (!top && !bottom) { text.Foreground = white; continue; }
                double start = -y - text.ActualOffset.Y;
                var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new(0, start), EndPoint = new(0, start + height) };
                brush.GradientStops.Add(new() { Offset = edge, Color = top ? clear : Microsoft.UI.Colors.White });
                brush.GradientStops.Add(new() { Offset = inner, Color = Microsoft.UI.Colors.White });
                brush.GradientStops.Add(new() { Offset = 1 - fade / height, Color = Microsoft.UI.Colors.White });
                brush.GradientStops.Add(new() { Offset = 1, Color = bottom ? clear : Microsoft.UI.Colors.White });
                text.Foreground = brush;
            }
        }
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
        if (position == null || timedLines is not { Length: > 0 } lines || browsing)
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
