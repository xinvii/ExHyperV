using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Five-state icon button (Figma SubLens/IconButton · Video Glow), used with the GlowTool style: no fills.
//   default  muted foreground (#AAAAAA dark), no glow
//   hover    lit foreground (#EEEEEE dark, #4CC2FF light) + two-layer glow in that same colour (dark r6 + r2, light r3 + r1)
//   pressed  lit foreground, whole button scaled to 90% around the centre (strokes scale too), glow off
//   active   (toggle buttons only) lit foreground + the same glow as hover, also without the pointer;
//            switching it off under the pointer drops the hover look until the pointer re-enters
//   disabled #666666 dark, no glow, no interaction
// Hover in/out and release ease out over 120 ms; press eases out over 80 ms.
internal sealed class ConsoleGlowButton
{
    private const float PressedScale = 0.9f;
    private const int HoverMs = 120, PressMs = 80;

    private static readonly ConditionalWeakTable<Button, ConsoleGlowButton> Attached = new();

    private readonly Button button;
    private readonly Func<string, ElementTheme, Brush> brush;
    private readonly List<ConsoleGlowLayer> textGlows = [];
    private readonly Visual visual;
    private float scale = 1f;
    private bool hovered, pressed, active;
    // Set when a toggle is switched off under the pointer: the hover look stays off until the pointer
    // leaves and enters again, so the click visibly turns the button off.
    private bool hoverSuppressed;

