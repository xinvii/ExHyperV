using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Title-bar display menu (Figma 2.0 Flyouts, "Frame 16"): a right-click on the empty middle of the title
// bar lists the items that can be hidden, the low-contrast bar and the (not yet designed) personalisation
// entry. Choices apply to every console window and are saved in appearance.json.
public sealed partial class ConsoleWindow
{
    internal const double LowContrastOpacity = 0.7;

    private void ApplyTitleBarItems()
    {
        var items = Appearance.Settings.TitleBarItems;
        Switcher.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.VmName));
        Power.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Power));
        SessionMode.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.SessionMode));
        Resolution.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Resolution));
        Zoom.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Zoom));
        Audio.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Audio));
        Mic.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Mic));
        Sas.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Sas));
        Screenshot.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Screenshot));
        Fps.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Fps));
        ThemeToggle.Visibility = ShowWhen(items.HasFlag(ConsoleTitleBarItems.Theme));
        // Low-contrast bar: the whole strip at 70%; the caption buttons follow in SyncCaptionButtons.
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

    // Rows: area 1 (dropdowns) opens that dropdown's menu to the right of the row; area 2 (tools) has the
    // tool's own button in the icon column, working and showing state as on the title bar. In every row
    // only the check area at the right shows or hides the title-bar item; an unchecked row shows its
    // check at the disabled 38% while hovered. Clicks elsewhere on a row do nothing; the menu stays open.
    internal void ShowTitleBarMenu(Windows.Foundation.Point at)
    {
        titleBarMenu?.Hide();
        titleBarMenuAt = at;
        var theme = Root.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var textBrush = ConsoleBrush("ConsoleMenuText", theme);
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var panel = new StackPanel { Spacing = MenuRowSpacing, RequestedTheme = theme, MinWidth = 110 - 2 * MenuContentInset };
        var syncs = new List<Action>();

        // Area 1: the title-bar dropdowns (each row opens its menu). Area 2: the tools (icon = the tool).
        (ConsoleTitleBarItems Flag, string LabelKey, RoutedEventHandler? Submenu, Button? Tool, Func<ConsoleIconKind>? Icon)[] rows =
        [
            (ConsoleTitleBarItems.VmName, "Console_TitleItem_VmName", OnSwitcher, null, null),
            (ConsoleTitleBarItems.Power, "Console_FsItem_Power", OnPowerMenu, null, null),
            (ConsoleTitleBarItems.Resolution, "Console_FsItem_Resolution", OnResolutionMenu, null, null),
            (ConsoleTitleBarItems.Zoom, "Console_FsItem_Zoom", OnZoomMenu, null, null),
            (ConsoleTitleBarItems.SessionMode, "Console_FsItem_SessionMode", OnSessionModeMenu, null, null),
            (ConsoleTitleBarItems.Audio, "Console_FsItem_Audio", null, Audio, () => AudioIcon.Kind),
            (ConsoleTitleBarItems.Mic, "Console_FsItem_Mic", null, Mic, () => MicIcon.Kind),
            (ConsoleTitleBarItems.Sas, "Console_Sas", null, Sas, () => ConsoleIconKind.Keyboard),
            (ConsoleTitleBarItems.Screenshot, "Console_FsItem_Screenshot", null, Screenshot, () => ConsoleIconKind.Screenshot),
            (ConsoleTitleBarItems.Fps, "Console_Fps", null, null, null),
            (ConsoleTitleBarItems.Theme, "Console_TitleItem_Theme", null, ThemeToggle, () => ThemeToggleIcon.Kind),
        ];
        double labelColumn = rows.Select(r => TextWidth(L10n.Get(r.LabelKey), MenuFontSize))
            .Append(TextWidth(L10n.Get("Console_LowContrastBar"), MenuFontSize))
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

        Button Row(string label, bool caret, Func<bool>? isChecked, Action? toggle, Button? tool, Func<ConsoleIconKind>? toolIcon)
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
            if (tool != null && toolIcon != null)
            {
                // The title-bar tool itself, from here: same action, same state icon, same availability.
                var glyph = new ConsoleStrokeIcon { Kind = toolIcon(), IconSize = MenuIconSize };
                var toolButton = Small(glyph);
                toolButton.IsEnabled = tool.IsEnabled;
                toolButton.Click += (_, _) =>
                {
                    if (!tool.IsEnabled) return;
                    if (tool == ThemeToggle)
                    {
                        OnThemeToggle(tool, new RoutedEventArgs());
                        // The menu is drawn in the window's theme: show it again in the new one.
                        DispatcherQueue.TryEnqueue(() => { if (!closing) ShowTitleBarMenu(titleBarMenuAt); });
                        return;
                    }
                    // The title-bar button's own handler (it may be hidden from the title bar).
                    RoutedEventHandler action = tool == Audio ? OnMute : tool == Mic ? OnMicToggle : tool == Sas ? OnSas : OnScreenshot;
                    action(tool, new RoutedEventArgs());
                };
                syncs.Add(() =>
                {
                    glyph.Kind = toolIcon();
                    toolButton.IsEnabled = tool.IsEnabled;
                });
                Grid.SetColumn(toolButton, 3);
                table.Children.Add(toolButton);
            }
            var check = new ConsoleStrokeIcon { Kind = ConsoleIconKind.Check, IconSize = MenuIconSize };
            var checkButton = Small(check);
            checkButton.IsEnabled = toggle != null;
            Grid.SetColumn(checkButton, 4);
            table.Children.Add(checkButton);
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
            bool hovered = false;
            void SyncCheck()
            {
                bool on = isChecked?.Invoke() == true;
                check.Visibility = ShowWhen(on || (hovered && toggle != null));
                check.Opacity = on ? 1 : 0.38;
            }
            row.PointerEntered += (_, _) => { hovered = true; SyncCheck(); };
            row.PointerExited += (_, _) => { hovered = false; SyncCheck(); };
            if (toggle != null) checkButton.Click += (_, _) => { toggle(); SyncCheck(); };
            SyncCheck();
            syncs.Add(SyncCheck);
            return row;
        }

        foreach (var r in rows)
        {
            var flag = r.Flag;
            var row = Row(L10n.Get(r.LabelKey), r.Submenu != null,
                () => Appearance.Settings.TitleBarItems.HasFlag(flag),
                () =>
                {
                    var latest = Appearance.Settings.TitleBarItems;
                    var next = latest.HasFlag(flag) ? latest & ~flag : latest | flag;
                    Appearance.Set(Appearance.Settings with { ConsoleTitleBarMask = (int)next });
                },
                r.Tool, r.Icon);
            if (r.Submenu is { } open)
            {
                // The row is the submenu's anchor: ShowAligned places it to the row's right.
                row.Tag = SubmenuTag;
                row.Click += (sender, args) => OnSubmenuRow(row, () => open(row, args));
            }
            panel.Children.Add(row);
        }
        panel.Children.Add(Row(L10n.Get("Console_LowContrastBar"), false,
            () => Appearance.Settings.ConsoleLowContrastBar,
            () => Appearance.Set(Appearance.Settings with { ConsoleLowContrastBar = !Appearance.Settings.ConsoleLowContrastBar }),
            null, null));
        // Placeholder: theme and text colours, resolution and zoom presets (not designed yet).
        var personalize = Row(L10n.Get("Console_Personalize"), false, null, null, null, null);
        personalize.IsEnabled = false;
        panel.Children.Add(personalize);

        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = CreateCompactFlyoutPresenterStyle(theme),
            Content = ConsoleMenuSurface.Wrap(panel, theme)
        };
        // Tool states (mute, mic, theme, availability) follow the title bar while the menu is open.
        var refresh = DispatcherQueue.CreateTimer();
        refresh.Interval = TimeSpan.FromMilliseconds(250);
        refresh.Tick += (_, _) => { foreach (var sync in syncs) sync(); };
        flyout.Opened += (_, _) => refresh.Start();
        flyout.Closed += (_, _) =>
        {
            refresh.Stop();
            if (titleBarMenu == flyout) titleBarMenu = null;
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

    // One click on a row switches submenus: an open submenu of another row closes and this row's opens
    // right after; a click on the row whose submenu is open (or was just light-dismissed by this very
    // press) only closes it.
    private void OnSubmenuRow(FrameworkElement row, Action open)
    {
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
