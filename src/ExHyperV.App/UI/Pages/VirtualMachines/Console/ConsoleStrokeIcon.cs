using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Shape = Microsoft.UI.Xaml.Shapes.Shape;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

/// <summary>
/// Stroke-based vector icon drawn from <see cref="ConsoleIconPaths"/> (Figma 16x16 viewbox).
/// Geometry is scaled with a transform rather than a Viewbox, so the line width stays at
/// <see cref="StrokeWidth"/> at any <see cref="IconSize"/>. Colour follows the inherited Foreground.
/// </summary>
internal sealed partial class ConsoleStrokeIcon : UserControl
{
    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(ConsoleStrokeIcon),
        new PropertyMetadata(16.0, (d, _) => ((ConsoleStrokeIcon)d).Rebuild()));

    public static readonly DependencyProperty StrokeWidthProperty = DependencyProperty.Register(
        nameof(StrokeWidth), typeof(double), typeof(ConsoleStrokeIcon),
        new PropertyMetadata(1.0, (d, _) => ((ConsoleStrokeIcon)d).ApplyThickness()));

    private readonly Canvas canvas = new() { IsHitTestVisible = false };
    // Empty first child of the canvas: the glow is hosted here so it renders behind the strokes.
    private readonly Canvas glowHost = new() { IsHitTestVisible = false };
    private ConsoleGlowLayer? glow;
    private (Windows.UI.Color Color, float Opacity, (float, float) Radii) glowState;
    private readonly List<(Path Path, bool Filled)> paths = [];
    private ConsoleIconKind kind;
    private DependencyObject? brushSource;

    public ConsoleStrokeIcon()
    {
        IsTabStop = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Content = canvas;
        Loaded += (_, _) => AttachBrushSource();
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => AttachBrushSource());
        Rebuild();
    }

    // Plain CLR property: a managed enum boxed through an object-typed DependencyProperty does not
    // round-trip reliably across the WinRT boundary, so the value is kept here and rebuilt on change.
    public ConsoleIconKind Kind
    {
        get => kind;
        set
        {
            if (kind == value) return;
            kind = value;
            Rebuild();
        }
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public double StrokeWidth
    {
        get => (double)GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    private Windows.UI.Color? tint;

    // A fixed colour for this icon; null follows the Foreground around it again.
    internal Windows.UI.Color? Tint
    {
        get => tint;
        set
        {
            if (tint == value) return;
            tint = value;
            foreach (var (path, filled) in paths) BindBrush(path, filled);
        }
    }

    private void Rebuild()
    {
        double size = IconSize > 0 ? IconSize : 16;
        canvas.Width = canvas.Height = size;
        canvas.Children.Clear();
        paths.Clear();
        glowHost.Width = glowHost.Height = size;
        canvas.Children.Add(glowHost);
        glow?.Clear();
        double scale = size / 16.0;
        foreach (var part in ConsoleIconPaths.Get(Kind))
        {
            // A Geometry instance can only belong to one Path, so parse a fresh one every time.
            var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), part.Data);
            // Only attach a transform when actually scaling: an identity ScaleTransform on the
            // geometry left 16px icons undrawn in testing.
            if (Math.Abs(scale - 1.0) > 0.0001)
                geometry.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
            var path = new Path
            {
                // Sized to the icon box so the glow's alpha mask lines up with the canvas origin.
                Width = size,
                Height = size,
                Data = geometry,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            paths.Add((path, part.Filled));
            BindBrush(path, part.Filled);
            canvas.Children.Add(path);
            glow?.Add(path, path.GetAlphaMask());
        }
        ApplyThickness();
    }

    // Soft glow behind the strokes (ConsoleGlowButton); opacity 0 hides it.
    internal void SetGlow(Windows.UI.Color color, float opacity, int durationMs, (float Outer, float Inner) radii)
    {
        if (glow == null)
        {
            if (opacity <= 0) return;
            glow = new ConsoleGlowLayer(glowHost);
            foreach (var (path, _) in paths) glow.Add(path, path.GetAlphaMask());
        }
        if (glowState == (color, opacity, radii)) return;
        glowState = (color, opacity, radii);
        glow.Set(color, opacity, durationMs, radii);
    }

    // WinUI raises no change notification (callback or binding) when an inherited Foreground changes,
    // so an icon inside a Button would keep the brush it had when built, e.g. the disabled grey after the
    // button is enabled again. The Button's ContentPresenter gets its Foreground set directly by the
    // visual states, so bind to that instead, unless this icon has its own Foreground.
    private void AttachBrushSource()
    {
        DependencyObject? source = null;
        if (ReadLocalValue(ForegroundProperty) == DependencyProperty.UnsetValue)
        {
            for (var node = VisualTreeHelper.GetParent(this); node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is ContentPresenter presenter) { source = presenter; break; }
                if (node is Control control && control.ReadLocalValue(ForegroundProperty) != DependencyProperty.UnsetValue)
                {
                    source = control; break;
                }
            }
        }
        brushSource = source;
        foreach (var (path, filled) in paths) BindBrush(path, filled);
    }

    private void BindBrush(Path path, bool filled)
    {
        var target = filled ? Shape.FillProperty : Shape.StrokeProperty;
        var other = filled ? Shape.StrokeProperty : Shape.FillProperty;
        path.ClearValue(other);
        if (tint is { } color)
        {
            path.SetValue(target, new SolidColorBrush(color));
            return;
        }
        path.SetBinding(target, new Binding
        {
            Source = brushSource ?? this,
            // Control and ContentPresenter both name the property "Foreground".
            Path = new PropertyPath("Foreground")
        });
    }

    private void ApplyThickness()
    {
        foreach (var (path, filled) in paths)
            path.StrokeThickness = filled ? 0 : Kind is ConsoleIconKind.Pause or ConsoleIconKind.WindowMinimize ? StrokeWidth * 1.2 : StrokeWidth; // Figma draws these at 1.2
    }
}
