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

    internal void ShowTitleBarMenu(Windows.Foundation.Point at)
    {
        titleBarMenu?.Hide();
        var theme = Root.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var textBrush = ConsoleBrush("ConsoleMenuText", theme);
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var panel = new StackPanel { Spacing = MenuRowSpacing, RequestedTheme = theme, MinWidth = 110 - 2 * MenuContentInset };

        // Columns: [caret 12] label | free | [icon 16] | 8 + check 16; the caret marks the dropdown items.
        (ConsoleTitleBarItems Flag, string LabelKey, bool Caret, ConsoleIconKind Icon)[] rows =
        [
            (ConsoleTitleBarItems.VmName, "Console_TitleItem_VmName", true, ConsoleIconKind.None),
            (ConsoleTitleBarItems.Power, "Console_FsItem_Power", true, ConsoleIconKind.Power),
            (ConsoleTitleBarItems.Resolution, "Console_FsItem_Resolution", true, ConsoleIconKind.None),
            (ConsoleTitleBarItems.Zoom, "Console_FsItem_Zoom", true, ConsoleIconKind.None),
            (ConsoleTitleBarItems.SessionMode, "Console_FsItem_SessionMode", true, ConsoleIconKind.None),
            (ConsoleTitleBarItems.Audio, "Console_FsItem_Audio", false, ConsoleIconKind.Speaker),
            (ConsoleTitleBarItems.Mic, "Console_FsItem_Mic", false, ConsoleIconKind.Mic),
            (ConsoleTitleBarItems.Sas, "Console_Sas", false, ConsoleIconKind.Keyboard),
            (ConsoleTitleBarItems.Screenshot, "Console_FsItem_Screenshot", false, ConsoleIconKind.Screenshot),
            (ConsoleTitleBarItems.Fps, "Console_Fps", false, ConsoleIconKind.None),
            (ConsoleTitleBarItems.Theme, "Console_TitleItem_Theme", false, theme == ElementTheme.Light ? ConsoleIconKind.Sun : ConsoleIconKind.Moon),
        ];
        double labelColumn = rows.Select(r => TextWidth(L10n.Get(r.LabelKey), MenuFontSize))
            .Append(TextWidth(L10n.Get("Console_LowContrastBar"), MenuFontSize))
            .Append(TextWidth(L10n.Get("Console_Personalize"), MenuFontSize)).Max();
        const double CaretColumn = 12;

        Button Row(string label, bool caret, ConsoleIconKind icon, Func<bool>? isChecked, Action? toggle)
        {
            var table = new Grid();
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CaretColumn) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelColumn) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16 + MenuIconSize) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8 + MenuIconSize) });
            if (caret)
                table.Children.Add(new ConsoleStrokeIcon { Kind = ConsoleIconKind.CaretRight, IconSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var text = new TextBlock { Text = label, FontSize = MenuFontSize, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            table.Children.Add(text);
            if (icon != ConsoleIconKind.None)
            {
                var glyph = new ConsoleStrokeIcon { Kind = icon, IconSize = MenuIconSize, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(glyph, 3);
                table.Children.Add(glyph);
            }
            var check = new ConsoleStrokeIcon { Kind = ConsoleIconKind.Check, IconSize = MenuIconSize, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center, Visibility = ShowWhen(isChecked?.Invoke() == true) };
            Grid.SetColumn(check, 4);
            table.Children.Add(check);
            var button = new Button
            {
                Content = table,
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(MenuItemPadding, 0, MenuItemPadding, 0),
                Foreground = textBrush,
                IsEnabled = toggle != null,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            UseToolHover(button, theme);
            // A check toggles in one click and the menu stays open.
            if (toggle != null) button.Click += (_, _) => { toggle(); check.Visibility = ShowWhen(isChecked?.Invoke() == true); };
            return button;
        }

        foreach (var row in rows)
        {
            var flag = row.Flag;
            panel.Children.Add(Row(L10n.Get(row.LabelKey), row.Caret, row.Icon,
                () => Appearance.Settings.TitleBarItems.HasFlag(flag),
                () =>
                {
                    var latest = Appearance.Settings.TitleBarItems;
                    var next = latest.HasFlag(flag) ? latest & ~flag : latest | flag;
                    Appearance.Set(Appearance.Settings with { ConsoleTitleBarMask = (int)next });
                }));
        }
        panel.Children.Add(Row(L10n.Get("Console_LowContrastBar"), false, ConsoleIconKind.None,
            () => Appearance.Settings.ConsoleLowContrastBar,
            () => Appearance.Set(Appearance.Settings with { ConsoleLowContrastBar = !Appearance.Settings.ConsoleLowContrastBar })));
        // Placeholder: theme and text colours, resolution and zoom presets (not designed yet).
        panel.Children.Add(Row(L10n.Get("Console_Personalize"), false, ConsoleIconKind.None, null, null));

        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = CreateCompactFlyoutPresenterStyle(theme),
            Content = ConsoleMenuSurface.Wrap(panel, theme)
        };
        flyout.Closed += (_, _) => { if (titleBarMenu == flyout) titleBarMenu = null; };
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

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X, Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ScreenToClient(nint hWnd, ref PointStruct point);
}
