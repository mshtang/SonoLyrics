using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private ControlState? songTarget;
    private Grid? visibleActions;
    private record SongCommand(ControlState Target, CatalogSong Song, QueueAction Action);
    private SongCommand? pendingSong;

    private void SearchSongClick(object sender, RoutedEventArgs e)
    {
        if (!ControlsVisible || Picker.Visibility == Visibility.Visible) return;
        songTarget = controlState! with { };
        if (SongCountry.ItemsSource == null)
        {
            var country = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            SongCountry.ItemsSource = new[] { country, "US", "CN", "HK", "TW", "DE", "GB", "JP", "KR", "CA", "AU", "SG" }
                .Where(s => s.Length == 2).Distinct().ToArray();
            SongCountry.SelectedIndex = 0;
            SongCountry.SelectionChanged += (_, _) =>
            {
                if (songTarget == null) return;
                search?.Cancel();
                ShowActions(null);
                Options.Children.Clear();
                SetHint(ui => ui.SongHint);
            };
        }
        Picker.Visibility = SearchBar.Visibility = SongCountry.Visibility = Visibility.Visible;
        ForgetButton.Visibility = PickerHeader.Visibility = Visibility.Collapsed;
        PickerTitle.Text = Ui.FindSong;
        PickerAction.Content = Ui.Back;
        Keywords.Text = "";
        Keywords.Focus(FocusState.Programmatic);
        SetHint(ui => ui.SongHint);
        UpdateChrome();
    }

    private async Task SearchSongs(CancellationToken token)
    {
        var songs = await SongSearch.SearchAsync(Keywords.Text, (string)SongCountry.SelectedItem, token);
        token.ThrowIfCancellationRequested();
        PresentSongs(songs);
    }

    private void ShowActions(Grid? actions)
    {
        if (visibleActions == actions) return;
        if (visibleActions != null) visibleActions.Visibility = Visibility.Collapsed;
        visibleActions = actions;
        if (actions != null)
        {
            RefreshSongActions();
            actions.Visibility = Visibility.Visible;
        }
    }

    private void RefreshSongActions()
    {
        if (visibleActions is not { } actions) return;
        var radio = controlState?.IsRadio == true;
        Grid.SetColumnSpan((Button)actions.Children[0], radio ? actions.ColumnDefinitions.Count : 1);
        for (int i = 1; i < actions.Children.Count; i++)
            actions.Children[i].Visibility = radio ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PresentSongs(CatalogSong[] songs)
    {
        OptionsScroll.ChangeView(null, 0, null, true);
        SetHint(ui => songs.Length == 0 ? ui.NoResults : ui.SongActions);
        foreach (var song in songs)
        {
            var row = new Grid();
            var details = new Button
            {
                Content = TrackDetails(song.Details), Padding = new(12, 5, 12, 19), MinHeight = 76,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var actions = new Grid
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 25, 45, 54)),
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new(6), Padding = new(2), ColumnSpacing = 4,
                Visibility = Visibility.Collapsed
            };
            row.Children.Add(details);
            row.Children.Add(actions);
            void AddAction(string label, QueueAction action)
            {
                var button = new Button
                {
                    Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                    Padding = new(2), MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                AutomationProperties.SetName(button, $"{label} · {song.TrackName}");
                button.Click += (_, _) => RequestSong(song, action);
                Grid.SetColumn(button, actions.ColumnDefinitions.Count);
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
                actions.Children.Add(button);
            }
            AddAction(Ui.PlayNow, QueueAction.Now);
            AddAction(Ui.PlayNext, QueueAction.Next);
            AddAction(Ui.PlayLast, QueueAction.Last);
            details.Click += (_, _) => ShowActions(visibleActions == actions ? null : actions);
            details.GotFocus += (_, _) => { if (details.FocusState == FocusState.Keyboard) ShowActions(actions); };
            row.PointerEntered += (_, e) =>
            {
                if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) ShowActions(actions);
            };
            row.PointerExited += (_, e) =>
            {
                if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && visibleActions == actions) ShowActions(null);
            };
            Options.Children.Add(row);
        }
    }

    private void RequestSong(CatalogSong song, QueueAction action)
    {
#if !LAYOUT_CHECK
        if (songTarget == null || !ControlsVisible || pendingSong != null || !SearchSubmit.IsEnabled) return;
        pendingSong = new(songTarget, song, action);
        ShowActions(null);
        SetHint(ui => ui.AddingSong);
        calibrating?.Cancel();
        DispatchCommand();
#endif
    }

    private async Task QueueSong(SongCommand command)
    {
        if (!ControlsVisible || command.Target.RoomId != controlState!.RoomId ||
            command.Target.Group != controlState.Group) return;
        Keywords.IsEnabled = SearchSubmit.IsEnabled = SongCountry.IsEnabled = false;
        Options.IsHitTestVisible = false;
        busy = true;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        writing = request;
        try
        {
            var result = await Task.Run(() => sonos.QueueAsync(command.Target, command.Song, command.Action, request.Token));
            if (!ReferenceEquals(songTarget, command.Target)) return;
            SetHint(ui => result switch
            {
                QueueResult.Unsupported => ui.QueueUnsupported,
                QueueResult.NoAccount => ui.QueueAccount,
                QueueResult.AddedOnly => ui.AddedOnly,
                _ => $"{ui.SongAdded} · {command.Song.TrackName}"
            });
        }
        catch (Exception)
        {
            if (ReferenceEquals(songTarget, command.Target)) SetHint(ui => ui.QueueFailed);
        }
        finally
        {
            Keywords.IsEnabled = SearchSubmit.IsEnabled = SongCountry.IsEnabled = true;
            Options.IsHitTestVisible = true;
            writing = null;
            busy = false;
            nextPoll = 0;
            if (!lifetime.IsCancellationRequested)
            {
                if (pendingCommand != null) DispatchCommand();
                else await Poll();
            }
        }
    }
}
