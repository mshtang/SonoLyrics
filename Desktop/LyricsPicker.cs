using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Text.RegularExpressions;
using Windows.System;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private MatchChoice? choice;
    private long? manualRevision;
    private CancellationTokenSource? search;
    private SearchResults? matches;
    private int shownSeconds = -1;

    private Func<LocalizationService, string>? pickerHint;
    private readonly List<(TextBlock Label, string Source)> sourceLabels = [];
    private Storyboard? pickerStoryboard;
    private int pickerTransitionVersion;
    private bool pickerClosing;

    private void SetHint(Func<LocalizationService, string> format)
    {
        pickerHint = format;
        PickerHint.Text = format(Ui);
    }

    private void RefreshPickerLanguage()
    {
        if (Picker.Visibility != Visibility.Visible) return;
        PickerTitle.Text = songTarget != null ? Ui.FindSong : choice == null ? Ui.FindLyrics : Ui.ChooseVersion;
        PickerAction.Content = choice == null ? Ui.Back : Ui.UseFirst;
        if (pickerHint != null) PickerHint.Text = pickerHint(Ui);
        foreach (var (label, source) in sourceLabels) label.Text = Ui.SourceName(source);
        foreach (ComboBoxItem item in SourceFilter.Items)
            item.Content = Ui.SourceName(item.Tag as string) ?? Ui.AllSources;
    }

    private void UpdatePicker(Track? song)
    {
        Find.IsEnabled = song != null;
        if (songTarget != null)
        {
            if (radioPrompt is { } prompt && !SongRequestCurrent(prompt.Command)) DismissRadioPrompt();
            if (ControlsVisible && controlState!.RoomId == songTarget.RoomId && controlState.Group == songTarget.Group)
            {
                RefreshSongActions();
                if (pickerHint == SongActionHint) PickerHint.Text = SongActionHint(Ui);
                return;
            }
            ClosePicker();
        }
        if (manualRevision != null)
        {
            if (manualRevision == lyrics.Revision && song != null) return;
            ClosePicker();
        }
        var pending = lyrics.Pending;
        if (pending == null || song == null)
        {
            if (choice != null) ClosePicker();
            return;
        }
        ShowChoice(pending, song);
    }

    private void UpdatePickerBackdrop()
    {
        if (Picker.Visibility != Visibility.Visible) return;
        PickerBackdrop.Children.Clear();
        var album = style.Colors ? palette : null;
        if (album != null)
        {
            PickerBackdrop.Children.Add(new Border { Background = album, CornerRadius = new(20, 20, 0, 0) });
            PickerBackdrop.Children.Add(new Border { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(170, 6, 9, 18)), CornerRadius = new(20, 20, 0, 0) });
        }
        else
        {
            PickerBackdrop.Children.Add(new Border { Background = Backdrop.Background, CornerRadius = new(20, 20, 0, 0) });
        }
        PickerBackdrop.Visibility = Visibility.Visible;
        PickerSheet.Background = modeTileTransparent;
    }

    private void OpenPicker()
    {
        bool wasShown = Picker.Visibility == Visibility.Visible && !pickerClosing;
        pickerTransitionVersion++;
        pickerClosing = false;
        pickerStoryboard?.Stop();
        pickerStoryboard = null;
        UpdatePickerLayout();
        Picker.IsHitTestVisible = true;
        Picker.Visibility = Visibility.Visible;
        UpdatePickerBackdrop();
        if (!wasShown) AnimatePickerOpen();
    }

    private void AnimatePickerOpen()
    {
        double slideFrom = Math.Clamp(Root.ActualHeight * 0.35, 160, 280);
        PickerScrim.Opacity = 0;
        PickerShift.Y = slideFrom;
        var board = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, PickerScrim);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation
        {
            From = slideFrom, To = 0, Duration = TimeSpan.FromMilliseconds(240),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slide, PickerShift);
        Storyboard.SetTargetProperty(slide, "Y");
        board.Children.Add(fade);
        board.Children.Add(slide);
        pickerStoryboard = board;
        board.Completed += (_, _) =>
        {
            if (pickerStoryboard == board) pickerStoryboard = null;
        };
        board.Begin();
    }

    private void DismissPicker()
    {
        if (Picker.Visibility != Visibility.Visible || pickerClosing) return;
        ClearPickerState();
        pickerClosing = true;
        int version = ++pickerTransitionVersion;
        pickerStoryboard?.Stop();
        Picker.IsHitTestVisible = false;
        double slideTo = PickerSheet.ActualHeight > 0 ? Math.Min(PickerSheet.ActualHeight, 320) : 220;
        var board = new Storyboard();
        var fade = new DoubleAnimation
        {
            To = 0, Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(fade, PickerScrim);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation
        {
            To = slideTo, Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(slide, PickerShift);
        Storyboard.SetTargetProperty(slide, "Y");
        board.Children.Add(fade);
        board.Children.Add(slide);
        pickerStoryboard = board;
        board.Completed += (_, _) =>
        {
            if (pickerTransitionVersion != version) return;
            pickerStoryboard = null;
            pickerClosing = false;
            FinishClosePicker();
        };
        board.Begin();
    }

    private void UpdatePickerLayout()
    {
        if (Root.ActualHeight <= 0) return;
        double topCap = Root.ActualHeight * (mode == DisplayMode.Normal ? 0.65 : 0.70);
        double minReserve = mode == DisplayMode.Normal ? 180 : 100;
        PickerSheet.MaxHeight = Math.Max(180, Math.Min(topCap, Root.ActualHeight - minReserve));
    }

    private void AnimatePickerHeightChange(double oldHeight, bool fadeOptions = false)
    {
        if (Picker.Visibility != Visibility.Visible || pickerClosing || oldHeight <= 0) return;
        double currentShift = PickerShift.Y;
        double currentScrim = PickerScrim.Opacity;
        PickerSheet.UpdateLayout();
        double delta = PickerSheet.ActualHeight - oldHeight;
        if (delta <= 1)
        {
            if (fadeOptions && OptionsScroll.Visibility == Visibility.Visible) OptionsScroll.Opacity = 1;
            return;
        }
        pickerStoryboard?.Stop();
        int version = ++pickerTransitionVersion;
        double startShift = currentShift + delta;
        PickerShift.Y = startShift;
        PickerScrim.Opacity = currentScrim;
        var board = new Storyboard();
        var slide = new DoubleAnimation
        {
            From = startShift, To = 0, Duration = TimeSpan.FromMilliseconds(260),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slide, PickerShift);
        Storyboard.SetTargetProperty(slide, "Y");
        board.Children.Add(slide);
        if (currentScrim < 1)
        {
            var scrimFade = new DoubleAnimation
            {
                From = currentScrim, To = 1, Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(scrimFade, PickerScrim);
            Storyboard.SetTargetProperty(scrimFade, "Opacity");
            board.Children.Add(scrimFade);
        }
        if (fadeOptions && OptionsScroll.Visibility == Visibility.Visible)
        {
            OptionsScroll.Opacity = 0;
            var listFade = new DoubleAnimation
            {
                From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(listFade, OptionsScroll);
            Storyboard.SetTargetProperty(listFade, "Opacity");
            board.Children.Add(listFade);
        }
        pickerStoryboard = board;
        board.Completed += (_, _) =>
        {
            if (pickerTransitionVersion != version) return;
            if (pickerStoryboard == board) pickerStoryboard = null;
            PickerShift.Y = 0;
            PickerScrim.Opacity = 1;
            OptionsScroll.Opacity = 1;
        };
        board.Begin();
    }

    private void DismissPickerScrim(object sender, TappedRoutedEventArgs args)
    {
        if (manualRevision == null && songTarget == null) return;
        DismissPicker();
    }

    private static string CleanSearchText(string value) =>
        Regex.Replace(value, @"[\s\p{Cc}\u200B\uFEFF]+", " ").Trim();

    private void ShowLocalizedHint(Track song, OriginalCredits? local)
    {
        if (local == null || manualRevision == null || snapshot?.Track != song) return;
        var title = CleanSearchText(local.Title);
        var artist = CleanSearchText(local.Artist);
        var album = CleanSearchText(local.Album);
        if (title.Length == 0 || (title == CleanSearchText(song.Title) &&
            artist == CleanSearchText(song.Artist) && album == CleanSearchText(song.Album))) return;
        double oldHeight = Picker.Visibility == Visibility.Visible && !pickerClosing ? PickerSheet.ActualHeight : 0;
        HintTitle.Text = title;
        HintCredits.Text = string.Join(" · ", new[] { artist, album }.Where(x => x.Length > 0));
        var duration = Format(song.DurationMs);
        HintDuration.Text = duration;
        HintDuration.Visibility = ShowWhen(duration.Length > 0);
        LocalizedHint.Tag = $"{title} {artist}".Trim();
        LocalizedHint.Visibility = Visibility.Visible;
        if (choice == null && manualRevision != null) PickerHeader.Visibility = Visibility.Visible;
        AnimatePickerHeightChange(oldHeight);
    }

    private async void UseLocalizedHint(object sender, RoutedEventArgs args)
    {
        if (LocalizedHint.Tag is not string query) return;
        Keywords.Text = query;
        Keywords.Focus(FocusState.Programmatic);
        Keywords.SelectAll();
        await RunSearch();
    }

    private void ShowChoice(MatchChoice pending, Track song)
    {
        if (choice != pending)
        {
            choice = pending;
            shownSeconds = -1;
            OpenPicker();
            PickerTitle.Text = Ui.ChooseVersion;
            PickerAction.Content = Ui.UseFirst;
            PickerAction.Visibility = Visibility.Visible;
            SearchBar.Visibility = Visibility.Collapsed;
            ForgetButton.Visibility = Visibility.Collapsed;
            NowPlayingSection.Visibility = Visibility.Visible;
            PickerHeader.Visibility = Visibility.Visible;
            PickerTrack.Child = TrackDetails(song);
            ShowOptions(pending.Options, item => pending.Select(item));
        }
        var seconds = pending.Remaining;
        if (shownSeconds == seconds) return;
        shownSeconds = seconds;
        SetHint(ui => ui.Countdown(seconds));
    }

    private void ClearPickerState()
    {
        search?.Cancel();
        search = null;
        songArtLoad?.Cancel();
        songArtLoad = null;
        songTarget = null;
        DismissRadioPrompt();
        pendingSong = null;
        ShowActions(null);
        matches = null;
        manualRevision = null;
        choice = null;
    }

    private void FinishClosePicker()
    {
        LocalizedHint.Visibility = Visibility.Collapsed;
        LocalizedHint.Tag = null;
        HintDuration.Visibility = Visibility.Collapsed;
        NowPlayingSection.Visibility = Visibility.Visible;
        PickerAction.Visibility = Visibility.Collapsed;
        ForgetButton.Visibility = Visibility.Visible;
        PickerHeader.Visibility = Visibility.Collapsed;
        SourceFilter.Visibility = Visibility.Collapsed;
        pickerHint = null;
        sourceLabels.Clear();
        bool wasOpen = Picker.Visibility == Visibility.Visible;
        Picker.Visibility = Visibility.Collapsed;
        Picker.IsHitTestVisible = true;
        PickerScrim.Opacity = 0;
        PickerShift.Y = 0;
        OptionsScroll.Opacity = 1;
        Options.Children.Clear();
        Options.Padding = new(0);
        OptionsScroll.Visibility = Visibility.Collapsed;
        songDurations.Clear();
        PickerBackdrop.Children.Clear();
        PickerBackdrop.Visibility = Visibility.Collapsed;
        if (wasOpen) UpdateChrome();
    }

    private void ClosePicker()
    {
        pickerTransitionVersion++;
        pickerClosing = false;
        pickerStoryboard?.Stop();
        pickerStoryboard = null;
        ClearPickerState();
        FinishClosePicker();
    }

    private void PickerActionClick(object sender, RoutedEventArgs args)
    {
        if (choice != null) choice.Select(choice.Options[0]);
        else ClosePicker();
    }

    private async void OpenSearch(object sender, RoutedEventArgs args)
    {
        if (snapshot?.Track is not { } current || manualRevision != null) return;
        manualRevision = lyrics.Revision;
        choice = null;
        OpenPicker();
        SearchBar.Visibility = Visibility.Visible;
        PickerAction.Visibility = Visibility.Collapsed;
        ForgetButton.Visibility = Visibility.Visible;
        NowPlayingSection.Visibility = Visibility.Collapsed;
        PickerHeader.Visibility = Visibility.Collapsed;
        PickerTitle.Text = Ui.FindLyrics;
        PickerAction.Content = Ui.Back;
        Keywords.Text = CleanSearchText(current.Title);
        PickerTrack.Child = TrackDetails(current);
        Keywords.Focus(FocusState.Programmatic);
        Keywords.SelectAll();
        SetHint(ui => ui.SearchHint);
        Options.Children.Clear();
        OptionsScroll.Visibility = Visibility.Collapsed;
        UpdateChrome();
        if (creditsSong == current) ShowLocalizedHint(current, credits);
        if (LocalizedHint.Visibility == Visibility.Collapsed)
        {
            var header = PickerTrack.Child;
            var cached = await Task.Run(() => lyrics.CachedSearchCredits(current));
            if (PickerTrack.Child == header && LocalizedHint.Visibility == Visibility.Collapsed)
                ShowLocalizedHint(current, cached);
        }
    }

    private async void ForgetMatch(object sender, RoutedEventArgs args)
    {
        if (manualRevision != lyrics.Revision) return;
        var ticket = manualRevision;
        await lyrics.ForgetAsync();
        if (ticket == manualRevision) SetHint(ui => ui.Forgotten);
    }

    private async void SearchKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter) return;
        args.Handled = true;
        await RunSearch();
    }

    private async void SubmitSearch(object sender, RoutedEventArgs args) => await RunSearch();

    private async Task RunSearch()
    {
        search?.Cancel();
        matches = null;
        SourceFilter.Visibility = Visibility.Collapsed;
        ShowActions(null);
        songArtLoad?.Cancel();
        var query = Keywords.Text.Trim();
        OptionsScroll.Opacity = 1;
        Options.Children.Clear();
        OptionsScroll.Visibility = Visibility.Collapsed;
        if (query.Length == 0)
        {
            SetHint(ui => ui.EnterQuery);
            return;
        }
        using var request = new CancellationTokenSource();
        search = request;
        SetHint(ui => ui.Searching);
        try
        {
            if (songTarget != null)
            {
                await SearchSongs(request.Token);
                return;
            }
            var results = await Task.Run(() => lyrics.SearchAsync(query, request.Token));
            if (request.IsCancellationRequested || results.Revision != manualRevision) return;
            PresentResults(results);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception) when (songTarget != null || request.IsCancellationRequested)
        {
            if (!request.IsCancellationRequested) SetHint(ui => ui.SongSearchFailed);
        }
        finally { if (search == request) search = null; }
    }

    private void PresentResults(SearchResults results)
    {
        double oldHeight = Picker.Visibility == Visibility.Visible && !pickerClosing ? PickerSheet.ActualHeight : 0;
        var names = results.Items.Select(x => x.Source).Distinct()
            .Select(source => new ComboBoxItem { Tag = source, Content = Ui.SourceName(source) })
            .Prepend(new ComboBoxItem { Content = Ui.AllSources }).ToArray();
        SourceFilter.ItemsSource = names;
        SourceFilter.SelectedIndex = 0;
        SourceFilter.Visibility = names.Length > 2 ? Visibility.Visible : Visibility.Collapsed;
        matches = results;
        RenderResults();
        AnimatePickerHeightChange(oldHeight, fadeOptions: true);
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs args)
    {
        if (matches == null) return;
        search?.Cancel();
        double oldHeight = Picker.Visibility == Visibility.Visible && !pickerClosing ? PickerSheet.ActualHeight : 0;
        RenderResults();
        AnimatePickerHeightChange(oldHeight, fadeOptions: true);
    }

    private void RenderResults()
    {
        if (matches is not { } results) return;
        var source = (SourceFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        var items = source == null ? results.Items : results.Items.Where(i => i.Source == source).ToArray();
        SetHint(ui => items.Length == 0
            ? (results.Failed ? ui.RetrySources : ui.NoResults)
            : ui.Results(items.Length) + (results.Failed ? ui.PartialFailure : ""));
        ShowOptions(items, async item => await ApplyResult(results, item));
    }

    private async Task ApplyResult(SearchResults results, Candidate item)
    {
        search?.Cancel();
        using var request = new CancellationTokenSource();
        search = request;
        SetHint(ui => ui.LoadingChoice);
        try
        {
            var status = await Task.Run(() => lyrics.ApplyAsync(results, item, request.Token));
            if (request.IsCancellationRequested) return;
            if (status is Status.Synced or Status.Plain) DismissPicker();
            else SetHint(ui => status == Status.Missing ? ui.NoLyrics : ui.LoadFailed);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (search == request) search = null; }
    }

    private StackPanel TrackDetails(Track song, bool highlight = false, bool compact = false,
        bool showDuration = true, bool showToolTip = true)
    {
        var details = new StackPanel { Spacing = 2 };
        var heading = new Grid { ColumnSpacing = 8 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (showDuration) heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = song.Title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap, MaxLines = compact ? 1 : 2, TextTrimming = TextTrimming.CharacterEllipsis };
        if (highlight) title.Foreground = active;
        heading.Children.Add(title);
        if (showDuration)
        {
            var duration = new TextBlock { Text = Format(song.DurationMs), Margin = new Thickness(0, 2, 0, 0) };
            duration.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
            Grid.SetColumn(duration, 1);
            heading.Children.Add(duration);
        }
        details.Children.Add(heading);
        var credits = string.Join(" · ", new[] { song.Artist, song.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (credits.Length > 0)
            details.Children.Add(new TextBlock { Text = credits, Foreground = normal, TextTrimming = TextTrimming.CharacterEllipsis });
        if (showToolTip) ToolTipService.SetToolTip(details, credits.Length > 0 ? $"{song.Title}\n{credits}" : song.Title);
        return details;
    }

    private void ShowOptions(IReadOnlyList<Candidate> items, Action<Candidate> pick)
    {
        Options.Children.Clear();
        Options.Padding = new(0);
        OptionsScroll.Visibility = ShowWhen(items.Count > 0);
        sourceLabels.Clear();
        OptionsScroll.ChangeView(null, 0, null, true);
        foreach (var item in items)
        {
            var text = TrackDetails(item.Song, choice != null && item == items[0]);
            var source = new TextBlock { Text = Ui.SourceName(item.Source), Foreground = normal, FontSize = 13 };
            sourceLabels.Add((source, item.Source));
            text.Children.Add(source);
            var button = new Button
            {
                Content = text,
                Style = (Style)Root.Resources["Tool"],
                Height = double.NaN,
                Background = (Brush)Root.Resources["RowCardBackground"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8)
            };
            button.Resources["ButtonBackgroundPointerOver"] = Root.Resources["SubtleSurfaceBackgroundPointerOver"];
            button.Resources["ButtonBackgroundPressed"] = Root.Resources["SubtleSurfaceBackgroundPressed"];
            button.Click += (_, _) => pick(item);
            Options.Children.Add(button);
        }
    }
}
