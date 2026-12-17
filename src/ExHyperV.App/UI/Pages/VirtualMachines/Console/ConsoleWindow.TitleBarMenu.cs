using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Display menu (Figma 2.0 Flyouts, "Frame 16" / "Frame 17"): a right-click on the empty middle of the
// title bar, or on the fullscreen capsule, lists that bar's items (shown or hidden, and with 位置调节 their
// order), the low-contrast UI and the (not yet designed) personalisation entry. Choices apply to every
// console window and are saved in appearance.json.
public sealed partial class ConsoleWindow
{
    internal const double LowContrastOpacity = 0.7;

    // 位置调节: while on, the menu shows drag handles and its item rows can be dragged into a new order;
    // submenus, the tool icons and showing / hiding pause. Off again when the menu closes.
    private bool arrangeItems;

    private static readonly ConsoleTitleBarItems[] DefaultTitleOrder =
    [
        ConsoleTitleBarItems.VmName, ConsoleTitleBarItems.Power, ConsoleTitleBarItems.Resolution,
        ConsoleTitleBarItems.Zoom, ConsoleTitleBarItems.SessionMode, ConsoleTitleBarItems.Audio,
        ConsoleTitleBarItems.Mic, ConsoleTitleBarItems.Sas, ConsoleTitleBarItems.AspectLock,
        ConsoleTitleBarItems.Screenshot, ConsoleTitleBarItems.Fps, ConsoleTitleBarItems.Theme
    ];

    // The capsule's VM name stays centred between the pin and the tools, so only the tools move.
    private static readonly ConsoleTitleBarItems[] DefaultCapsuleOrder = DefaultTitleOrder[1..];

