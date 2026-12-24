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

    private void UpdatePicker(Track? song)
    {
        Find.IsEnabled = song != null;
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
            PickerTitle.Text = "选择歌词版本";
            PickerAction.Content = "使用首选";
            SearchBar.Visibility = Visibility.Collapsed;
            PickerTrack.Child = TrackDetails(song);
            ShowOptions(pending.Options, item => pending.Select(item));
        }
        var seconds = pending.Remaining;
        if (shownSeconds == seconds) return;
        shownSeconds = seconds;
        PickerHint.Text = $"找到多个相近版本。{seconds} 秒后自动选择第一项。";
    }

    private void ClosePicker()
    {
        search?.Cancel();
        search = null;
        matches = null;
        SourceFilter.Visibility = Visibility.Collapsed;
        manualRevision = null;
        choice = null;
        Picker.Visibility = Visibility.Collapsed;
        Options.Children.Clear();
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
        PickerTitle.Text = "手动搜索歌词";
        PickerAction.Content = "返回";
        Keywords.Text = current.Title;
        PickerTrack.Child = TrackDetails(current);
        Keywords.Focus(FocusState.Programmatic);
        Keywords.SelectAll();
        PickerHint.Text = "直接搜索已启用的来源，成功加载后记住你选择的版本。";
        Options.Children.Clear();
    }

    private async void ForgetMatch(object sender, RoutedEventArgs args)
    {
        if (manualRevision != lyrics.Revision) return;
        var ticket = manualRevision;
        await lyrics.ForgetAsync();
        if (ticket == manualRevision) PickerHint.Text = "已忘记这首歌的匹配。下次播放时重新查找。";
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
        var query = Keywords.Text.Trim();
        Options.Children.Clear();
        if (query.Length == 0)
        {
            PickerHint.Text = "请输入歌名或歌手。";
            return;
        }
        using var request = new CancellationTokenSource();
        search = request;
        PickerHint.Text = "正在搜索…";
        try
        {
            var results = await Task.Run(() => lyrics.SearchAsync(query, request.Token));
            if (request.IsCancellationRequested || results.Revision != manualRevision) return;
            PresentResults(results);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (search == request) search = null; }
    }

    private void PresentResults(SearchResults results)
    {
        var names = results.Items.Select(x => x.Source).Distinct().Prepend("全部来源").ToArray();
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
        var items = SourceFilter.SelectedIndex <= 0 ? results.Items :
            results.Items.Where(i => i.Source == SourceFilter.SelectedItem as string).ToArray();
        PickerHint.Text = items.Length == 0
            ? (results.Failed ? "部分来源不可用，请重试。" : "没有结果，请尝试其他关键词。")
            : $"找到 {items.Length} 个版本，点击使用。" + (results.Failed ? "部分来源不可用。" : "");
        ShowOptions(items, async item => await ApplyResult(results, item));
    }

    private async Task ApplyResult(SearchResults results, Candidate item)
    {
        search?.Cancel();
        using var request = new CancellationTokenSource();
        search = request;
        PickerHint.Text = "正在加载所选歌词…";
        try
        {
            var status = await Task.Run(() => lyrics.ApplyAsync(results, item, request.Token));
            if (request.IsCancellationRequested) return;
            if (status is Status.Synced or Status.Plain) ClosePicker();
            else PickerHint.Text = status == Status.Missing ? "该版本暂无歌词，请选择其他结果。" : "加载失败，请重试。";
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
        OptionsScroll.ChangeView(null, 0, null, true);
        foreach (var item in items)
        {
            var text = TrackDetails(item.Song, choice != null && item == items[0]);
            text.Children.Add(new TextBlock { Text = item.Source, Foreground = normal, FontSize = 13 });
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8) };
            button.Click += (_, _) => pick(item);
            Options.Children.Add(button);
        }
    }
}
