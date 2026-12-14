using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Soft glow drawn behind icon strokes or text: one composition DropShadow per source element, masked
// by the element's own alpha mask, hosted on an empty element that sits behind the sources.
internal sealed class ConsoleGlowLayer
{
    private const float BlurRadius = 7f;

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
        var shadow = compositor.CreateDropShadow();
        shadow.Mask = mask;
        shadow.BlurRadius = BlurRadius;
        shadow.Offset = Vector3.Zero;
        shadow.Color = color;
        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;
        root.Children.InsertAtTop(sprite);
        items.Add((source, sprite, shadow));
        source.SizeChanged += (_, _) => Place();
        Place();
    }

    // opacity 0 hides the glow; the change is animated over durationMs.
    internal void Set(Color glowColor, float opacity, int durationMs)
    {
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
        animation.InsertKeyFrame(1f, opacity);
        animation.Duration = TimeSpan.FromMilliseconds(durationMs);
        root.StartAnimation("Opacity", animation);
    }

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