    // Stored order first (unknown or repeated names dropped), then any item it lacks at its default place.
    internal static List<ConsoleTitleBarItems> ParseBarOrder(string? stored, ConsoleTitleBarItems[] defaults)
    {
        var order = new List<ConsoleTitleBarItems>();
        foreach (var name in (stored ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (Enum.TryParse<ConsoleTitleBarItems>(name, out var item) && defaults.Contains(item) && !order.Contains(item))
                order.Add(item);
        for (int i = 0; i < defaults.Length; i++)
            if (!order.Contains(defaults[i])) order.Insert(Math.Min(i, order.Count), defaults[i]);
        return order;
    }

    private static List<ConsoleTitleBarItems> TitleOrder() => ParseBarOrder(Appearance.Settings.ConsoleTitleBarOrder, DefaultTitleOrder);
    private static List<ConsoleTitleBarItems> CapsuleOrder() => ParseBarOrder(Appearance.Settings.ConsoleFullscreenBarOrder, DefaultCapsuleOrder);

    private FrameworkElement? TitleElement(ConsoleTitleBarItems item) => item switch
    {
        ConsoleTitleBarItems.VmName => Switcher,
        ConsoleTitleBarItems.Power => Power,
        ConsoleTitleBarItems.SessionMode => SessionMode,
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
        // Low-contrast UI: the whole strip at 70%; the caption buttons follow in SyncCaptionButtons.
        ConsoleMenuSurface.LowContrast = Appearance.Settings.ConsoleLowContrastBar;
        double opacity = Appearance.Settings.ConsoleLowContrastBar ? LowContrastOpacity : 1;
        if (TitleStrip.Opacity != opacity)
        {
            TitleStrip.Opacity = opacity;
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

    // Rows: the bar's items in its order (the capsule's VM name first and fixed), then 低对比度 UI, 位置调节
    // and 个性化. Item rows with a submenu (VM, power, resolution, zoom, session) open that dropdown to the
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
            ConsoleTitleBarItems.Resolution => ("Console_FsItem_Resolution", OnResolutionMenu, null, null),
            ConsoleTitleBarItems.Zoom => ("Console_FsItem_Zoom", OnZoomMenu, null, null),
            ConsoleTitleBarItems.AspectLock => ("Console_TitleItem_AspectLock", null, AspectLockButton, () => AspectLockIcon.Kind),
            ConsoleTitleBarItems.Audio => ("Console_FsItem_Audio", null, Audio, () => AudioIcon.Kind),
            ConsoleTitleBarItems.Mic => ("Console_FsItem_Mic", null, Mic, () => MicIcon.Kind),
            ConsoleTitleBarItems.Sas => ("Console_Sas", null, Sas, () => ConsoleIconKind.Keyboard),
            ConsoleTitleBarItems.Screenshot => ("Console_FsItem_Screenshot", null, Screenshot, () => ConsoleIconKind.Screenshot),
            ConsoleTitleBarItems.Fps => ("Console_Fps", null, null, null),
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
        double labelColumn = rowsItems.Select(item => TextWidth(L10n.Get(Spec(item).LabelKey), MenuFontSize))
            .Append(TextWidth(L10n.Get("Console_LowContrastBar"), MenuFontSize))
            .Append(TextWidth(L10n.Get("Console_CapsuleRevealDelay"), MenuFontSize))
            .Append(TextWidth(L10n.Get("Console_ArrangeItems"), MenuFontSize))
            .Append(TextWidth(L10n.Get("Console_Personalize"), MenuFontSize)).Max();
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

        // 位置调节: rows in `draggable` (consecutive in the panel) follow the pointer; the others make room.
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
            int first = panel.Children.IndexOf(draggable[0]);
            panel.Children.Move((uint)(first + dragFrom), (uint)(first + dragTo));
            draggable.RemoveAt(dragFrom);
            draggable.Insert(dragTo, row);
            var item = dragItems[dragFrom];
            dragItems.RemoveAt(dragFrom);
            dragItems.Insert(dragTo, item);
            string saved = string.Join(",", dragItems);
            Appearance.Set(capsule
                ? Appearance.Settings with { ConsoleFullscreenBarOrder = saved }
                : Appearance.Settings with { ConsoleTitleBarOrder = saved });
        }

        foreach (var item in rowsItems)
        {
            var spec = Spec(item);
            bool canDrag = order.Contains(item);
            var check = new ConsoleStrokeIcon { Kind = ConsoleIconKind.Check, IconSize = MenuIconSize };
            var grip = new ConsoleStrokeIcon
            {
                Kind = ConsoleIconKind.Grip,
                IconSize = MenuIconSize,
                Visibility = Visibility.Collapsed,
                Foreground = new SolidColorBrush(theme == ElementTheme.Light
                    ? Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A)
                    : Windows.UI.Color.FromArgb(0xFF, 0xC5, 0xC5, 0xC5))
            };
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
            if (canDrag)
            {
                draggable.Add(row);
                dragItems.Add(item);
                row.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => DragPressed(row, e)), true);
                row.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => DragMoved(e)), true);
                row.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => DragReleased()), true);
                row.PointerCaptureLost += (_, _) => DragReleased();
            }
            SyncCheck();
            syncs.Add(SyncCheck);
            panel.Children.Add(row);
        }

        // 低对比度 UI and 位置调节: switches; a click anywhere on the row flips them.
        void AddSwitch(string labelKey, Func<bool> get, Action flip)
        {
            var glyph = new MenuSwitchGlyph(theme);
            var holder = new Grid { Width = ToolSize, Height = ToolSize, HorizontalAlignment = HorizontalAlignment.Right };
            holder.Children.Add(glyph.Root);
            var (row, _) = Row(L10n.Get(labelKey), false, null, holder);
            row.Click += (_, _) => { flip(); glyph.Set(get()); SyncAll(); };
            glyph.Set(get());
            syncs.Add(() => glyph.Set(get()));
            panel.Children.Add(row);
        }
        AddSwitch("Console_LowContrastBar", () => Appearance.Settings.ConsoleLowContrastBar,
            () => Appearance.Set(Appearance.Settings with { ConsoleLowContrastBar = !Appearance.Settings.ConsoleLowContrastBar }));
        AddSwitch("Console_CapsuleRevealDelay", () => Appearance.Settings.ConsoleCapsuleRevealDelay,
            () => Appearance.Set(Appearance.Settings with { ConsoleCapsuleRevealDelay = !Appearance.Settings.ConsoleCapsuleRevealDelay }));
        AddSwitch("Console_ArrangeItems", () => arrangeItems, () => arrangeItems = !arrangeItems);

        // Placeholder, greyed out: theme and text colours, resolution and zoom presets (not designed yet).
        var more = new Grid { Width = ToolSize, Height = ToolSize, HorizontalAlignment = HorizontalAlignment.Right };
        more.Children.Add(new ConsoleStrokeIcon { Kind = ConsoleIconKind.More, IconSize = MenuIconSize, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var personalize = Row(L10n.Get("Console_Personalize"), false, null, more).Row;
        personalize.IsEnabled = false;
        panel.Children.Add(personalize);

        var card = ConsoleMenuSurface.Wrap(panel, theme);
        // 低对比度 UI flipped here: this menu follows at once.
        syncs.Add(() => card.Opacity = Appearance.Settings.ConsoleLowContrastBar ? LowContrastOpacity : 1);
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

    // Figma 2.0 switch glyph in a 16 box: a 12 x 8 pill with an 8 knob; on = accent pill, white knob right.
    private sealed class MenuSwitchGlyph
    {
        private readonly Border pill = new() { Width = 12, Height = 8, CornerRadius = new CornerRadius(4) };
        private readonly Microsoft.UI.Xaml.Shapes.Ellipse knob = new() { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Brush onPill, offPill, onKnob, offKnob;
        internal Grid Root { get; } = new() { Width = 12, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        internal MenuSwitchGlyph(ElementTheme theme)
        {
            // Figma: on = #60CDFF track, white knob; off = #6E6E6E track, #C5C5C5 knob (both themes).
            onPill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x60, 0xCD, 0xFF));
            onKnob = new SolidColorBrush(Microsoft.UI.Colors.White);
            offPill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x6E, 0x6E, 0x6E));
            offKnob = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC5, 0xC5, 0xC5));
            Root.Children.Add(pill);
            Root.Children.Add(knob);
        }

        internal void Set(bool on)
        {
            pill.Background = on ? onPill : offPill;
            knob.Fill = on ? onKnob : offKnob;
            knob.Margin = new Thickness(on ? 4 : 0, 0, 0, 0);
        }
    }

    // One click on a row switches submenus: an open submenu of another row closes and this row's opens
    // right after; a click on the row whose submenu is open (or was just light-dismissed by this very
    // press) only closes it.
    private void OnSubmenuRow(FrameworkElement row, Action open)
    {
        if (arrangeItems) return;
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
