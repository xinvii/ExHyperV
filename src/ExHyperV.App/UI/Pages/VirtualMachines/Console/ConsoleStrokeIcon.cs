using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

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
        new PropertyMetadata(1.0, (d, _) => ((ConsoleStrokeIcon)d).ApplyBrushes()));

    private readonly Canvas canvas = new() { IsHitTestVisible = false };
    private readonly List<(Path Path, bool Filled)> paths = [];
    private ConsoleIconKind kind;

    public ConsoleStrokeIcon()
    {
        IsTabStop = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Content = canvas;
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => ApplyBrushes());
        Loaded += (_, _) => ApplyBrushes();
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

    private void Rebuild()
    {
        double size = IconSize > 0 ? IconSize : 16;
        canvas.Width = canvas.Height = size;
        canvas.Children.Clear();
        paths.Clear();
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
                Data = geometry,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            paths.Add((path, part.Filled));
            canvas.Children.Add(path);
        }
        ApplyBrushes();
    }

    private void ApplyBrushes()
    {
        var brush = Foreground;
        foreach (var (path, filled) in paths)
        {
            if (filled)
            {
                path.Fill = brush;
                path.Stroke = null;
                path.StrokeThickness = 0;
            }
            else
            {
                path.Fill = null;
                path.Stroke = brush;
                path.StrokeThickness = StrokeWidth;
            }
        }
    }
}
