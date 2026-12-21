using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Display menu (Figma 2.0 Flyouts, "Frame 16" / "Frame 17"): a right-click on the empty middle of the
// title bar, or on the fullscreen capsule, lists that bar's items (shown or hidden, and with 位置调节 their
// order) and the 个性化 submenu (opacities, reveal delay, 控件位置调节). Choices apply to every
// console window and are saved in appearance.json.
public sealed partial class ConsoleWindow
{
    private double captionTextOpacity = 1;

    // 位置调节: while on, the menu shows drag handles and its item rows can be dragged into a new order;
    // submenus, the tool icons and showing / hiding pause. Off again when the menu closes.
    private bool arrangeItems;

    private static List<ConsoleTitleBarItems> TitleOrder() => ConsoleBarOrder.Parse(Appearance.Settings.ConsoleTitleBarOrder, ConsoleBarOrder.Title);
    private static List<ConsoleTitleBarItems> CapsuleOrder() => ConsoleBarOrder.Parse(Appearance.Settings.ConsoleFullscreenBarOrder, ConsoleBarOrder.Capsule);

    private FrameworkElement? TitleElement(ConsoleTitleBarItems item) => item switch
    {
        ConsoleTitleBarItems.VmName => Switcher,
        ConsoleTitleBarItems.Power => Power,
        ConsoleTitleBarItems.SessionMode => SessionMode,
        ConsoleTitleBarItems.EnhancedQuality => Quality,
        ConsoleTitleBarItems.Resolution => Resolution,
        ConsoleTitleBarItems.Zoom => Zoom,
        ConsoleTitleBarItems.AspectLock => AspectLockButton,
        ConsoleTitleBarItems.Audio => Audio,
        ConsoleTitleBarItems.Mic => Mic,
        ConsoleTitleBarItems.Sas => Sas,
        ConsoleTitleBarItems.Screenshot => Screenshot,
        ConsoleTitleBarItems.Fps => Fps,
        _ => null
    };

    private FrameworkElement? CapsuleElement(ConsoleTitleBarItems item) => item switch
    {
        ConsoleTitleBarItems.Power => CapsulePower,
        ConsoleTitleBarItems.SessionMode => CapsuleMode,
        ConsoleTitleBarItems.EnhancedQuality => CapsuleQuality,
        ConsoleTitleBarItems.Resolution => CapsuleResolution,
        ConsoleTitleBarItems.Zoom => CapsuleZoom,
        ConsoleTitleBarItems.AspectLock => CapsuleAspect,
        ConsoleTitleBarItems.Audio => CapsuleAudio,
        ConsoleTitleBarItems.Mic => CapsuleMic,
        ConsoleTitleBarItems.Sas => CapsuleSas,
        ConsoleTitleBarItems.Screenshot => CapsuleScreenshot,
        ConsoleTitleBarItems.Fps => CapsuleFps,
        ConsoleTitleBarItems.Theme => CapsuleTheme,
        _ => null
    };

    // Puts the bar's buttons in the saved order (only moves the ones out of place).
    private static void ApplyBarOrder(Panel panel, List<ConsoleTitleBarItems> order, Func<ConsoleTitleBarItems, FrameworkElement?> element)
    {
        var current = panel.Children.ToList();
        var wanted = order.Select(element).OfType<UIElement>().Where(current.Contains).ToList();
        wanted.AddRange(current.Where(e => !wanted.Contains(e)));
        if (wanted.SequenceEqual(current)) return;
        panel.Children.Clear();
        foreach (var e in wanted) panel.Children.Add(e);
    }