    private ConsoleGlowButton(Button button, Func<string, ElementTheme, Brush> brush)
    {
        this.button = button;
        this.brush = brush;
        // Scaled on the composition visual (not UIElement.Scale) so the press can ease out.
        visual = ElementCompositionPreview.GetElementVisual(button);
        button.SizeChanged += (_, _) => visual.CenterPoint = new Vector3((float)button.ActualWidth / 2, (float)button.ActualHeight / 2, 0);
        button.PointerEntered += (_, _) => { hovered = true; hoverSuppressed = false; Update(HoverMs); };
        button.PointerExited += (_, _) => { hovered = pressed = hoverSuppressed = false; Update(HoverMs); };
        button.PointerCanceled += (_, _) => { hovered = pressed = hoverSuppressed = false; Update(HoverMs); };
        button.PointerCaptureLost += (_, _) => { pressed = false; Update(HoverMs); };
        // Button marks pointer presses handled, so listen for handled events too.
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { pressed = true; Update(PressMs); }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => { pressed = false; Update(HoverMs); }), true);
        button.IsEnabledChanged += (_, _) => { if (!button.IsEnabled) hovered = pressed = false; Update(0); };
        button.ActualThemeChanged += (_, _) => Update(0);
        button.Loaded += (_, _) => Update(0);
        WrapTextContent();
        Update(0);
    }

    internal static void Attach(Func<string, ElementTheme, Brush> brush, params Button[] buttons)
    {
        foreach (var button in buttons)
            if (!Attached.TryGetValue(button, out _)) Attached.Add(button, new ConsoleGlowButton(button, brush));
    }

    internal static bool IsAttached(Button button) => Attached.TryGetValue(button, out _);

    // Toggle state for buttons that have one (aspect lock, FPS, pin), and dropdowns while their menu is open.
    internal static void SetActive(Button button, bool value)
    {
        if (!Attached.TryGetValue(button, out var glow) || glow.active == value) return;
        glow.active = value;
        if (!value && glow.hovered) glow.hoverSuppressed = true;
        glow.Update(HoverMs);
    }

    // Debug UI snapshots only: show a pointer state that a screenshot cannot produce.
    internal static void ForceState(Button button, bool hover, bool press)
    {
        if (!Attached.TryGetValue(button, out var glow)) return;
        glow.hovered = hover;
        glow.pressed = press;
        glow.Update(0);
    }

    // Every text in the content gets an empty host behind it so its glow renders underneath the glyphs:
    // the text moves into a one-cell Grid (host + text) that takes its place and layout slot.
    private void WrapTextContent()
    {
        if (button.Content is TextBlock direct)
        {
            button.Content = null;
            button.Content = WrapText(direct);
            return;
        }
        if (button.Content is not Panel root) return;
        var texts = new List<(Panel Parent, TextBlock Text)>();
        var stack = new Stack<Panel>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var panel = stack.Pop();
            foreach (var child in panel.Children)
            {
                if (child is TextBlock text) texts.Add((panel, text));
                else if (child is Panel inner) stack.Push(inner);
            }
        }
        foreach (var (parent, text) in texts)
        {
            int index = parent.Children.IndexOf(text);
            int column = Grid.GetColumn(text), row = Grid.GetRow(text);
            parent.Children.RemoveAt(index);
            var cell = WrapText(text);
            Grid.SetColumn(cell, column);
            Grid.SetRow(cell, row);
            Grid.SetColumn(text, 0);
            Grid.SetRow(text, 0);
            parent.Children.Insert(index, cell);
        }
    }

    private Grid WrapText(TextBlock text)
    {
        var host = new Grid { IsHitTestVisible = false };
        var cell = new Grid { VerticalAlignment = VerticalAlignment.Center };
        // The alpha mask lays the glyphs out from the left of the text box. A wider box with centred
        // text (fixed Width / MinWidth) would put the glow beside the glyphs, a shifted copy that reads
        // as blur. Move the box size to the cell and let the text hug its glyphs in the middle.
        if (text.TextAlignment is TextAlignment.Center or TextAlignment.Right)
        {
            cell.Width = text.Width;
            cell.MinWidth = text.MinWidth;
            text.Width = double.NaN;
            text.MinWidth = 0;
            text.HorizontalAlignment = text.TextAlignment == TextAlignment.Center ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            text.TextAlignment = TextAlignment.Left;
        }
        cell.Children.Add(host);
        cell.Children.Add(text);
        var layer = new ConsoleGlowLayer(host);
        layer.Add(text, text.GetAlphaMask());
        textGlows.Add(layer);
        return cell;
    }

    private void Update(int durationMs)
    {
        var theme = button.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        bool enabled = button.IsEnabled;
        bool hover = hovered && !hoverSuppressed;
        bool lit = enabled && (hover || pressed || active);
        button.Foreground = brush(!enabled ? "ConsoleGlowDisabled" : lit ? "ConsoleGlowText" : "ConsoleGlowMuted", theme);

        // Only hover glows; switch-on / open-menu states show themselves through their icon or text.
        float glow = enabled && hover && !pressed ? ConsoleGlowLayer.GlowOpacity : 0f;
        // The glow always takes the lit icon colour.
        // Dark theme glows white; light theme glows in the button's own colour.
        var color = theme != ElementTheme.Light || brush("ConsoleGlowText", theme) is not SolidColorBrush solid
            ? Color.FromArgb(255, 255, 255, 255)
            : solid.Color;
        var radii = theme == ElementTheme.Light ? ConsoleGlowLayer.LightRadii : ConsoleGlowLayer.DarkRadii;
        foreach (var icon in Icons(button)) icon.SetGlow(color, glow, durationMs, radii);
        foreach (var layer in textGlows) layer.Set(color, glow, durationMs, radii);

        SetScale(enabled && pressed ? PressedScale : 1f, durationMs);
    }

    private void SetScale(float target, int durationMs)
    {
        if (target == scale) return;
        scale = target;
        var end = new Vector3(target, target, 1);
        if (durationMs <= 0)
        {
            visual.StopAnimation("Scale");
            visual.Scale = end;
            return;
        }
        var compositor = visual.Compositor;
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(1f, end, ConsoleGlowLayer.EaseOut(compositor));
        animation.Duration = TimeSpan.FromMilliseconds(durationMs);
        // Once back at rest, drop the animation and pin Scale to exactly 1 so nothing stays resampled.
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        visual.StartAnimation("Scale", animation);
        batch.End();
        batch.Completed += (_, _) =>
        {
            if (scale != target) return;
            visual.StopAnimation("Scale");
            visual.Scale = end;
        };
    }

    private static IEnumerable<ConsoleStrokeIcon> Icons(DependencyObject root)
    {
        if (root is ContentControl { Content: ConsoleStrokeIcon direct })
        {
            yield return direct;
            yield break;
        }
        if (root is ContentControl { Content: DependencyObject content }) root = content;
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is ConsoleStrokeIcon icon) { yield return icon; continue; }
            if (node is Panel panel) foreach (var child in panel.Children) stack.Push(child);
        }
    }
}
