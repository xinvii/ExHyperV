using ExHyperV.App.UI.Shared;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

/// <summary>Shared 4-column OS icon grid picker flyout reused by VM Dashboard and Add VM Wizard.</summary>
/// <remarks>With allowCustom, imported custom icons ("custom:file") follow the built-in OS types, plus a
/// trailing "Custom…" tile that imports a local image; right-click a custom tile to delete it.</remarks>
internal sealed class OsPickerFlyout
{
    private readonly Func<string, Brush> brush;
    private readonly Func<string?> selectedProvider;
    private readonly Action<string> onPicked;
    private readonly bool allowCustom;
    private readonly Action<string>? onError;
    private readonly Action<string>? onDeleted;
    private readonly Action<string>? onWarning;
    private readonly TextBox searchBox;
    private readonly Grid itemsGrid;

    public OsPickerFlyout(Func<string, Brush> brush, Func<string?> selectedProvider, Action<string> onPicked,
        bool allowCustom = false, Action<string>? onError = null, Action<string>? onDeleted = null, Action<string>? onWarning = null)
    {
        this.brush = brush;
        this.selectedProvider = selectedProvider;
        this.onPicked = onPicked;
        this.allowCustom = allowCustom;
        this.onError = onError;
        this.onDeleted = onDeleted;
        this.onWarning = onWarning;

        searchBox = new TextBox
        {
            PlaceholderText = L10n.Get("Dash_SearchOsPlaceholder"),
            Height = 32,
            FontSize = 12.5
        };
        AutomationProperties.SetName(searchBox, searchBox.PlaceholderText);
        searchBox.TextChanged += (_, _) => Rebuild(searchBox.Text);

        itemsGrid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int i = 0; i < 4; i++)
            itemsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var scroll = new ScrollViewer
        {
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = itemsGrid
        };

        var root = new StackPanel { Spacing = 10, Width = 420 };
        root.Children.Add(searchBox);
        root.Children.Add(scroll);

        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12)));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 460.0));

        Flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = presenterStyle,
            Content = root
        };
        Flyout.Opening += (_, _) =>
        {
            searchBox.Text = "";
            Rebuild("");
        };
        Flyout.Opened += (_, _) => searchBox.Focus(FocusState.Programmatic);
    }

    public Flyout Flyout { get; }

    public void ShowAt(FrameworkElement target) => Flyout.ShowAt(target);

    private void Rebuild(string query)
    {
        itemsGrid.Children.Clear();
        itemsGrid.RowDefinitions.Clear();

        string filter = query.Trim();
        IEnumerable<string> all = allowCustom
            ? OsImageCatalog.SupportedTypes.Concat(CustomOsIcons.List())
            : OsImageCatalog.SupportedTypes;
        var items = string.IsNullOrEmpty(filter)
            ? all.ToList()
            : all.Where(name => OsIconSource.GetDisplayName(name).Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        if (items.Count == 0 && !allowCustom)
        {
            itemsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var empty = new TextBlock
            {
                Text = L10n.Get("Dash_NoMatchingOs"),
                FontSize = 12.5,
                Foreground = brush("TextFillColorSecondaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 20)
            };
            Grid.SetColumnSpan(empty, 4);
            itemsGrid.Children.Add(empty);
            return;
        }

        string selected = selectedProvider() ?? "";
        int tileCount = items.Count + (allowCustom ? 1 : 0);
        int rows = (int)Math.Ceiling(tileCount / 4.0);
        for (int r = 0; r < rows; r++)
            itemsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < items.Count; i++)
        {
            string osName = items[i];
            string label = OsIconSource.GetDisplayName(osName);
            bool isCustom = CustomOsIcons.IsToken(osName);
            bool isSelected = osName.Equals(selected, StringComparison.OrdinalIgnoreCase);

            var content = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var icon = new Image
            {
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            OsIconSource.Show(icon, osName);
            content.Children.Add(icon);
            content.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var button = new Button
            {
                Tag = osName,
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 8, 6, 8),
                CornerRadius = new CornerRadius(6),
                Background = isSelected ? brush("SubtleFillColorSecondaryBrush") : brush("CardBackgroundFillColorSecondaryBrush"),
                BorderBrush = isSelected ? brush("AccentFillColorDefaultBrush") : brush("VmStrokeBrush"),
                BorderThickness = new Thickness(1)
            };
            ToolTipService.SetToolTip(button, label);
            AutomationProperties.SetName(button, label);
            button.Click += OnItemClick;
            if (isCustom) button.ContextFlyout = BuildCustomMenu(osName);

            Grid.SetRow(button, i / 4);
            Grid.SetColumn(button, i % 4);
            itemsGrid.Children.Add(button);
        }

        if (allowCustom)
        {
            var addButton = BuildAddButton();
            Grid.SetRow(addButton, items.Count / 4);
            Grid.SetColumn(addButton, items.Count % 4);
            itemsGrid.Children.Add(addButton);
        }
    }

    private Button BuildAddButton()
    {
        string label = L10n.Get("Dash_CustomOsIconAdd");
        var content = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new FontIcon
        {
            Glyph = "\uE710",
            FontSize = 18,
            Width = 24,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(6, 8, 6, 8),
            CornerRadius = new CornerRadius(6),
            Background = brush("CardBackgroundFillColorSecondaryBrush"),
            BorderBrush = brush("VmStrokeBrush"),
            BorderThickness = new Thickness(1)
        };
        ToolTipService.SetToolTip(button, L10n.Get("Dash_CustomOsIconAddTooltip"));
        AutomationProperties.SetName(button, label);
        button.Click += OnAddCustomClick;
        return button;
    }

    private MenuFlyout BuildCustomMenu(string token)
    {
        var delete = new MenuFlyoutItem
        {
            Text = L10n.Get("Dash_CustomOsIconDelete"),
            Icon = new FontIcon { Glyph = "\uE74D" }
        };
        delete.Click += (_, _) =>
        {
            if (CustomOsIcons.Delete(token) is { } error)
            {
                onError?.Invoke(error);
                return;
            }
            Rebuild(searchBox.Text);
            onDeleted?.Invoke(token);
        };
        var menu = new MenuFlyout();
        menu.Items.Add(delete);
        return menu;
    }

    private async void OnAddCustomClick(object sender, RoutedEventArgs e)
    {
        Flyout.Hide();
        try
        {
            if (await StoragePickers.OpenAsync(CustomOsIcons.PickerExtensions) is not { } path) return;
            var (token, error, warning) = await CustomOsIcons.ImportAsync(path,
                svg => ConsoleAppShortcutService.TryRasterizeSvgToPng(svg, 32, out _));
            if (error != null) onError?.Invoke(error);
            else if (token != null)
            {
                onPicked(token);
                if (warning != null) onWarning?.Invoke(warning);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            onError?.Invoke(L10n.Format("Dash_CustomOsIconImportFailed", exception.Message));
        }
    }

    private void OnItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string osName }) return;
        Flyout.Hide();
        onPicked(osName);
    }
}