    private void ApplyTitleBarItems()
    {
        var items = Appearance.Settings.TitleBarItems;
        Switcher.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.VmName));
        Power.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Power));
        SessionMode.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.SessionMode));
        Quality.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.EnhancedQuality));
        Resolution.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Resolution));
        Zoom.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Zoom));
        AspectLockButton.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.AspectLock));
        Audio.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Audio));
        Mic.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Mic));
        Sas.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Sas));
        Screenshot.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Screenshot));
        Fps.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Fps));
        ThemeToggle.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Theme));
        ApplyBarOrder(Actions, TitleOrder(), TitleElement);
        // 个性化: the strip's content at the text opacity (its fill follows in Render); the caption buttons
        // follow in SyncCaptionButtons, open menus through ConsoleMenuSurface.
        ConsoleMenuSurface.Apply(Appearance.Settings.ConsoleTextOpacityFactor, Appearance.Settings.ConsoleBackgroundOpacityFactor);
        double text = Appearance.Settings.ConsoleTextOpacityFactor;
        foreach (var child in TitleStrip.Children) child.Opacity = child == LeftCaption || child == Actions ? 1 : text;
        // On the tools themselves rather than their panel, so the VM icon can stay at 100 % (应用到虚拟机图标 off).
        bool iconApart = Appearance.Settings.ConsoleVmIconOpacityFactor != text;
        foreach (var child in Actions.Children) child.Opacity = child == Switcher && iconApart ? 1 : text;
        SwitchName.Opacity = iconApart ? text : 1;
        bool showIcon = Appearance.Settings.ConsoleShowVmIcon;
        SwitchIcon.Visibility = ShowWhen(showIcon);
        if (Switcher.Content is Grid name)
        {
            name.ColumnSpacing = showIcon ? 4 : 0;
            name.ColumnDefinitions[0].Width = new GridLength(showIcon ? 16 : 0);
        }
        // The window buttons at the left fade their glyphs only, like the system ones.
        foreach (var button in LeftCaption.Children.OfType<Button>())
            if (button.Content is Panel glyph) glyph.Children[0].Opacity = text;
        ApplyCaptionSide();
        if (captionTextOpacity != text)
        {
            captionTextOpacity = text;
            SyncCaptionButtons();
        }
    }

    // From the window subclass: a right-click on the caption (drag) area at a screen point.
    private bool OnCaptionRightClick(int screenX, int screenY)
    {
        if (closing || fullscreen || Root.XamlRoot is not { } root) return false;
        var point = new PointStruct { X = screenX, Y = screenY };
        if (!ScreenToClient(windowHwnd, ref point)) return false;
        double scale = root.RasterizationScale;
        ShowTitleBarMenu(new Windows.Foundation.Point(point.X / scale, point.Y / scale));
        return true;
    }

    private Flyout? titleBarMenu;
    private Windows.Foundation.Point titleBarMenuAt;

    // Rows: the bar's items in its order (the capsule's VM name first and fixed) and 个性化 (a submenu; last until moved).
    // Item rows with a submenu (VM, power, resolution, zoom, session) open that dropdown to the
    // right and show or hide the item only from the check area; every other row shows or hides it (or
    // flips its switch) with a click anywhere but its tool icon. The tool icon is the bar's tool itself,
    // working and showing state as on the bar. With 位置调节 on, the check area holds a drag handle,
    // hidden items' names are dimmed and item rows are dragged to reorder. The menu stays open throughout.
    internal void ShowTitleBarMenu(Windows.Foundation.Point at)
    {
        titleBarMenu?.Hide();
        titleBarMenuAt = at;
        bool capsule = fullscreen;
        var theme = Root.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var textBrush = ConsoleBrush("ConsoleMenuText", theme);
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var panel = new StackPanel { Spacing = MenuRowSpacing, RequestedTheme = theme, MinWidth = 110 - 2 * MenuContentInset };
        var syncs = new List<Action>();
        void SyncAll() { foreach (var sync in syncs) sync(); }

        (string LabelKey, RoutedEventHandler? Submenu, Button? Tool, Func<ConsoleIconKind>? Icon) Spec(ConsoleTitleBarItems item) => item switch
        {
            ConsoleTitleBarItems.VmName => ("Console_TitleItem_VmName", OnSwitcher, null, null),
            ConsoleTitleBarItems.Power => ("Console_FsItem_Power", OnPowerMenu, null, null),
            ConsoleTitleBarItems.SessionMode => ("Console_FsItem_SessionMode", OnSessionModeMenu, null, null),
            ConsoleTitleBarItems.EnhancedQuality => ("Advanced_EnhancedQuality", OnQualityMenu, null, null),
            ConsoleTitleBarItems.Resolution => ("Console_FsItem_Resolution", OnResolutionMenu, null, null),
            ConsoleTitleBarItems.Zoom => ("Console_FsItem_Zoom", OnZoomMenu, null, null),
            ConsoleTitleBarItems.AspectLock => ("Console_TitleItem_AspectLock", null, AspectLockButton, () => AspectLockIcon.Kind),
            ConsoleTitleBarItems.Audio => ("Console_FsItem_Audio", null, Audio, () => AudioIcon.Kind),
            ConsoleTitleBarItems.Mic => ("Console_FsItem_Mic", null, Mic, () => MicIcon.Kind),
            ConsoleTitleBarItems.Sas => ("Console_Sas", null, Sas, () => ConsoleIconKind.Keyboard),
            ConsoleTitleBarItems.Screenshot => ("Console_FsItem_Screenshot", null, Screenshot, () => ConsoleIconKind.Screenshot),
            ConsoleTitleBarItems.Fps => ("Console_Fps", null, null, null),
            ConsoleTitleBarItems.Personalize => ("Console_Personalize", null, null, null), // its row is built apart
            _ => ("Console_TitleItem_Theme", null, ThemeToggle, () => ThemeToggleIcon.Kind)
        };
        bool Shown(ConsoleTitleBarItems item) => capsule
            ? Appearance.Settings.FullscreenBarItems.HasFlag((ConsoleFullscreenBarItems)(int)item)
            : Appearance.Settings.TitleBarItems.HasFlag(item);
        void Flip(ConsoleTitleBarItems item)
        {
            if (capsule)
                Appearance.Set(Appearance.Settings with { ConsoleFullscreenBarMask = (int)Appearance.Settings.FullscreenBarItems ^ (int)item });
            else
                Appearance.Set(Appearance.Settings with
                {
                    ConsoleTitleBarMask = ((int)Appearance.Settings.TitleBarItems ^ (int)item) | AppearanceSettings.TitleBarMaskV2
                });
        }

        var order = capsule ? CapsuleOrder() : TitleOrder();
        List<ConsoleTitleBarItems> rowsItems = capsule ? [ConsoleTitleBarItems.VmName, .. order] : [.. order];
        double labelColumn = rowsItems.Select(item => TextWidth(L10n.Get(Spec(item).LabelKey), MenuFontSize)).Max();
        const double CaretColumn = 12, ToolSize = 24;

        Button Small(UIElement content)
        {
            var small = new Button
            {
                Content = content,
                Style = itemStyle,
                Width = ToolSize,
                Height = ToolSize,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                Foreground = textBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            UseToolHover(small, theme);
            return small;
        }

        // A row: caret | label | * | tool | check area (trailing).
        (Button Row, TextBlock Text) Row(string label, bool caret, Button? toolButton, UIElement trailing)
        {
            var table = new Grid();
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CaretColumn) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelColumn) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16 + ToolSize) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4 + ToolSize) });
            if (caret)
                table.Children.Add(new ConsoleStrokeIcon { Kind = ConsoleIconKind.CaretRight, IconSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var text = new TextBlock { Text = label, FontSize = MenuFontSize, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            table.Children.Add(text);
            if (toolButton != null)
            {
                Grid.SetColumn(toolButton, 3);
                table.Children.Add(toolButton);
            }
            Grid.SetColumn((FrameworkElement)trailing, 4);
            table.Children.Add(trailing);
            var row = new Button
            {
                Content = table,
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(MenuItemPadding, 0, 4, 0),
                Foreground = textBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                RenderTransform = new TranslateTransform()
            };
            UseToolHover(row, theme);
            return (row, text);
        }

        // The bar's tool, from the menu: same action, same state icon, same availability.
        Button? ToolButton(Button? tool, Func<ConsoleIconKind>? icon)
        {
            if (tool == null || icon == null) return null;
            var glyph = new ConsoleStrokeIcon { Kind = icon(), IconSize = MenuIconSize };
            var button = Small(glyph);
            button.IsEnabled = tool.IsEnabled;
            button.Click += (_, _) =>
            {
                if (!tool.IsEnabled || arrangeItems) return;
                if (tool == ThemeToggle)
                {
                    OnThemeToggle(tool, new RoutedEventArgs());
                    // The menu is drawn in the window's theme: show it again in the new one.
                    DispatcherQueue.TryEnqueue(() => { if (!closing) ShowTitleBarMenu(titleBarMenuAt); });
                    return;
                }
                // The bar button's own handler (it may be hidden from the bar).
                RoutedEventHandler action = tool == Audio ? OnMute : tool == Mic ? OnMicToggle : tool == Sas ? OnSas
                    : tool == AspectLockButton ? OnAspectLock : OnScreenshot;
                action(tool, new RoutedEventArgs());
            };
            syncs.Add(() =>
            {
                glyph.Kind = icon();
                button.IsEnabled = tool.IsEnabled;
            });
            return button;
        }

        // 位置调节: rows in `draggable` follow the pointer; the others make room.
        var draggable = new List<Button>();
        var dragItems = new List<ConsoleTitleBarItems>();
        Button? dragging = null;
        double dragStartY = 0;
        int dragFrom = 0, dragTo = 0;
        bool dragMoved = false;
        const double Pitch = 30 + MenuRowSpacing;

        void DragPressed(Button row, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            int index = draggable.IndexOf(row);
            if (!arrangeItems || index < 0) return;
            dragging = row;
            dragFrom = dragTo = index;
            dragStartY = e.GetCurrentPoint(panel).Position.Y;
            dragMoved = false;
            row.CapturePointer(e.Pointer);
            Canvas.SetZIndex(row, 1);
        }

        void DragMoved(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (dragging == null) return;
            double dy = e.GetCurrentPoint(panel).Position.Y - dragStartY;
            if (!dragMoved && Math.Abs(dy) < 4) return;
            dragMoved = true;
            dy = Math.Clamp(dy, -dragFrom * Pitch, (draggable.Count - 1 - dragFrom) * Pitch);
            ((TranslateTransform)dragging.RenderTransform).Y = dy;
            dragTo = Math.Clamp(dragFrom + (int)Math.Round(dy / Pitch), 0, draggable.Count - 1);
            for (int j = 0; j < draggable.Count; j++)
            {
                if (j == dragFrom) continue;
                double shift = j > dragFrom && j <= dragTo ? -Pitch : j < dragFrom && j >= dragTo ? Pitch : 0;
                ((TranslateTransform)draggable[j].RenderTransform).Y = shift;
            }
        }

        void DragReleased()
        {
            if (dragging is not { } row) return;
            dragging = null;
            Canvas.SetZIndex(row, 0);
            foreach (var other in draggable) ((TranslateTransform)other.RenderTransform).Y = 0;
            if (!dragMoved || dragTo == dragFrom) return;
            panel.Children.Move((uint)panel.Children.IndexOf(row), (uint)panel.Children.IndexOf(draggable[dragTo]));
            draggable.RemoveAt(dragFrom);
            draggable.Insert(dragTo, row);
            var item = dragItems[dragFrom];
            dragItems.RemoveAt(dragFrom);
            dragItems.Insert(dragTo, item);
            if (OpenSubmenuAnchor == row) OpenSubmenu?.Hide(); // it would stay at the row's old place
            string saved = string.Join(",", dragItems);
            Appearance.Set(capsule
                ? Appearance.Settings with { ConsoleFullscreenBarOrder = saved }
                : Appearance.Settings with { ConsoleTitleBarOrder = saved });
        }

        ConsoleStrokeIcon Grip() => new()
        {
            Kind = ConsoleIconKind.Grip,
            IconSize = MenuIconSize,
            Visibility = Visibility.Collapsed,
            Foreground = new SolidColorBrush(theme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A)
                : Windows.UI.Color.FromArgb(0xFF, 0xC5, 0xC5, 0xC5))
        };

        void MakeDraggable(Button row, ConsoleTitleBarItems item)
        {
            draggable.Add(row);
            dragItems.Add(item);
            row.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => DragPressed(row, e)), true);
            row.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => DragMoved(e)), true);
            row.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => DragReleased()), true);
            row.PointerCaptureLost += (_, _) => DragReleased();
        }

        // 个性化: a submenu (opacities, reveal delay, 控件位置调节, more settings). It also opens while 控件位置调节
        // is on, so that switch can be turned off again; a drag moves the row and is no click.
        void AddPersonalize()
        {
            var more = new Grid { Width = ToolSize, Height = ToolSize, HorizontalAlignment = HorizontalAlignment.Right };
            var dots = new ConsoleStrokeIcon { Kind = ConsoleIconKind.More, IconSize = MenuIconSize, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var grip = Grip();
            grip.HorizontalAlignment = HorizontalAlignment.Center;
            grip.VerticalAlignment = VerticalAlignment.Center;
            more.Children.Add(dots);
            more.Children.Add(grip);
            var row = Row(L10n.Get("Console_Personalize"), true, null, more).Row;
            row.Tag = SubmenuTag;
            row.Click += (_, _) =>
            {
                if (dragMoved)
                {
                    if (dragging == null) dragMoved = false;
                    return;
                }
                OnSubmenuRow(row, () => ShowPersonalizeMenu(row, theme, SyncAll), duringArrange: true);
            };
            MakeDraggable(row, ConsoleTitleBarItems.Personalize);
            void Sync()
            {
                grip.Visibility = ShowWhen(arrangeItems);
                dots.Visibility = ShowWhen(!arrangeItems);
            }
            Sync();
            syncs.Add(Sync);
            panel.Children.Add(row);
        }

        foreach (var item in rowsItems)
        {
            if (item == ConsoleTitleBarItems.Personalize)
            {
                AddPersonalize();
                continue;
            }
            var spec = Spec(item);
            bool canDrag = order.Contains(item);
            var check = new ConsoleStrokeIcon { Kind = ConsoleIconKind.Check, IconSize = MenuIconSize };
            var grip = Grip();
            var trailingGlyphs = new Grid();
            trailingGlyphs.Children.Add(check);
            trailingGlyphs.Children.Add(grip);
            var checkButton = Small(trailingGlyphs);
            var (row, text) = Row(L10n.Get(spec.LabelKey), spec.Submenu != null, ToolButton(spec.Tool, spec.Icon), checkButton);
            bool hovered = false;
            void SyncCheck()
            {
                bool on = Shown(item);
                bool arrange = arrangeItems && canDrag;
                grip.Visibility = ShowWhen(arrange);
                check.Visibility = ShowWhen(!arrange && (on || hovered));
                check.Opacity = on ? 1 : 0.38;
                checkButton.IsHitTestVisible = !arrange;
                text.Opacity = arrange && !on ? 0.38 : 1;
            }
            row.PointerEntered += (_, _) => { hovered = true; SyncCheck(); };
            row.PointerExited += (_, _) => { hovered = false; SyncCheck(); };
            checkButton.Click += (_, _) =>
            {
                if (arrangeItems) return;
                Flip(item);
                SyncCheck();
            };
            row.Click += (sender, args) =>
            {
                if (dragMoved && dragging == null && draggable.Contains(row)) { dragMoved = false; return; }
                if (arrangeItems) return;
                if (spec.Submenu is { } open) OnSubmenuRow(row, () => open(row, args));
                else { Flip(item); SyncCheck(); }
            };
            if (spec.Submenu != null) row.Tag = SubmenuTag; // ShowAligned places the submenu to the row's right
            if (canDrag) MakeDraggable(row, item);
            SyncCheck();
            syncs.Add(SyncCheck);
            panel.Children.Add(row);
        }

        var card = ConsoleMenuSurface.Wrap(panel, theme);
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = CreateCompactFlyoutPresenterStyle(theme),
            Content = card
        };
        // Tool states (mute, mic, theme, availability) follow the bar while the menu is open.
        var refresh = DispatcherQueue.CreateTimer();
        refresh.Interval = TimeSpan.FromMilliseconds(250);
        refresh.Tick += (_, _) => { if (dragging == null) SyncAll(); };
        flyout.Opened += (_, _) =>
        {
            refresh.Start();
            if (capsule) capsuleTimer.Stop(); // the capsule stays while its menu is open
        };
        flyout.Closed += (_, _) =>
        {
            refresh.Stop();
            if (titleBarMenu == flyout)
            {
                titleBarMenu = null;
                arrangeItems = false;
            }
            if (capsule && fullscreen && !pinned && !capsuleTimer.IsEnabled) capsuleTimer.Start();
        };
        titleBarMenu = flyout;
        var margin = ConsoleMenuSurface.ShadowMargin;
        // The card's corner at the pointer (the popup carries the shadow margin around the card).
        flyout.ShowAt(Root, new FlyoutShowOptions
        {
            Position = new Windows.Foundation.Point(at.X - margin.Left, at.Y - margin.Top),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShowMode = FlyoutShowMode.Standard
        });
    }

    // 画质偏好 (bar button, capsule button, display-menu row): the same per-VM value as VM settings > Advanced;
    // a new choice reconnects an enhanced session. Greyed out unless the session is (or will open as) enhanced.
    private void OnQualityMenu(object sender, RoutedEventArgs args) => ShowCompactFlyout((FrameworkElement)sender, EnhancedQualityOptions());

    private static string EnhancedQualityKey(ConsoleEnhancedQuality quality) => quality switch
    {
        ConsoleEnhancedQuality.FrameRate => "Advanced_EnhancedQualityFps",
        ConsoleEnhancedQuality.Quality => "Advanced_EnhancedQualitySharp",
        _ => "Advanced_EnhancedQualityBalanced"
    };

    private bool CanChooseEnhancedQuality => !closing && (IsEnhanced || IsAppSession || TargetEnhanced);

    private List<CompactMenuOption> EnhancedQualityOptions()
    {
        var current = Appearance.Settings.GetEnhancedQuality(vm.Id);
        CompactMenuOption Option(ConsoleEnhancedQuality quality) =>
            new(L10n.Get(EnhancedQualityKey(quality)), current == quality, CanChooseEnhancedQuality, () => ChooseEnhancedQuality(quality));
        return [Option(ConsoleEnhancedQuality.FrameRate), Option(ConsoleEnhancedQuality.Balanced), Option(ConsoleEnhancedQuality.Quality)];
    }

    // Saved for this VM (the same value as VM settings > Advanced), then an enhanced session reconnects
    // the way a session-mode switch does, so the choice takes effect at once.
    private void ChooseEnhancedQuality(ConsoleEnhancedQuality quality)
    {
        if (closing || vm.Id == Guid.Empty || Appearance.Settings.GetEnhancedQuality(vm.Id) == quality) return;
        PersistSetting(Appearance.Settings.WithVmEnhancedQuality(vm.Id, quality));
        if (powerState == VmState.Running && IsEnhanced && view is View.Connected or View.WaitingForFrame or View.Connecting)
            SwitchSessionMode(ConsoleSessionMode.RdpEnhanced, forceReconnect: true);
    }

    // 个性化 submenu, to the right of its row: 透明文字图标 and 透明菜单背景 (percent), 全屏顶栏展现延迟 (seconds),
    // each with its switch; plain switches; 控件位置调节; 更多设置 (greyed out, not designed yet). A click on a row flips its
    // switch; the mouse wheel over a value row changes the value (1 % or 0.1 s a notch, clamped) and turns
    // its switch on. Every change applies at once: bars, the capsule and the open menus follow.
    private void ShowPersonalizeMenu(Button anchor, ElementTheme theme, Action syncParent)
    {
        var textBrush = ConsoleBrush("ConsoleMenuText", theme);
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var panel = new StackPanel { Spacing = MenuRowSpacing, RequestedTheme = theme };
        var syncs = new List<Action>();
        void SyncAll() { foreach (var sync in syncs) sync(); syncParent(); }
        const double ToolSize = 24;
        string[] labels = ["Console_TextOpacity", "Console_TextOpacityVmIcon", "Console_ShowVmIcon", "Console_BackgroundOpacity", "Console_CapsuleRevealDelay",
            "Console_CaptionLeft", "Console_FpsOverlay", "Console_ArrangeItems", "Console_MoreSettings"];
        double labelColumn = labels.Select(key => TextWidth(L10n.Get(key), MenuFontSize)).Max();
        double valueColumn = new[] { "100%", "2.5s" }.Select(t => TextWidth(t, MenuFontSize)).Max() + 4;

        Button Row(string labelKey, TextBlock? value, UIElement trailing)
        {
            var table = new Grid();
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelColumn) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12 + valueColumn) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4 + ToolSize) });
            table.Children.Add(new TextBlock { Text = L10n.Get(labelKey), FontSize = MenuFontSize, VerticalAlignment = VerticalAlignment.Center });
            if (value != null)
            {
                Grid.SetColumn(value, 2);
                table.Children.Add(value);
            }
            Grid.SetColumn((FrameworkElement)trailing, 3);
            table.Children.Add(trailing);
            var row = new Button
            {
                Content = table,
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(MenuItemPadding, 0, 4, 0),
                Foreground = textBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            UseToolHover(row, theme);
            panel.Children.Add(row);
            return row;
        }

        Grid SwitchHolder(MenuSwitchGlyph glyph)
        {
            var holder = new Grid { Width = ToolSize, Height = ToolSize, HorizontalAlignment = HorizontalAlignment.Right };
            holder.Children.Add(glyph.Root);
            return holder;
        }

        // A value row: the switch, and the value changed by the wheel (which also turns the switch on).
        void ValueRow(string labelKey, Func<bool> on, Func<int> value, Func<int, string> format, int step,
            Func<AppearanceSettings, bool, int?, AppearanceSettings> change)
        {
            var glyph = new MenuSwitchGlyph(theme);
            var text = new TextBlock { FontSize = MenuFontSize, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var row = Row(labelKey, text, SwitchHolder(glyph));
            void Sync()
            {
                glyph.Set(on());
                text.Text = format(value());
                text.Opacity = on() ? 1 : 0.6;
            }
            row.Click += (_, _) => { Appearance.Set(change(Appearance.Settings, !on(), null)); SyncAll(); };
            row.PointerWheelChanged += (_, e) =>
            {
                e.Handled = true;
                int delta = e.GetCurrentPoint(row).Properties.MouseWheelDelta;
                if (delta == 0) return;
                int notches = Math.Max(1, Math.Abs(delta) / 120);
                Appearance.Set(change(Appearance.Settings, true, value() + Math.Sign(delta) * notches * step));
                SyncAll();
            };
            Sync();
            syncs.Add(Sync);
        }

        // A row with just a switch, saved for every console window; greyed out while `enabled` is false (the
        // saved choice stays).
        void SwitchRow(string labelKey, Func<bool> on, Func<AppearanceSettings, bool, AppearanceSettings> change, Func<bool>? enabled = null)
        {
            var glyph = new MenuSwitchGlyph(theme);
            var row = Row(labelKey, null, SwitchHolder(glyph));
            row.Click += (_, _) => { Appearance.Set(change(Appearance.Settings, !on())); SyncAll(); };
            void Sync()
            {
                glyph.Set(on());
                row.IsEnabled = enabled?.Invoke() ?? true;
            }
            Sync();
            syncs.Add(Sync);
        }

        ValueRow("Console_TextOpacity", () => Appearance.Settings.TextOpacityEnabled, () => Appearance.Settings.TextOpacityPercent,
            v => $"{v}%", 1, (s, on, v) => s with
            {
                ConsoleTextOpacityOn = on,
                ConsoleTextOpacity = Math.Clamp(v ?? s.TextOpacityPercent, AppearanceSettings.TextOpacityMin, AppearanceSettings.TextOpacityMax)
            });
        SwitchRow("Console_TextOpacityVmIcon", () => Appearance.Settings.ConsoleTextOpacityOnVmIcon, (s, on) => s with { ConsoleTextOpacityOnVmIcon = on },
            () => Appearance.Settings.TextOpacityEnabled);
        SwitchRow("Console_ShowVmIcon", () => Appearance.Settings.ConsoleShowVmIcon, (s, on) => s with { ConsoleShowVmIcon = on });
        ValueRow("Console_BackgroundOpacity", () => Appearance.Settings.BackgroundOpacityEnabled, () => Appearance.Settings.BackgroundOpacityPercent,
            v => $"{v}%", 1, (s, on, v) => s with
            {
                ConsoleBackgroundOpacityOn = on,
                ConsoleBackgroundOpacity = Math.Clamp(v ?? s.BackgroundOpacityPercent, AppearanceSettings.BackgroundOpacityMin, AppearanceSettings.BackgroundOpacityMax)
            });
        ValueRow("Console_CapsuleRevealDelay", () => Appearance.Settings.ConsoleRevealDelayOn, () => Appearance.Settings.RevealDelayTenths,
            v => $"{(v / 10.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}s", 1, (s, on, v) => s with
            {
                ConsoleRevealDelayOn = on,
                ConsoleRevealDelayTenths = Math.Clamp(v ?? s.RevealDelayTenths, AppearanceSettings.RevealDelayMinTenths, AppearanceSettings.RevealDelayMaxTenths)
            });

        SwitchRow("Console_CaptionLeft", () => Appearance.Settings.ConsoleCaptionButtonsLeft, (s, on) => s with { ConsoleCaptionButtonsLeft = on });
        SwitchRow("Console_FpsOverlay", () => Appearance.Settings.ConsoleFpsOverlay, (s, on) => s with { ConsoleFpsOverlay = on });

        // 控件位置调节 (not saved; off again when the title-bar menu closes).
        var arrangeGlyph = new MenuSwitchGlyph(theme);
        var arrange = Row("Console_ArrangeItems", null, SwitchHolder(arrangeGlyph));
        arrange.Click += (_, _) => { arrangeItems = !arrangeItems; SyncAll(); };
        arrangeGlyph.Set(arrangeItems);
        syncs.Add(() => arrangeGlyph.Set(arrangeItems));

        var moreIcon = new Grid { Width = ToolSize, Height = ToolSize, HorizontalAlignment = HorizontalAlignment.Right };
        moreIcon.Children.Add(new ConsoleStrokeIcon { Kind = ConsoleIconKind.More, IconSize = MenuIconSize, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        Row("Console_MoreSettings", null, moreIcon).IsEnabled = false;

        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = CreateCompactFlyoutPresenterStyle(theme),
            Content = ConsoleMenuSurface.Wrap(panel, theme)
        };
        ShowAligned(flyout, anchor, null);
    }

    // Figma 2.0 Icon/on, Icon/off (16 x 16): a 16 x 10 track at y 3 and a 10 x 10 knob, both fully round.
    // On: #2CDE2C track, knob right. Off: #6E6E6E (dark) or #5E5E5E (light) track, knob left. The knob is
    // #F3F3F3 with a 1 px inside stroke, #C5C5C5 (dark) or #A6A6A6 (light); no shadow.
    private sealed class MenuSwitchGlyph
    {
        private readonly Border track = new() { Width = 16, Height = 10, CornerRadius = new CornerRadius(5) };
        internal Border Knob { get; } = new()
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3)),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        private readonly Brush onTrack, offTrack;
        internal Grid Root { get; } = new() { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        internal MenuSwitchGlyph(ElementTheme theme)
        {
            onTrack = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x2C, 0xDE, 0x2C));
            offTrack = new SolidColorBrush(theme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(0xFF, 0x5E, 0x5E, 0x5E)
                : Windows.UI.Color.FromArgb(0xFF, 0x6E, 0x6E, 0x6E));
            Knob.BorderBrush = new SolidColorBrush(theme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(0xFF, 0xA6, 0xA6, 0xA6)
                : Windows.UI.Color.FromArgb(0xFF, 0xC5, 0xC5, 0xC5));
            var box = new Grid { Width = 16, Height = 10, VerticalAlignment = VerticalAlignment.Center };
            box.Children.Add(track);
            box.Children.Add(Knob);
            Root.Children.Add(box);
        }

        internal bool On { get; private set; }

        internal void Set(bool on)
        {
            On = on;
            track.Background = on ? onTrack : offTrack;
            Knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
    }

    // One click on a row switches submenus: an open submenu of another row closes and this row's opens
    // right after; a click on the row whose submenu is open (or was just light-dismissed by this very
    // press) only closes it.
    private void OnSubmenuRow(FrameworkElement row, Action open, bool duringArrange = false)
    {
        if (arrangeItems && !duringArrange) return;
        if (OpenSubmenu is { IsOpen: true } current)
        {
            bool same = OpenSubmenuAnchor == row;
            if (!same)
                current.Closed += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!closing && titleBarMenu != null) open(); });
            current.Hide();
            return;
        }
        if (SubmenuClosedAt.Row == row && Environment.TickCount64 - SubmenuClosedAt.At < 400) return;
        open();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X, Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ScreenToClient(nint hWnd, ref PointStruct point);
}
