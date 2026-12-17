using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Console menu card with the Figma shadow (offset 0,8, blur 16, spread 0; black 26% dark / 14% light)
// in place of the system flyout shadow. The card sits inside a transparent margin so the popup has room
// for the shadow; ShadowMargin is subtracted when the menu is positioned.
internal static class ConsoleMenuSurface
{
    // Blur 16 reaches 16 past the card; with the 8 px drop that is 8 above, 16 at the sides, 24 below.
    internal static readonly Thickness ShadowMargin = new(16, 8, 16, 24);
    internal const string SurfaceName = "ConsoleMenuSurface";
    // Low-contrast UI (appearance setting, kept current by the console windows): menus at 70%.
    internal static bool LowContrast { get; set; }

    internal static FrameworkElement Wrap(UIElement content, ElementTheme theme)
    {
        var background = ConsoleWindow.ConsoleBrush("ConsoleFlyoutBackground", theme);
        var surface = new Border
        {
            Name = SurfaceName,
            Background = background,
            BorderBrush = ConsoleWindow.ConsoleBrush("ConsoleFlyoutBorder", theme),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            Child = content
        };
        // Shadow source: the card's rounded shape, hidden under the card itself.
        var shape = new Rectangle { RadiusX = 8, RadiusY = 8, Fill = background, IsHitTestVisible = false };
        var host = new Grid { IsHitTestVisible = false };
        // Low-contrast UI: console menus at 70% too.
        var root = new Grid
        {
            Margin = ShadowMargin,
            RequestedTheme = theme,
            Opacity = LowContrast ? ConsoleWindow.LowContrastOpacity : 1
        };
        root.Children.Add(host);
        root.Children.Add(shape);
        root.Children.Add(surface);

        SpriteVisual? sprite = null;
        DropShadow? shadow = null;
        void Sync()
        {
            if (shadow == null || sprite == null) return;
            shadow.Color = root.ActualTheme == ElementTheme.Light
                ? Color.FromArgb(0x24, 0, 0, 0)
                : Color.FromArgb(0x42, 0, 0, 0);
            sprite.Size = new Vector2((float)shape.ActualWidth, (float)shape.ActualHeight);
        }
        root.Loaded += (_, _) =>
        {
            if (sprite != null) return;
            var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
            shadow = compositor.CreateDropShadow();
            shadow.BlurRadius = 16;
            shadow.Offset = new Vector3(0, 8, 0);
            shadow.Mask = shape.GetAlphaMask();
            sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = shadow;
            ElementCompositionPreview.SetElementChildVisual(host, sprite);
            Sync();
        };
        shape.SizeChanged += (_, _) => Sync();
        root.ActualThemeChanged += (_, _) => Sync();
        return root;
    }
}
