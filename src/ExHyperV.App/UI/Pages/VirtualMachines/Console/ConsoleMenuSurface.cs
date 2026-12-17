using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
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
    // 个性化 (appearance settings, kept current by the console windows): text / icon and background
    // opacity of every console menu. Open menus follow at once (Apply raises Changed).
    internal static double TextOpacity { get; private set; } = 1;
    internal static double BackgroundOpacity { get; private set; } = 1;
    private static event Action? Changed;

    internal static void Apply(double text, double background)
    {
        if (TextOpacity == text && BackgroundOpacity == background) return;
        TextOpacity = text;
        BackgroundOpacity = background;
        Changed?.Invoke();
    }

    private static SolidColorBrush Copy(string key, ElementTheme theme) =>
        new(((SolidColorBrush)ConsoleWindow.ConsoleBrush(key, theme)).Color);

    internal static FrameworkElement Wrap(UIElement content, ElementTheme theme)
    {
        // Own brushes (the theme's are shared) so the background opacity can change them.
        var background = Copy("ConsoleFlyoutBackground", theme);
        var border = Copy("ConsoleFlyoutBorder", theme);
        var surface = new Border
        {
            Name = SurfaceName,
            // The fill is the shape below (one layer, so the background opacity is exact).
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            Child = content
        };
        // The card's fill and the shadow source: its alpha mask fades the shadow with the background.
        var shape = new Rectangle { RadiusX = 8, RadiusY = 8, Fill = background, IsHitTestVisible = false };
        var host = new Grid { IsHitTestVisible = false };
        var root = new Grid { Margin = ShadowMargin, RequestedTheme = theme };
        void Follow()
        {
            background.Opacity = border.Opacity = BackgroundOpacity;
            content.Opacity = TextOpacity;
        }
        Follow();
        root.Loaded += (_, _) => { Changed -= Follow; Changed += Follow; Follow(); };
        root.Unloaded += (_, _) => Changed -= Follow;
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
        root.Loaded += (_, _) => { Changed -= Sync; Changed += Sync; };
        root.Unloaded += (_, _) => Changed -= Sync;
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
