using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private bool mediaKeys = true;
    private void ShuffleClick(object sender, RoutedEventArgs e) => Send(ControlAction.Shuffle);
    private readonly DispatcherTimer repeatHover = new();

    private void RepeatClick(object sender, RoutedEventArgs e)
    {
        var item = (RadioButton)sender;
        int loop = item == RepeatOne ? 2 : item == RepeatAll ? 1 : 0;
        ShowRepeat(false);
        if (controlState?.Loop != loop) Send(ControlAction.Repeat, loop);
    }

    private void ShowRepeat(bool open)
    {
        repeatHover.Stop();
        if (open && ControlsVisible && ShuffleButton.IsEnabled && !minimal && Picker.Visibility == Visibility.Collapsed)
        {
            ShowVolume(false);
            var point = ShuffleButton.TransformToVisual(Root).TransformPoint(new(0, 0));
            RepeatPanel.Margin = new(point.X, 0, 0, Math.Max(0, Root.ActualHeight - point.Y));
            RepeatPanel.Visibility = Visibility.Visible;
        }
        else RepeatPanel.Visibility = Visibility.Collapsed;
    }

    private void RenderPlayModes(ControlState state)
    {
        bool supported = state.Can(ControlAction.Shuffle);
        if (!supported) ShowRepeat(false);
        RepeatOff.IsChecked = state.Loop == 0;
        RepeatOne.IsChecked = state.Loop == 2;
        RepeatAll.IsChecked = state.Loop == 1;
        ShuffleIcon.Foreground = supported && state.Shuffled ? active : white;
        ShuffleIcon.Opacity = supported && state.Shuffled ? 1 : .38;
        Describe(ShuffleButton, Ui.Shuffle, supported);
    }

    private void InitializeMediaKeys()
    {
        void Register(VirtualKey key, Action invoke, bool ctrl = false)
        {
            var shortcut = new KeyboardAccelerator { Key = key,
                Modifiers = ctrl ? VirtualKeyModifiers.Control : VirtualKeyModifiers.None };
            shortcut.Invoked += (_, e) =>
            {
                if (!mediaKeys || !ControlsVisible || !windowActive || Picker.Visibility == Visibility.Visible ||
                    VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count != 0) return;
                var focused = FocusManager.GetFocusedElement(Root.XamlRoot);
                if (focused is TextBox or Slider or ComboBox or RichEditBox ||
                    key == VirtualKey.Space && focused is ButtonBase { FocusState: FocusState.Keyboard }) return;
                invoke();
                e.Handled = true;
            };
            Root.KeyboardAccelerators.Add(shortcut);
        }
        void SeekBy(int delta)
        {
            if (clock.Position(Environment.TickCount64) is long ms) Send(ControlAction.Seek, (int)(ms / 1000) + delta);
        }
        void Adjust(int delta)
        {
            if (controlState?.Volume != null) RoomLevel.Value = Math.Clamp(RoomLevel.Value + delta, 0, 100);
        }
        Register(VirtualKey.Space, () => TransportClick(PlayButton, new()));
        Register(VirtualKey.Left, () => Send(ControlAction.Previous), true);
        Register(VirtualKey.Right, () => Send(ControlAction.Next), true);
        Register(VirtualKey.Left, () => SeekBy(-5));
        Register(VirtualKey.Right, () => SeekBy(5));
        Register(VirtualKey.Up, () => Adjust(2));
        Register(VirtualKey.Down, () => Adjust(-2));
        Register(VirtualKey.M, () => MuteClick(MuteButton, new()));
        Register(VirtualKey.R, () => { if (controlState != null) Send(ControlAction.Repeat, (controlState.Loop + 1) % 3); }, true);
        Register(VirtualKey.S, () => Send(ControlAction.Shuffle), true);
    }
}
