using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Glow drawn behind icon strokes or text (Figma IconButton · Video Glow): two composition DropShadows per
// source element, offset 0 at full opacity, a soft outer one and a tight inner edge (radii per theme, see Radii),
// masked by the element's own alpha mask and hosted on an empty element that sits behind the sources.
internal sealed class ConsoleGlowLayer
{
    // Figma drop-shadow radius maps 1:1 to DropShadow.BlurRadius. Dark r6 + r2; light r2 + r1 at 60%.
    internal static readonly (float Outer, float Inner) DarkRadii = (6f, 2f);
    internal static readonly (float Outer, float Inner) LightRadii = (2f, 1f);
    internal const float LightOpacity = 0.6f;
    private (float Outer, float Inner) radii = DarkRadii;

    private readonly FrameworkElement host;
    private readonly Compositor compositor;
    private readonly ContainerVisual root;
    private readonly List<(FrameworkElement Source, SpriteVisual Sprite, DropShadow Shadow)> items = [];
    private Color color = Color.FromArgb(255, 255, 255, 255);

    internal ConsoleGlowLayer(FrameworkElement host)
    {
        this.host = host;
        compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        root = compositor.CreateContainerVisual();
        root.Opacity = 0;
        ElementCompositionPreview.SetElementChildVisual(host, root);
        host.SizeChanged += (_, _) => Place();
    }

    internal void Clear()
    {
        root.Children.RemoveAll();
        items.Clear();
    }

    internal void Add(FrameworkElement source, CompositionBrush mask)
    {
        foreach (float blur in new[] { radii.Outer, radii.Inner })
        {
            var shadow = compositor.CreateDropShadow();
            shadow.Mask = mask;
            shadow.BlurRadius = blur;
            shadow.Offset = Vector3.Zero;
            shadow.Opacity = 1f;
            shadow.Color = color;
            var sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = shadow;
            root.Children.InsertAtTop(sprite);
            items.Add((source, sprite, shadow));
        }
        source.SizeChanged += (_, _) => Place();
        Place();
    }

    // opacity 0 hides the glow; the change is animated over durationMs.
    internal void Set(Color glowColor, float opacity, int durationMs, (float Outer, float Inner) glowRadii)
    {
        if (glowRadii != radii)
        {
            radii = glowRadii;
            // Items are added in (outer, inner) pairs.
            for (int i = 0; i < items.Count; i++) items[i].Shadow.BlurRadius = i % 2 == 0 ? radii.Outer : radii.Inner;
        }
        if (glowColor != color)
        {
            color = glowColor;
            foreach (var item in items) item.Shadow.Color = color;
        }
        if (durationMs <= 0)
        {
            root.StopAnimation("Opacity");
            root.Opacity = opacity;
            return;
        }
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1f, opacity, EaseOut(compositor));
        animation.Duration = TimeSpan.FromMilliseconds(durationMs);
        root.StartAnimation("Opacity", animation);
    }

    // CSS "ease-out": cubic-bezier(0, 0, 0.58, 1).
    internal static CompositionEasingFunction EaseOut(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(Vector2.Zero, new Vector2(0.58f, 1f));

    private void Place()
    {
        foreach (var (source, sprite, _) in items)
        {
            sprite.Size = new Vector2((float)source.ActualWidth, (float)source.ActualHeight);
            try
            {
                var origin = source.TransformToVisual(host).TransformPoint(default);
                sprite.Offset = new Vector3((float)origin.X, (float)origin.Y, 0);
            }
            catch (ArgumentException)
            {
                // Not in the same tree yet; placed again on the next size change.
            }
        }
    }
}
