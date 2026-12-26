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
    private void RepeatClick(object sender, RoutedEventArgs e) => Send(ControlAction.Repeat);

    private void RenderPlayModes(ControlState state)
    {
        bool supported = state.Can(ControlAction.Shuffle);
        bool narrow = ControlBar.ActualWidth < 320;
        ShuffleButton.Visibility = RepeatButton.Visibility = ShowWhen(!narrow && (!immersive || fullscreen));
        MoreModes.Visibility = ShowWhen(narrow && (!immersive || fullscreen));
        ShuffleItem.IsEnabled = RepeatItem.IsEnabled = supported;
        ShuffleItem.IsChecked = state.Shuffled;
        RepeatItem.Text = state.Loop switch { 1 => Ui.RepeatAll, 2 => Ui.RepeatOne, _ => Ui.RepeatOff };
        RepeatIcon.Glyph = state.Loop == 2 ? "\uE8ED" : "\uE8EE";
        ShuffleButton.Foreground = state.Shuffled ? active : white;
        RepeatButton.Foreground = state.Loop != 0 ? active : white;
        Describe(ShuffleButton, Ui.Shuffle, supported);
        Describe(RepeatButton, RepeatItem.Text, supported);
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
        Register(VirtualKey.R, () => Send(ControlAction.Repeat), true);
        Register(VirtualKey.S, () => Send(ControlAction.Shuffle), true);
    }
}
