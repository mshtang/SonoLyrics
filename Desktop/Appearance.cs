using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;
using Windows.System;
using Microsoft.UI.Input;
using Windows.Graphics;

namespace SonoLyrics;

public sealed partial class MainWindow
{
    private record Appearance(int Size = 30, int TranslationSize = 18, bool Translate = false,
        bool Colors = true, bool Karaoke = true, bool Soften = false, string? LyricFont = null);
    private Appearance style = new();
    private enum DisplayMode { Normal, Immersive, FullScreen, Minimal }
    private DisplayMode mode, beforeScreen;
    private bool fullscreen => mode == DisplayMode.FullScreen;
    private bool immersive => mode is DisplayMode.Immersive or DisplayMode.FullScreen;
    private SizeInt32 restoredSize = new(510, 680);
    private long touchUntil;
    private long upperUntil;
    private bool hovering;
    private long lastMove = Environment.TickCount64;
    private PointInt32? lastMousePosition;
    private bool cursorHidden, windowActive;
    private readonly CursorShield cursorShield = new()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        Visibility = Visibility.Collapsed
    };
    private InputCursor? blankCursor;
    private IntPtr blankCursorHandle;
    private double LyricWidth => Root.ActualWidth * (fullscreen ? .6 : 1);
    private static double CoverShift(double pixelWidth) =>
        10 * Math.Round(pixelWidth * 7 / 2560, MidpointRounding.AwayFromZero);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    // Normal and immersive share a presenter whose limits are in physical pixels.
    private SizeInt32 UpdateWindowMinimum()
    {
        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        double scale = dpi == 0 ? 1d : dpi / 96d;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(area.Width, (int)Math.Ceiling(400 * scale));
        int height = Math.Min(area.Height, (int)Math.Ceiling(500 * scale));
        if (presenter.PreferredMinimumWidth != width) presenter.PreferredMinimumWidth = width;
        if (presenter.PreferredMinimumHeight != height) presenter.PreferredMinimumHeight = height;
        return new(width, height);
    }

    private void EnsureWindowMinimum()
    {
        if (minimal || fullscreen) return;
        var min = UpdateWindowMinimum();
        var size = AppWindow.Size;
        if (presenter.State == OverlappedPresenterState.Restored && (size.Width < min.Width || size.Height < min.Height))
            AppWindow.Resize(new(Math.Max(min.Width, size.Width), Math.Max(min.Height, size.Height)));
    }

    private static Visibility ShowWhen(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void InitializeView()
    {
        App.ConfigureTitleBar(this, DragArea);
        Grid.SetRowSpan(cursorShield, 5);
        Root.Children.Add(cursorShield);
        Sleeve.Translation = new(0, 0, 16);
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPositionChange) EnsureWindowMinimum();
            if (e.DidSizeChange && !minimal && !fullscreen && presenter.State == OverlappedPresenterState.Restored)
                restoredSize = AppWindow.Size;
        };
        Root.Loaded += (_, _) =>
        {
            EnsureWindowMinimum();
            double density = Density;
            Root.XamlRoot.Changed += (_, _) =>
            {
                if (density == Density) return;
                density = Density;
                EnsureWindowMinimum();
            };
        };
        Root.SizeChanged += (_, _) => ResizeView();
        Scroll.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(() => Center(false));
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(TrackPointer), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnMouseAction), true);
        Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnMouseAction), true);
        Activated += (_, e) =>
        {
            windowActive = e.WindowActivationState != WindowActivationState.Deactivated;
            if (!windowActive && !immersive) HideTiming();
            ResetMouseIdle();
        };
        Closed += (_, _) =>
        {
            SetCursorHidden(false);
            blankCursor?.Dispose();
            blankCursor = null;
            if (blankCursorHandle != IntPtr.Zero)
            {
                DestroyCursor(blankCursorHandle);
                blankCursorHandle = IntPtr.Zero;
            }
        };
        Root.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
            var p = e.GetCurrentPoint(Root).Position;
            if (ReferenceEquals(e.OriginalSource, Root) || p.X < 0 || p.Y < 0 ||
                p.X >= Root.ActualWidth || p.Y >= Root.ActualHeight)
            {
                SetHover(false, false);
                if (!immersive) LeaveTiming();
            }
        }), true);
        Root.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) =>
        {
            if (e.PointerDeviceType == PointerDeviceType.Mouse || Picker.Visibility == Visibility.Visible) return;
            if (mode == DisplayMode.Normal) RevealTiming(e.GetPosition(Stage));
            if (immersive || minimal)
                RevealByTouch(minimal && e.GetPosition(Strip).X < Strip.ActualWidth * .25);
        }), true);
        Shortcut(VirtualKey.F8, () => ToggleMinimal(this, new()));
        Shortcut(VirtualKey.F9, () => ToggleFocusMode(this, new()));
        Shortcut(VirtualKey.F11, () => ToggleScreen(this, new()));
        Shortcut(VirtualKey.Escape, () =>
        {
            if (manualRevision != null || songTarget != null) DismissPicker();
            else if (stripSettings != null) stripSettings.Close();
            else if (minimal) ToggleMinimal(this, new());
            else if (fullscreen) ToggleScreen(this, new());
            else if (immersive) ToggleFocusMode(this, new());
        });
        SetupScrolling();
        SetupTiming();
    }

    private void Shortcut(VirtualKey key, Action invoke)
    {
        var shortcut = new KeyboardAccelerator { Key = key };
        shortcut.Invoked += (_, e) => { invoke(); e.Handled = true; };
        Root.KeyboardAccelerators.Add(shortcut);
    }

    private sealed partial class CursorShield : Grid
    {
        public void SetCursor(InputCursor? cursor) => ProtectedCursor = cursor;
    }

    [ComImport, Guid("ac6f5065-90c4-46ce-beb7-05e138e54117"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInputCursorStaticsInterop
    {
        int GetIids(out uint iidCount, out IntPtr iids);
        int GetRuntimeClassName(out IntPtr className);
        int GetTrustLevel(out int trustLevel);
        [PreserveSig]
        int CreateFromHCursor(IntPtr cursor, out IntPtr result);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateCursor(IntPtr instance, int xHotSpot, int yHotSpot,
        int width, int height, byte[] andPlane, byte[] xorPlane);

    [DllImport("user32.dll")]
    private static extern bool DestroyCursor(IntPtr cursor);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    private InputCursor? CreateBlankCursor()
    {
        int width = GetSystemMetrics(13);  // SM_CXCURSOR
        int height = GetSystemMetrics(14); // SM_CYCURSOR
        if (width <= 0) width = 32;
        if (height <= 0) height = 32;
        int bytes = ((width + 15) / 16) * 2 * height;
        var andPlane = new byte[bytes];
        Array.Fill(andPlane, (byte)0xFF);
        var xorPlane = new byte[bytes];
        if (blankCursorHandle == IntPtr.Zero)
            blankCursorHandle = CreateCursor(GetModuleHandle(null), 0, 0, width, height, andPlane, xorPlane);
        if (blankCursorHandle == IntPtr.Zero) return null;

        const string classId = "Microsoft.UI.Input.InputCursor";
        var iid = typeof(IInputCursorStaticsInterop).GUID;
        if (WindowsCreateString(classId, classId.Length, out var hstring) != 0) return null;
        try
        {
            if (RoGetActivationFactory(hstring, ref iid, out var factoryPtr) != 0) return null;
            try
            {
                var factory = (IInputCursorStaticsInterop)Marshal.GetObjectForIUnknown(factoryPtr);
                if (factory.CreateFromHCursor(blankCursorHandle, out var cursorAbi) != 0 || cursorAbi == IntPtr.Zero)
                    return null;
                try { return WinRT.MarshalInspectable<InputCursor>.FromAbi(cursorAbi); }
                finally { Marshal.Release(cursorAbi); }
            }
            finally { Marshal.Release(factoryPtr); }
        }
        finally { WindowsDeleteString(hstring); }
    }

    private void SetCursorHidden(bool hidden)
    {
        if (hidden == cursorHidden) return;
        if (hidden)
        {
            blankCursor ??= CreateBlankCursor();
            if (blankCursor == null) return;
            cursorShield.SetCursor(blankCursor);
            cursorShield.Visibility = Visibility.Visible;
        }
        else
        {
            cursorShield.Visibility = Visibility.Collapsed;
            cursorShield.SetCursor(null);
        }
        cursorHidden = hidden;
    }

    private void ResetMouseIdle()
    {
        lastMove = Environment.TickCount64;
        SetCursorHidden(false);
    }

    private void OnMouseAction(object sender, PointerRoutedEventArgs e)
    {
        if (fullscreen && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) ResetMouseIdle();
    }

    private void UpdateFullscreenCursor()
    {
        if (!windowActive || Picker.Visibility == Visibility.Visible || !GetCursorPos(out var mouse))
        {
            ResetMouseIdle();
            return;
        }

        // Scrolling lyrics can change the hit target under a stationary mouse.
        var origin = AppWindow.Position;
        var size = AppWindow.Size;
        bool inside = mouse.X >= origin.X && mouse.X < origin.X + size.Width &&
                      mouse.Y >= origin.Y && mouse.Y < origin.Y + size.Height;
        if (!inside || lastMousePosition is not { } last || last.X != mouse.X || last.Y != mouse.Y)
            ResetMouseIdle();
        lastMousePosition = mouse;
        SetCursorHidden(inside && !HoldingControls && Environment.TickCount64 - lastMove >= 3000);
    }

    private void TrackPointer(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        if (fullscreen) UpdateFullscreenCursor();
        else lastMove = Environment.TickCount64;
        if (minimal)
        {
            var p = e.GetCurrentPoint(Strip).Position;
            SetHover(!dragging && p.X >= Strip.ActualWidth - Math.Max(Strip.ActualWidth * .3, StripActions.ActualWidth + 8) && p.X < Strip.ActualWidth &&
                p.Y >= 0 && p.Y < Strip.ActualHeight,
                !dragging && p.X >= 0 && p.X < Math.Max(Strip.ActualWidth * .25, StripTransport.ActualWidth + 8) &&
                p.Y >= 0 && p.Y < Strip.ActualHeight);
            return;
        }
        if (!immersive)
        {
            RevealTiming(e.GetCurrentPoint(Stage).Position, mouse: true);
            return;
        }
        if (!fullscreen)
        {
            TrackImmersiveEdges(e.GetCurrentPoint(Stage).Position.Y);
            return;
        }
        var point = e.GetCurrentPoint(ExitFocus).Position;
        SetHover(point.X >= 0 && point.X < ExitFocus.ActualWidth &&
            point.Y >= 0 && point.Y < ExitFocus.ActualHeight);
    }

    private void TrackImmersiveEdges(double y)
    {
        if (Stage.ActualHeight - y <= 64) revealControlsUntil = Environment.TickCount64 + 800;
        double upperEdge = TimingPanel.IsHitTestVisible ? TimingPanel.Margin.Top + TimingPanel.ActualHeight : 64;
        SetHover(y >= 0 && y <= upperEdge);
    }

    private bool stripLeft, touchLeft;
    private void SetHover(bool value, bool left = false)
    {
        if (hovering == value && stripLeft == left) return;
        if (mode == DisplayMode.Immersive && hovering && !value) upperUntil = Environment.TickCount64 + 800;
        stripLeft = left;
        hovering = value;
        UpdateChrome();
    }

    private void RevealByTouch(bool left = false)
    {
        touchLeft = left;
        touchUntil = Environment.TickCount64 + 5000;
        UpdateChrome();
    }

    private void ModeChanged()
    {
        EnsureWindowMinimum();
        ModesFlyout.Hide();
        ClearSeek();
        HideTiming();
        upperUntil = revealControlsUntil = 0;
        overControls = false;
        overFind = false;
        UpdateBackgroundMotion();
        UpdateKeepAwake();
        stripLayout = null;
        hovering = false;
        stripLeft = touchLeft = false;
        touchUntil = 0;
        lastMousePosition = null;
        ResetMouseIdle();
        ResizeView();
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private bool keepingAwake;

    // Windows ties the continuous request to the calling thread. Always update it on the UI thread.
    private void UpdateKeepAwake()
    {
        bool required = fullscreen && connected && snapshot?.State == Transport.Playing
            && !lifetime.IsCancellationRequested;
        if (required == keepingAwake) return;

        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 1, ES_DISPLAY_REQUIRED = 2;
        uint flags = required ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS;
        if (SetThreadExecutionState(flags) != 0) keepingAwake = required;
    }

    private void ExitFocusClick(object sender, RoutedEventArgs args)
    {
        if (fullscreen) ToggleScreen(sender, args);
        else ToggleFocusMode(sender, args);
    }

    private void UpdateChrome()
    {
        if (fullscreen) UpdateFullscreenCursor();
        bool idle = Environment.TickCount64 - lastMove > 3000;
        Toolbar.Opacity = idle && !Rooms.Flyout.IsOpen && !ModeButton.Flyout.IsOpen &&
            !SettingsButton.Flyout.IsOpen && !ModesFlyout.IsOpen && Picker.Visibility == Visibility.Collapsed ? .52 : 1;
        bool reveal = hovering || Environment.TickCount64 < touchUntil;
        if (mode == DisplayMode.Immersive)
            reveal |= draggingTiming || Environment.TickCount64 < upperUntil;
        if (minimal)
        {
            bool touch = Environment.TickCount64 < touchUntil;
            bool left = ControlsVisible && (touch ? touchLeft : stripLeft);
            reveal = !left && (touch ? !touchLeft || !ControlsVisible : hovering);
            StripTransport.IsHitTestVisible = StripPrev.IsTabStop = StripPlay.IsTabStop = StripNext.IsTabStop = left;
            StripTransport.Opacity = left ? 1 : 0;
        }
        StripSearchAction.IsTabStop = StripSettings.IsTabStop = QuitButton.IsTabStop = minimal && reveal;
        StripActions.IsHitTestVisible = minimal && reveal;
        StripActions.Opacity = minimal && reveal ? 1 : 0;
        ExitFocus.Visibility = ShowWhen(immersive);
        ModeLabel.Text = fullscreen ? Ui.Fullscreen : immersive ? Ui.Immersive : minimal ? Ui.Minimal : Ui.Normal;
        string exitLabel = fullscreen ? Ui.ExitFullscreen : Ui.ExitImmersive;
        ToolTipService.SetToolTip(ExitFocus, exitLabel);
        AutomationProperties.SetName(ExitFocus, exitLabel);
        ExitFocus.IsTabStop = ExitFocus.IsHitTestVisible = immersive && reveal;
        ExitFocus.Opacity = reveal ? 1 : 0;
        DragArea.Visibility = ShowWhen(ExtendsContentIntoTitleBar && !fullscreen && !minimal);
        Strip.Visibility = ShowWhen(minimal);
        Toolbar.Visibility = ShowWhen(!minimal && !immersive);
        Header.Visibility = ShowWhen(mode == DisplayMode.Normal && Empty.Visibility == Visibility.Collapsed);
        bool solo = fullscreen && Empty.Visibility == Visibility.Visible;
        ScreenInfo.Visibility = ShowWhen(fullscreen);
        Grid.SetColumnSpan(ScreenInfo, solo ? 2 : 1);
        Grid.SetColumn(Stage, fullscreen ? 1 : 0);
        Grid.SetColumnSpan(Stage, fullscreen ? 1 : 2);
        Stage.Visibility = ShowWhen(!minimal && !solo);
        bool showLogo = Cover.Source == null;
        HeaderLogo.Visibility = LargeLogo.Visibility = ScreenLogo.Visibility = ShowWhen(showLogo);
        double chrome = (DragArea.Visibility == Visibility.Visible ? DragArea.Height : 0)
            + (Toolbar.ActualHeight > 0 ? Toolbar.ActualHeight + Toolbar.Margin.Top : 42)
            + (Footer.Visibility == Visibility.Visible ? (Footer.ActualHeight > 0 ? Footer.ActualHeight : 102) : 0);
        double maxSleeve = Math.Min(Root.ActualHeight * (showLogo ? .25 : .3), Root.ActualHeight - chrome - 175);
        LargeSleeve.Width = LargeSleeve.Height = Math.Clamp(maxSleeve, 70, 260);
        if (fullscreen)
        {
            ScreenArtist.Text = Artist.Text;
            ScreenAlbum.Text = Album.Text;
            ScreenArtist.Visibility = ShowWhen(Artist.Text.Length > 0);
            ScreenAlbum.Visibility = ShowWhen(Album.Text.Length > 0);
            double width = Root.ActualWidth * (solo ? 1 : .4);
            double shift = solo ? 0 : CoverShift(Root.ActualWidth * Density) / Density;
            ScreenInfo.Margin = new(24 + 2 * shift, 24, 24, ControlsVisible ? 126 : 24);
            ScreenSleeve.Width = ScreenSleeve.Height = Math.Max(0, Math.Min(width - 48 - 2 * shift,
                Math.Min(width * .78, Root.ActualHeight * (showLogo ? .25 : solo ? .51 : .43))));
            if (!solo || displayed?.Status is Status.Missing or Status.Unavailable or Status.Instrumental) UpgradeCover();
            ScreenTitle.FontSize = Math.Clamp(width / 13, 24, 48);
            ScreenArtist.FontSize = ScreenAlbum.FontSize = Math.Clamp(width / 22, 16, 26);
        }
        LayoutControls();
        EmptySong.Visibility = ShowWhen(EmptySong.Text.Length > 0);
        EmptyArtist.Visibility = ShowWhen(EmptyArtist.Text.Length > 0);
        Separator.Text = Artist.Text.Length > 0 && Album.Text.Length > 0 ? "  ·  " : "";
        Credits.Visibility = ShowWhen(Artist.Text.Length > 0 || Album.Text.Length > 0);
        var details = Artist.Text + Separator.Text + Album.Text;
        if (!Equals(ToolTipService.GetToolTip(Credits), details))
            ToolTipService.SetToolTip(Credits, details);
    }

    private void ResizeView()
    {
        UpdateChrome();
        if (Picker.Visibility == Visibility.Visible) UpdatePickerLayout();
        if (minimal) { UpdateTiming(clock.Position(Environment.TickCount64)); return; }
        Lines.Spacing = fullscreen ? Math.Max(24, Root.ActualHeight * .03) : 25;
        double inset = fullscreen ? Root.ActualWidth * .0375 :
            Math.Max(26, (LyricWidth - (immersive ? 940 : 760)) / 2);
        Lines.Margin = new(inset, 0, inset, 0);
        Restyle();
        Center(false);
    }

    private void OpenRoomsMenu(object sender, object args)
    {
        var menu = (MenuFlyout)sender;
        StyleToolbarMenu(menu);
        RoomChevron.Glyph = "\uE70E";
        Rooms.Background = (Brush)Root.Resources["ModeOpenBackground"];
        Rooms.Resources["ButtonBackgroundPointerOver"] = Root.Resources["ModeOpenBackgroundPointerOver"];
        Rooms.Resources["ButtonBackgroundPressed"] = Root.Resources["ModeOpenBackgroundPressed"];
        menu.Items.Clear();
        if (choices.Length == 0)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = Ui.NoDevices, IsEnabled = false });
            return;
        }
        foreach (var room in choices)
        {
            var item = new MenuFlyoutItem { Text = room.Name, Tag = room };
            if (room.Id == playback.Selected)
                item.Icon = new FontIcon { Glyph = "\uE73E", Foreground = (Brush)Root.Resources["ModeCheckForeground"] };
            item.Click += SelectRoom;
            menu.Items.Add(item);
        }
    }

    private void CloseRoomsMenu(object sender, object args)
    {
        RoomChevron.Glyph = "\uE70D";
        Rooms.ClearValue(Control.BackgroundProperty);
        Rooms.Resources.Remove("ButtonBackgroundPointerOver");
        Rooms.Resources.Remove("ButtonBackgroundPressed");
    }

    private void OpenSettingsMenu(object sender, object args)
    {
        foreach (MenuFlyoutItem item in LanguageMenu.Items)
            item.Icon = item.Tag as string == Ui.Preference ? new FontIcon { Glyph = "\uE73E" } : null;
        StyleToolbarMenu((MenuFlyout)sender);
    }

    private void StyleToolbarMenu(MenuFlyout menu)
    {
        double toolbarBottom = Toolbar.ActualHeight > 0
            ? Toolbar.TransformToVisual(Root).TransformPoint(default).Y + Toolbar.ActualHeight
            : 74;
        menu.MenuFlyoutPresenterStyle = new Style(typeof(MenuFlyoutPresenter))
        {
            Setters =
            {
                new Setter(Control.BackgroundProperty, Root.Resources["ToolbarMenuBackground"]),
                new Setter(FrameworkElement.MaxHeightProperty, Math.Max(80, Root.ActualHeight - toolbarBottom - 12))
            }
        };
    }

    private void OpenModeMenu(object sender, object args)
    {
        StyleToolbarMenu((MenuFlyout)sender);
        ModeChevron.Glyph = "\uE70E";
        ModeButton.Background = (Brush)Root.Resources["ModeOpenBackground"];
        ModeButton.Resources["ButtonBackgroundPointerOver"] = Root.Resources["ModeOpenBackgroundPointerOver"];
        ModeButton.Resources["ButtonBackgroundPressed"] = Root.Resources["ModeOpenBackgroundPressed"];
        MinimalItem.IsEnabled = mode == DisplayMode.Normal && manualRevision == null && songTarget == null;
        NormalItem.Icon = ImmersiveItem.Icon = FullscreenItem.Icon = null;
        var current = fullscreen ? FullscreenItem : immersive ? ImmersiveItem : NormalItem;
        current.Icon = new FontIcon { Glyph = "\uE73E", Foreground = (Brush)Root.Resources["ModeCheckForeground"] };
    }

    private void CloseModeMenu(object sender, object args)
    {
        ModeChevron.Glyph = "\uE70D";
        ModeButton.ClearValue(Control.BackgroundProperty);
        ModeButton.Resources.Remove("ButtonBackgroundPointerOver");
        ModeButton.Resources.Remove("ButtonBackgroundPressed");
    }

    private void SelectMode(object sender, RoutedEventArgs args)
    {
        var item = (MenuFlyoutItem)sender;
        if (item == MinimalItem) ToggleMinimal(sender, args);
        else if (item == FullscreenItem)
        {
            if (!fullscreen) ToggleScreen(sender, args);
        }
        else
        {
            var target = item == ImmersiveItem ? DisplayMode.Immersive : DisplayMode.Normal;
            if (fullscreen)
            {
                beforeScreen = target;
                ToggleScreen(sender, args);
            }
            else if (mode != target) ToggleFocusMode(sender, args);
        }
    }

    private void ToggleFocusMode(object sender, RoutedEventArgs args)
    {
        if (minimal) return;
        if (fullscreen)
        {
            beforeScreen = DisplayMode.Normal;
            ToggleScreen(sender, args);
            return;
        }
        mode = immersive ? DisplayMode.Normal : DisplayMode.Immersive;
        ModeChanged();
    }

    private void ToggleScreen(object sender, RoutedEventArgs args)
    {
        if (minimal) return;
        if (!fullscreen) beforeScreen = mode;
        mode = fullscreen ? beforeScreen : DisplayMode.FullScreen;
        if (fullscreen) AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        else AppWindow.SetPresenter(presenter);
        ModeChanged();
        DispatcherQueue.TryEnqueue(() => Center(false));
    }

    private async void OpenAbout(object sender, RoutedEventArgs args) => await ShowAboutAsync();

    private double DialogContentWidth => Math.Clamp(Root.ActualWidth - 80, 272, 422);

    private async Task ShowAboutAsync()
    {
        const string repo = "https://github.com/mshtang/SonoLyrics";
        var panel = new StackPanel { Width = DialogContentWidth, Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = Ui.Version(AppVersion.Current), Opacity = .8 });
        if (lastFlowDevice != null)
            panel.Children.Add(new TextBlock { Text = Ui.Renderer(lastFlowDevice), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = Ui.Description, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new HyperlinkButton { Content = Ui.Project, NavigateUri = new(repo) });
        panel.Children.Add(new TextBlock { Text = Ui.Notices, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new HyperlinkButton { Content = Ui.Licenses, NavigateUri = new($"{repo}/blob/v{AppVersion.Current}/THIRD-PARTY.md") });
        var dialog = new ContentDialog
        {
            Title = "SonoLyrics", CloseButtonText = Ui.Close, XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(100, Root.ActualHeight - 190) }
        };
#if LAYOUT_CHECK
        dialog.Opened += async (_, _) =>
        {
            await Capture("about", dialog);
            dialog.Hide();
        };
#endif
        await dialog.ShowAsync();
    }

    private async void OpenAppearance(object sender, RoutedEventArgs args) => await ShowAppearanceAsync();

    private async Task ShowAppearanceAsync()
    {
        var fonts = LyricFonts();
        var font = new ComboBox
        {
            Header = Ui.LyricFont, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = fonts.Prepend(Ui.SystemDefault).ToArray(),
            SelectedIndex = Array.IndexOf(fonts, style.LyricFont) + 1
        };
        var preview = new TextBlock
        {
            Text = rows.Count > 0 ? rows[Math.Max(0, highlighted)].Original.Text : Ui.FontSample,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var previewBox = new Border
        {
            Height = 64,
            Margin = new Thickness(0, 6, 0, 0),
            Child = preview
        };
        string? SelectedFont() => font.SelectedIndex > 0 ? (string)font.SelectedItem : null;
        void PreviewFont() => SetFont(preview, SelectedFont() is string name ? new FontFamily(name) : null);
        font.SelectionChanged += (_, _) => PreviewFont();
        var size = new Slider { Header = Ui.LineSize, Minimum = 24, Maximum = 42, Value = style.Size };
        void PreviewSize() => preview.FontSize = size.Value;
        size.ValueChanged += (_, _) => PreviewSize();
        PreviewFont();
        PreviewSize();
        var translate = new CheckBox { Content = Ui.Translations, IsChecked = style.Translate };
        var secondary = new Slider { Header = Ui.TranslationSize, Minimum = 14, Maximum = 26, Value = style.TranslationSize };
        var colors = new CheckBox { Content = Ui.Colors, IsChecked = style.Colors };
        var karaoke = new CheckBox { Content = Ui.Karaoke, IsChecked = style.Karaoke };
        var soften = new CheckBox { Content = Ui.Soften, IsChecked = style.Soften };
        var panel = new StackPanel
        {
            Width = DialogContentWidth, Spacing = 6,
            Children = { font, size, translate, secondary, karaoke, colors, soften, previewBox }
        };
        var dialog = new ContentDialog
        {
            Title = Ui.Appearance, XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark,
            PrimaryButtonText = Ui.Save, CloseButtonText = Ui.Cancel,
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(100, Root.ActualHeight - 190) }
        };
#if LAYOUT_CHECK
        dialog.Opened += async (_, _) =>
        {
            await Capture("appearance", dialog);
            font.SelectedIndex = 1;
            if (preview.FontFamily.Source != fonts[0])
                throw new InvalidOperationException("Lyrics font preview");
            size.Value = 42;
            if (preview.FontSize != 42 || previewBox.Height != 64)
                throw new InvalidOperationException("Lyrics size preview");
            dialog.Hide();
        };
#endif
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        style = new((int)size.Value, (int)secondary.Value, translate.IsChecked == true,
            colors.IsChecked == true, karaoke.IsChecked == true, soften.IsChecked == true, SelectedFont());
        ApplyPalette();
        Restyle();
        ScheduleCue();
        Center(false);
        Save();
    }

    private static void Fade(UIElement element, Action? onFadeOut = null)
    {
        var story = new Storyboard();
        var fade = new DoubleAnimation { From = onFadeOut == null ? 0 : 1, To = onFadeOut == null ? 1 : 0,
            Duration = TimeSpan.FromMilliseconds(380) };
        if (onFadeOut != null) story.Completed += (_, _) => onFadeOut();
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        story.Children.Add(fade);
        story.Begin();
    }
}
