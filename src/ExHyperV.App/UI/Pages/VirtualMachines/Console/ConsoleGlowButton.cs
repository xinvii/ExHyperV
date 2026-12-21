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

// Title-bar tool button (Figma 2.0/Tool button), used with the GlowTool style:
//   foreground  ConsoleChromeForeground (#1B1B1B light, #FFFFFF dark) in every enabled state;
//               ConsoleChromeForegroundDisabled (38%) when disabled or while its window is inactive,
//               as the system caption buttons beside it
//   readout     ConsoleChromeForegroundReadout (72%) for a button that only shows a state and cannot be
//               used there (SetReadout)
//   hover       ConsoleToolHover fill (6%)
//   pressed     ConsoleToolPressed fill (6%), content at 80%, and the button scaled around its centre
//               so that it loses as much width as a 32-wide icon button at 90% (3.2): scale = 1 - 3.2 / width
//   active      (toggles, open menus) shown only through the icon or text, no fill
// Hover in/out and release ease out over 120 ms; press eases out over 80 ms.
internal sealed class ConsoleGlowButton
{
    private const double PressedWidthLoss = 3.2, PressedContentOpacity = 0.8;
    private const int HoverMs = 120, PressMs = 80;

    private static readonly ConditionalWeakTable<Button, ConsoleGlowButton> Attached = new();

    private readonly Button button;
    private readonly Func<string, ElementTheme, Brush> brush;
    private readonly Visual visual;
    private float scale = 1f;
    private bool hovered, pressed, active, windowInactive, readout, windowButton, windowClose;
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
        Update(0);
    }

    internal static void Attach(Func<string, ElementTheme, Brush> brush, params Button[] buttons)
    {
        foreach (var button in buttons)
            if (!Attached.TryGetValue(button, out _)) Attached.Add(button, new ConsoleGlowButton(button, brush));
    }

    // The window's own close / maximise / minimise buttons act as the system ones: no press scale, and close
    // is red with a white glyph while hovered or pressed.
    internal static void SetWindowButton(Button button, bool close = false)
    {
        if (!Attached.TryGetValue(button, out var glow)) return;
        glow.windowButton = true;
        glow.windowClose = close;
        glow.Update(0);
    }

    // Pointer state of a button in a non-client region (the maximise button), which gets no XAML pointer events.
    internal static void SetPointerState(Button button, bool hover, bool press)
    {
        if (!Attached.TryGetValue(button, out var glow) || (glow.hovered == hover && glow.pressed == press)) return;
        glow.hovered = hover;
        glow.pressed = press;
        glow.Update(HoverMs);
    }

    private static readonly SolidColorBrush CloseHover = new(Color.FromArgb(255, 0xE8, 0x11, 0x23));
    private static readonly SolidColorBrush ClosePressed = new(Color.FromArgb(0xE6, 0xE8, 0x11, 0x23));
    private static readonly SolidColorBrush CloseGlyph = new(Color.FromArgb(255, 255, 255, 255));

    internal static bool IsAttached(Button button) => Attached.TryGetValue(button, out _);

    // Toggle state for buttons that have one (aspect lock, FPS, pin), and dropdowns while their menu is open.
    internal static void SetActive(Button button, bool value)
    {
        if (!Attached.TryGetValue(button, out var glow) || glow.active == value) return;
        glow.active = value;
        if (!value && glow.hovered) glow.hoverSuppressed = true;
        glow.Update(HoverMs);
    }

    // The window's activation: an inactive window shows its tools at the disabled colour, as Windows
    // dims the caption buttons.
    internal static void SetWindowActive(Button button, bool value)
    {
        if (!Attached.TryGetValue(button, out var glow) || glow.windowInactive == !value) return;
        glow.windowInactive = !value;
        glow.Update(0);
    }

    // A button that only shows a state and cannot be used here (disabled) reads at 72%, not the 38% of
    // an unavailable one.
    internal static void SetReadout(Button button, bool value)
    {
        if (!Attached.TryGetValue(button, out var glow) || glow.readout == value) return;
        glow.readout = value;
        glow.Update(0);
    }

    // Debug UI snapshots only: show a pointer state that a screenshot cannot produce.
    internal static void ForceState(Button button, bool hover, bool press)
    {
        if (!Attached.TryGetValue(button, out var glow)) return;
        glow.hovered = hover;
        glow.pressed = press;
        glow.Update(0);
    }

    private static readonly SolidColorBrush Transparent = new(Color.FromArgb(0, 0, 0, 0));

    private void Update(int durationMs)
    {
        var theme = button.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        bool enabled = button.IsEnabled;
        bool hover = hovered && !hoverSuppressed;
        button.Foreground = brush(windowInactive ? "ConsoleChromeForegroundDisabled"
            : !enabled ? (readout ? "ConsoleChromeForegroundReadout" : "ConsoleChromeForegroundDisabled")
            : "ConsoleChromeForeground", theme);

        // Hover and pressed are background fills; switch-on and open-menu states show only through icon
        // or text. Transparent rather than null at rest, so the whole button stays hit-testable.
        button.Background = !enabled ? Transparent
            : pressed ? brush("ConsoleToolPressed", theme)
            : hover ? brush("ConsoleToolHover", theme)
            : Transparent;
        if (windowClose && enabled && (pressed || hover))
        {
            button.Background = pressed ? ClosePressed : CloseHover;
            button.Foreground = CloseGlyph;
        }

        bool down = enabled && pressed && !windowButton;
        if (button.Content is UIElement content) content.Opacity = down ? PressedContentOpacity : 1;
        double width = button.ActualWidth;
        SetScale(down && width > PressedWidthLoss ? (float)(1 - PressedWidthLoss / width) : 1f, durationMs);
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
