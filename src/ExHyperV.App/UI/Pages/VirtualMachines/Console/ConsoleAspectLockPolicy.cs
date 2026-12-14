namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Window frame around the guest viewport while the aspect lock is on, all in physical pixels.
// ChromeWidth / ChromeHeight are the non-client borders plus (for the height) the 32 DIP title strip.
internal readonly record struct ConsoleAspectGeometry(
    double Ratio, int ChromeWidth, int ChromeHeight, int MinWidth, int MinHeight, int MaxWidth, int MaxHeight);

internal readonly record struct ConsoleWindowRect(int Left, int Top, int Right, int Bottom)
{
    internal int Width => Right - Left;
    internal int Height => Bottom - Top;
}

// Pure WM_SIZING correction so the viewport keeps the guest picture's aspect ratio while an edge or
// corner is dragged. The edge opposite the dragged one stays put.
internal static class ConsoleAspectLockPolicy
{
    // WMSZ_* values carried in WM_SIZING's wParam.
    internal const int Left = 1, Right = 2, Top = 3, TopLeft = 4, TopRight = 5, Bottom = 6, BottomLeft = 7, BottomRight = 8;

    internal static ConsoleWindowRect Adjust(ConsoleWindowRect rect, int edge, ConsoleAspectGeometry g)
    {
        if (!(g.Ratio > 0) || double.IsInfinity(g.Ratio) || edge is < Left or > BottomRight) return rect;

        int viewW = Math.Max(1, rect.Width - g.ChromeWidth);
        int viewH = Math.Max(1, rect.Height - g.ChromeHeight);
        bool widthDrives = edge switch
        {
            Left or Right => true,
            Top or Bottom => false,
            // Corners follow whichever dimension asks for the larger viewport, so the window tracks the cursor.
            _ => viewW / g.Ratio >= viewH
        };
        if (widthDrives) viewH = (int)Math.Round(viewW / g.Ratio);
        else viewW = (int)Math.Round(viewH * g.Ratio);

        (viewW, viewH) = Clamp(viewW, viewH, g);

        int outerW = viewW + g.ChromeWidth;
        int outerH = viewH + g.ChromeHeight;
        bool movesLeft = edge is Left or TopLeft or BottomLeft;
        // A top-edge drag adjusts the top; side drags grow downwards; corners move their own vertical edge.
        bool movesTop = edge is Top or TopLeft or TopRight;
        int left = movesLeft ? rect.Right - outerW : rect.Left;
        int top = movesTop ? rect.Bottom - outerH : rect.Top;
        return new ConsoleWindowRect(left, top, left + outerW, top + outerH);
    }

    private static (int W, int H) Clamp(int viewW, int viewH, ConsoleAspectGeometry g)
    {
        double ratio = g.Ratio;
        int minViewW = Math.Max(1, g.MinWidth - g.ChromeWidth);
        int minViewH = Math.Max(1, g.MinHeight - g.ChromeHeight);
        if (viewW < minViewW) { viewW = minViewW; viewH = (int)Math.Round(viewW / ratio); }
        if (viewH < minViewH) { viewH = minViewH; viewW = (int)Math.Round(viewH * ratio); }
        // The work area wins over the minimum size when the two cannot both hold.
        if (g.MaxWidth > 0)
        {
            int maxViewW = Math.Max(1, g.MaxWidth - g.ChromeWidth);
            if (viewW > maxViewW) { viewW = maxViewW; viewH = (int)Math.Round(viewW / ratio); }
        }
        if (g.MaxHeight > 0)
        {
            int maxViewH = Math.Max(1, g.MaxHeight - g.ChromeHeight);
            if (viewH > maxViewH) { viewH = maxViewH; viewW = (int)Math.Round(viewH * ratio); }
        }
        return (Math.Max(1, viewW), Math.Max(1, viewH));
    }
}
