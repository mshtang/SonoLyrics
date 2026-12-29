using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private readonly SolidColorBrush modeTileTransparent = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    private readonly SolidColorBrush mutedModeBrush = new(Windows.UI.Color.FromArgb(135, 255, 255, 255));

    private void ShuffleClick(object sender, RoutedEventArgs e) => Send(ControlAction.Shuffle);

    private void RepeatClick(object sender, RoutedEventArgs e)
    {
        var item = (Button)sender;
        int loop = item == RepeatOneButton ? 2 : item == RepeatAllButton ? 1 : 0;
        if (controlState?.Loop != loop) Send(ControlAction.Repeat, loop);
    }

    private void OpenModesFlyout(object sender, object args)
    {
        if (sender is Flyout flyout)
        {
            flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                Setters =
                {
                    new Setter(Control.BackgroundProperty, modeTileTransparent),
                    new Setter(Control.PaddingProperty, new Thickness(0)),
                    new Setter(Control.BorderThicknessProperty, new Thickness(0)),
                    new Setter(Control.CornerRadiusProperty, new CornerRadius(8))
                }
            };
        }
        UpdateChrome();
    }

    private void CloseModesFlyout(object sender, object args)
    {
        if (immersive) revealControlsUntil = Environment.TickCount64 + 800;
        UpdateChrome();
    }

    private void ModesWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (controlState?.Volume == null) return;
        RoomLevel.Value = Math.Clamp(RoomLevel.Value + 2 * Math.Sign(e.GetCurrentPoint(Root).Properties.MouseWheelDelta), 0, 100);
        e.Handled = true;
    }

    private void StyleModeTile(Button button, bool supported, bool selected)
    {
        bool on = supported && selected;
        button.IsEnabled = supported;
        button.Background = on ? (Brush)Root.Resources["MintTileBackground"] : modeTileTransparent;
        button.Foreground = on ? active : white;
        button.Opacity = !supported ? .35 : selected ? 1 : .82;
        if (on)
        {
            button.Resources["ButtonBackgroundPointerOver"] = Root.Resources["MintTileBackgroundPointerOver"];
            button.Resources["ButtonBackgroundPressed"] = Root.Resources["MintTileBackgroundPressed"];
            button.Resources["ButtonForegroundPointerOver"] = active;
            button.Resources["ButtonForegroundPressed"] = active;
        }
        else
        {
            button.Resources.Remove("ButtonBackgroundPointerOver");
            button.Resources.Remove("ButtonBackgroundPressed");
            button.Resources.Remove("ButtonForegroundPointerOver");
            button.Resources.Remove("ButtonForegroundPressed");
        }
    }

    private void RenderPlayModes(ControlState state)
    {
        bool supported = state.Can(ControlAction.Shuffle);
        bool shuffleOn = supported && state.Shuffled;
        int loop = supported ? state.Loop : 0;

        ModesArrows.Stroke = ModesOpen.Stroke = ModesClosed.Stroke = shuffleOn ? active : mutedModeBrush;
        ModesOpen.Visibility = ShowWhen(loop != 1);
        ModesRepeatAll.Visibility = ShowWhen(loop == 1);
        ModesOneDot.Visibility = ShowWhen(loop == 2);

        StyleModeTile(RepeatOffButton, supported, loop == 0);
        StyleModeTile(RepeatOneButton, supported, loop == 2);
        StyleModeTile(RepeatAllButton, supported, loop == 1);
        StyleModeTile(ShuffleButton, supported, shuffleOn);

        bool canOpen = supported || state.Volume != null || state.Muted != null;
        ModesButton.IsEnabled = canOpen;
        UpdateModesDescription(state, draggingLevel ? (int)RoomLevel.Value : state.Volume);
    }

    private void UpdateModesDescription(ControlState state, int? volume)
    {
        bool supported = state.Can(ControlAction.Shuffle);
        var parts = new List<string>();
        if (supported)
        {
            if (state.Shuffled) parts.Add(Ui.Shuffle);
            parts.Add(state.Loop == 2 ? Ui.RepeatOne : state.Loop == 1 ? Ui.RepeatAll : Ui.RepeatOff);
        }
        if (state.Muted == true) parts.Add(Ui.Mute);
        else if (volume != null) parts.Add($"{Ui.Volume} {volume}");
        string tooltip = state.Muted == true ? Ui.Mute : volume != null ? $"{Ui.Volume} {volume}" : Ui.PlayModes;
        string help = parts.Count > 0 || state.Grouped
            ? string.Join(" · ", state.Grouped ? parts.Append(Ui.GroupScope) : parts)
            : Ui.PlayModes;
        AutomationProperties.SetName(ModesButton, Ui.PlayModes);
        AutomationProperties.SetHelpText(ModesButton, help);
        if (!Equals(ToolTipService.GetToolTip(ModesButton), tooltip)) ToolTipService.SetToolTip(ModesButton, tooltip);
    }

    private void InitializeMediaKeys()
    {
        void Register(VirtualKey key, Action invoke, bool ctrl = false)
        {
            var shortcut = new KeyboardAccelerator { Key = key,
                Modifiers = ctrl ? VirtualKeyModifiers.Control : VirtualKeyModifiers.None };
            shortcut.Invoked += (_, e) =>
            {
                if (!ControlsVisible || !windowActive || Picker.Visibility == Visibility.Visible ||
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
