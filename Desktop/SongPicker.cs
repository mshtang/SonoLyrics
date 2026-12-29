using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private ControlState? songTarget;
    private Grid? visibleActions;
    private readonly Dictionary<Grid, (Border Scrim, TextBlock? Duration)> songOverlays = [];
    private CancellationTokenSource? songArtLoad;
    private PlaybackSource? displayedSource;
    private record SongCommand(ControlState Target, CatalogSong Song, QueueAction Action,
        string? RadioUri, Transport? State);
    private SongCommand? pendingSong;
    private (SongCommand Command, ContentDialog Dialog)? radioPrompt;

    private void SearchSongClick(object sender, RoutedEventArgs e)
    {
        if (!ControlsVisible || (Picker.Visibility == Visibility.Visible && !pickerClosing)) return;
        songTarget = controlState! with { };
        OpenPicker();
        SearchBar.Visibility = Visibility.Visible;
        PickerAction.Visibility = Visibility.Collapsed;
        ForgetButton.Visibility = PickerHeader.Visibility = Visibility.Collapsed;
        PickerTitle.Text = Ui.FindSong;
        PickerAction.Content = Ui.Back;
        Keywords.Text = "";
        Keywords.Focus(FocusState.Programmatic);
        SetHint(ui => ui.SongHint);
        Options.Children.Clear();
        OptionsScroll.Visibility = Visibility.Collapsed;
        UpdateChrome();
    }

    private async Task SearchSongs(CancellationToken token)
    {
        var songs = await SongSearch.SearchAsync(Keywords.Text, songRegion ?? SystemSongRegion, token);
        token.ThrowIfCancellationRequested();
        PresentSongs(songs);
    }

    private void ShowActions(Grid? actions)
    {
        if (visibleActions == actions) return;
        if (visibleActions != null)
        {
            visibleActions.Opacity = 0;
            visibleActions.IsHitTestVisible = false;
            foreach (var button in visibleActions.Children.OfType<Button>()) button.IsTabStop = false;
            if (songOverlays.TryGetValue(visibleActions, out var oldOverlay))
            {
                oldOverlay.Scrim.Opacity = 0;
                if (oldOverlay.Duration != null) oldOverlay.Duration.Opacity = 1;
            }
        }
        visibleActions = actions;
        displayedSource = null;
        if (actions != null)
        {
            RefreshSongActions();
            actions.Opacity = 1;
            actions.IsHitTestVisible = true;
            foreach (var button in actions.Children.OfType<Button>()) button.IsTabStop = true;
            if (songOverlays.TryGetValue(actions, out var overlay))
            {
                overlay.Scrim.Opacity = 1;
                if (overlay.Duration != null) overlay.Duration.Opacity = 0;
            }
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
        }
        if (songOverlays.TryGetValue(actions, out var overlay))
            overlay.Scrim.Width = queue ? 176 : 104;
    }

    private void PresentSongs(CatalogSong[] songs)
    {
        songArtLoad?.Cancel();
        var artLoad = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        songArtLoad = artLoad;
        songOverlays.Clear();
        OptionsScroll.Visibility = ShowWhen(songs.Length > 0);
        OptionsScroll.ChangeView(null, 0, null, true);
        if (songs.Length == 0) SetHint(ui => ui.NoResults);
        else SetHint(SongActionHint);
        foreach (var song in songs)
        {
            var row = new Grid
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(15, 255, 255, 255)),
                CornerRadius = new(8)
            };
            var sleeve = new Grid
            {
                Width = 44, Height = 44, CornerRadius = new(7),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center
            };
            sleeve.Children.Add(new FontIcon
            {
                Glyph = "\uE8D6", FontSize = 16, Opacity = 0.45,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            var art = new Image
            {
                Stretch = Stretch.UniformToFill, Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) }
            };
            sleeve.Children.Add(art);
            var trackDetails = TrackDetails(song.Details, compact: false);
            var duration = (trackDetails.Children[0] as Grid)?.Children.OfType<TextBlock>().LastOrDefault();
            var content = new Grid { ColumnSpacing = 10 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
            content.Children.Add(sleeve);
            Grid.SetColumn(trackDetails, 1);
            trackDetails.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(trackDetails);
            var details = new Button
            {
                Content = content, Padding = new(10, 8, 10, 8), MinHeight = 62,
                Style = (Style)Root.Resources["Tool"], Height = double.NaN,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var scrimBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5)
            };
            scrimBrush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, 12, 16, 22), Offset = 0 });
            scrimBrush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(185, 12, 16, 22), Offset = 0.42 });
            scrimBrush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(225, 12, 16, 22), Offset = 1 });
            var scrim = new Border
            {
                Width = 176, HorizontalAlignment = HorizontalAlignment.Right,
                CornerRadius = new(0, 8, 8, 0), Background = scrimBrush,
                IsHitTestVisible = false, Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) }
            };
            var actions = new Grid
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(215, 13, 18, 25)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0),
                CornerRadius = new(10), Padding = new(2), MinHeight = 40,
                Opacity = 0, IsHitTestVisible = false,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) }
            };
            Canvas.SetZIndex(scrim, 1);
            Canvas.SetZIndex(actions, 2);
            row.Children.Add(details);
            row.Children.Add(actions);
            row.Children.Add(scrim);
            songOverlays[actions] = (scrim, duration);
            void AddAction(string label, QueueAction action)
            {
                var button = new Button
                {
                    Content = label, ContentTemplate = (DataTemplate)Root.Resources[$"Queue{action}"],
                    Tag = action, Style = (Style)Root.Resources["Tool"], Padding = new(0), Width = 36,
                    IsTabStop = false
                };
                ToolTipService.SetToolTip(button, label);
                AutomationProperties.SetName(button, $"{label} · {song.TrackName}");
#if !LAYOUT_CHECK
                button.Click += async (_, _) => await RequestSong(song, action);
#endif
                Grid.SetColumn(button, actions.ColumnDefinitions.Count);
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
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
            if (song.ArtworkUri is { } uri) _ = LoadSongArtwork(art, uri, artLoad.Token);
        }
    }

    private async Task LoadSongArtwork(Image target, Uri uri, CancellationToken token)
    {
        try
        {
            using var response = await Images.GetAsync(uri, token);
            if (!response.IsSuccessStatusCode) return;
            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            if ((ulong)decoder.PixelWidth * decoder.PixelHeight > 4000000) return;
            stream.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = 96 };
            await image.SetSourceAsync(stream);
            if (token.IsCancellationRequested) return;
            target.Source = image;
            target.Opacity = 1;
        }
        catch (Exception) { /* Thumbnails are optional; keep placeholder icon. */ }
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
        Keywords.IsEnabled = SearchSubmit.IsEnabled = false;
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
            Keywords.IsEnabled = SearchSubmit.IsEnabled = true;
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
