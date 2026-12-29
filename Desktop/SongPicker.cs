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
    private PlaybackSource? displayedSource;
    private record SongCommand(ControlState Target, CatalogSong Song, QueueAction Action,
        string? RadioUri, Transport? State);
    private SongCommand? pendingSong;
    private (SongCommand Command, ContentDialog Dialog)? radioPrompt;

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
        displayedSource = null;
        if (actions != null)
        {
            RefreshSongActions();
            actions.Visibility = Visibility.Visible;
        }
    }

    private void RefreshSongActions()
    {
        if (visibleActions is not { } actions) return;
        var source = controlState?.Source ?? PlaybackSource.Unknown;
        if (displayedSource == source) return;
        displayedSource = source;
        var queue = source == PlaybackSource.Queue;
        foreach (var button in actions.Children.OfType<Button>())
        {
            var now = button.Tag is QueueAction.Now;
            button.Visibility = ShowWhen(now || queue);
            button.IsEnabled = queue || (now && source == PlaybackSource.Radio);
            Grid.SetColumnSpan(button, now && !queue ? actions.ColumnDefinitions.Count : 1);
        }
    }

    private void PresentSongs(CatalogSong[] songs)
    {
        OptionsScroll.ChangeView(null, 0, null, true);
        if (songs.Length == 0) SetHint(ui => ui.NoResults);
        else SetHint(SongActionHint);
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
                    Tag = action, Padding = new(2), MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                AutomationProperties.SetName(button, $"{label} · {song.TrackName}");
#if !LAYOUT_CHECK
                button.Click += async (_, _) => await RequestSong(song, action);
#endif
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

    private string SongActionHint(LocalizationService ui) => controlState?.Source switch
    {
        PlaybackSource.Queue or PlaybackSource.Radio => ui.SongActions,
        _ => ui.QueueUnsupported
    };

    private bool SongRequestCurrent(SongCommand command)
    {
        if (lifetime.IsCancellationRequested || !ReferenceEquals(songTarget, command.Target) ||
            !ControlsVisible || controlState!.RoomId != command.Target.RoomId ||
            controlState.Group != command.Target.Group) return false;
        if (command.RadioUri == null) return controlState.Source == PlaybackSource.Queue;
        return command.Action == QueueAction.Now && controlState.Source == PlaybackSource.Radio &&
            controlState.SourceUri == command.RadioUri && snapshot?.State == command.State;
    }

    private void DismissRadioPrompt()
    {
        if (radioPrompt is not { } prompt) return;
        radioPrompt = null;
        prompt.Dialog.Hide();
    }

    private async Task RequestSong(CatalogSong song, QueueAction action)
    {
        if (songTarget == null || !ControlsVisible || radioPrompt != null ||
            pendingSong != null || !SearchSubmit.IsEnabled) return;
        var command = new SongCommand(songTarget, song, action,
            controlState!.Source == PlaybackSource.Radio ? controlState.SourceUri : null, snapshot?.State);
        if (!SongRequestCurrent(command)) return;
        ShowActions(null);
        if (command.RadioUri != null)
        {
            try
            {
                if (!await ConfirmRadio(command)) return;
            }
            catch (Exception)
            {
                if (SongRequestCurrent(command)) SetHint(ui => ui.QueueFailed);
                return;
            }
        }
        SubmitSong(command);
    }

    private void SubmitSong(SongCommand command)
    {
        // A poll may still own the read slot when the dialog completes.
        if (!SongRequestCurrent(command)) return;
        pendingSong = command;
        SetHint(ui => ui.AddingSong);
        calibrating?.Cancel();
        DispatchCommand();
    }

    private async Task<bool> ConfirmRadio(SongCommand command)
    {
        var dialog = new ContentDialog
        {
            Title = Ui.RadioTitle, XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            Content = Ui.RadioMessage(command.Song.TrackName, command.Song.ArtistName, command.Target.Grouped),
            PrimaryButtonText = Ui.RadioPlay, CloseButtonText = Ui.Cancel,
            DefaultButton = ContentDialogButton.Close
        };
        radioPrompt = (command, dialog);
        try
        {
            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary && radioPrompt?.Dialog == dialog;
        }
        finally
        {
            if (radioPrompt?.Dialog == dialog) radioPrompt = null;
        }
    }

    private async Task QueueSong(SongCommand command)
    {
        Keywords.IsEnabled = SearchSubmit.IsEnabled = SongCountry.IsEnabled = false;
        Options.IsHitTestVisible = false;
        busy = true;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        writing = request;
        try
        {
            var result = await Task.Run(() => sonos.QueueAsync(command.Target, command.Song, command.Action,
                request.Token, command.RadioUri));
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
