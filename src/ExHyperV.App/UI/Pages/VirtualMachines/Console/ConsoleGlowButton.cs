using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Five-state icon button (Figma "图标按钮 · 视频交互五态"), used with the GlowTool style: no fills at all.
//   default  muted foreground
//   hover    text foreground + soft glow (white in dark, green in light)
//   pressed  scaled to 90% around the centre, glow weakened
//   active   (toggle buttons only) text foreground with a faint glow
//   disabled dimmer muted foreground, no glow
internal sealed class ConsoleGlowButton
{
    private const float HoverGlow = 0.6f, PressedGlow = 0.3f, ActiveGlow = 0.15f;
    private const int HoverMs = 120, PressMs = 80;

    private static readonly ConditionalWeakTable<Button, ConsoleGlowButton> Attached = new();

    private readonly Button button;
    private readonly Func<string, ElementTheme, Brush> brush;
    private readonly List<ConsoleGlowLayer> textGlows = [];
    private bool hovered, pressed, active;

    private ConsoleGlowButton(Button button, Func<string, ElementTheme, Brush> brush)
    {
        this.button = button;
        this.brush = brush;
        button.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(PressMs) };
        button.SizeChanged += (_, _) => button.CenterPoint = new Vector3((float)button.ActualWidth / 2, (float)button.ActualHeight / 2, 0);
        button.PointerEntered += (_, _) => { hovered = true; Update(HoverMs); };
        button.PointerExited += (_, _) => { hovered = pressed = false; Update(HoverMs); };
        button.PointerCanceled += (_, _) => { hovered = pressed = false; Update(HoverMs); };
        button.PointerCaptureLost += (_, _) => { pressed = false; Update(PressMs); };
        // Button marks pointer presses handled, so listen for handled events too.
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { pressed = true; Update(PressMs); }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => { pressed = false; Update(PressMs); }), true);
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

    // Toggle state for buttons that have one (aspect lock, FPS, pin).
    internal static void SetActive(Button button, bool value)
    {
        if (!Attached.TryGetValue(button, out var glow) || glow.active == value) return;
        glow.active = value;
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

    // Text content gets an empty host behind it so its glow renders underneath the glyphs.
    private void WrapTextContent()
    {
        if (button.Content is not TextBlock text) return;
        button.Content = null;
        var host = new Grid { IsHitTestVisible = false };
        var cell = new Grid();
        cell.Children.Add(host);
        cell.Children.Add(text);
        button.Content = cell;
        var layer = new ConsoleGlowLayer(host);
        layer.Add(text, text.GetAlphaMask());
        textGlows.Add(layer);
    }

    private void Update(int durationMs)
    {
        var theme = button.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        bool enabled = button.IsEnabled;
        bool lit = enabled && (hovered || pressed || active);
        button.Foreground = brush(!enabled ? "ConsoleGlowDisabled" : lit ? "ConsoleGlowText" : "ConsoleGlowMuted", theme);

        float glow = !enabled ? 0 : pressed ? PressedGlow : hovered ? HoverGlow : active ? ActiveGlow : 0;
        var color = brush("ConsoleGlowColor", theme) is SolidColorBrush solid ? solid.Color : Color.FromArgb(255, 255, 255, 255);
        foreach (var icon in Icons(button)) icon.SetGlow(color, glow, durationMs);
        foreach (var layer in textGlows) layer.Set(color, glow, durationMs);

        var scale = enabled && pressed ? 0.9f : 1f;
        button.Scale = new Vector3(scale, scale, 1);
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
