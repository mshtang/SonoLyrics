using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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

    private void ShowChoice(MatchChoice pending, Track song)
    {
        if (choice != pending)
        {
            choice = pending;
            shownSeconds = -1;
            Picker.Visibility = Visibility.Visible;
            PickerTitle.Text = Ui.ChooseVersion;
            PickerAction.Content = Ui.UseFirst;
            SearchBar.Visibility = Visibility.Collapsed;
            PickerTrack.Child = TrackDetails(song);
            ShowOptions(pending.Options, item => pending.Select(item));
        }
        var seconds = pending.Remaining;
        if (shownSeconds == seconds) return;
        shownSeconds = seconds;
        SetHint(ui => ui.Countdown(seconds));
    }

    private void ClosePicker()
    {
        search?.Cancel();
        search = null;
        songTarget = null;
        DismissRadioPrompt();
        pendingSong = null;
        ShowActions(null);
        SongCountry.Visibility = Visibility.Collapsed;
        ForgetButton.Visibility = PickerHeader.Visibility = Visibility.Visible;
        matches = null;
        SourceFilter.Visibility = Visibility.Collapsed;
        pickerHint = null;
        sourceLabels.Clear();
        manualRevision = null;
        choice = null;
        bool wasOpen = Picker.Visibility == Visibility.Visible;
        Picker.Visibility = Visibility.Collapsed;
        Options.Children.Clear();
        if (wasOpen) UpdateChrome();
    }

    private void PickerActionClick(object sender, RoutedEventArgs args)
    {
        if (choice != null) choice.Select(choice.Options[0]);
        else ClosePicker();
    }

    private void OpenSearch(object sender, RoutedEventArgs args)
    {
        if (snapshot?.Track is not { } current || manualRevision != null) return;
        manualRevision = lyrics.Revision;
        choice = null;
        Picker.Visibility = SearchBar.Visibility = Visibility.Visible;
        PickerTitle.Text = Ui.FindLyrics;
        PickerAction.Content = Ui.Back;
        Keywords.Text = current.Title;
        PickerTrack.Child = TrackDetails(current);
        Keywords.Focus(FocusState.Programmatic);
        Keywords.SelectAll();
        SetHint(ui => ui.SearchHint);
        Options.Children.Clear();
        UpdateChrome();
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
        var query = Keywords.Text.Trim();
        Options.Children.Clear();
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
        var names = results.Items.Select(x => x.Source).Distinct()
            .Select(source => new ComboBoxItem { Tag = source, Content = Ui.SourceName(source) })
            .Prepend(new ComboBoxItem { Content = Ui.AllSources }).ToArray();
        SourceFilter.ItemsSource = names;
        SourceFilter.SelectedIndex = 0;
        SourceFilter.Visibility = names.Length > 2 ? Visibility.Visible : Visibility.Collapsed;
        matches = results;
        RenderResults();
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs args)
    {
        if (matches == null) return;
        search?.Cancel();
        RenderResults();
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
            if (status is Status.Synced or Status.Plain) ClosePicker();
            else SetHint(ui => status == Status.Missing ? ui.NoLyrics : ui.LoadFailed);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (search == request) search = null; }
    }

    private StackPanel TrackDetails(Track song, bool highlight = false)
    {
        var details = new StackPanel { Spacing = 2 };
        var heading = new Grid { ColumnSpacing = 8 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = song.Title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        if (highlight) title.Foreground = active;
        var duration = new TextBlock { Text = Format(song.DurationMs), Margin = new Thickness(0, 2, 0, 0) };
        Grid.SetColumn(duration, 1);
        heading.Children.Add(title);
        heading.Children.Add(duration);
        details.Children.Add(heading);
        var credits = string.Join(" · ", new[] { song.Artist, song.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (credits.Length > 0)
            details.Children.Add(new TextBlock { Text = credits, Foreground = normal, TextTrimming = TextTrimming.CharacterEllipsis });
        ToolTipService.SetToolTip(details, credits.Length > 0 ? $"{song.Title}\n{credits}" : song.Title);
        return details;
    }

    private void ShowOptions(IReadOnlyList<Candidate> items, Action<Candidate> pick)
    {
        Options.Children.Clear();
        sourceLabels.Clear();
        OptionsScroll.ChangeView(null, 0, null, true);
        foreach (var item in items)
        {
            var text = TrackDetails(item.Song, choice != null && item == items[0]);
            var source = new TextBlock { Text = Ui.SourceName(item.Source), Foreground = normal, FontSize = 13 };
            sourceLabels.Add((source, item.Source));
            text.Children.Add(source);
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8) };
            button.Click += (_, _) => pick(item);
            Options.Children.Add(button);
        }
    }
}
