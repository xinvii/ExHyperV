namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Where a console window saved in an earlier run reopens. All rectangles are physical screen pixels.
internal static class ConsoleWindowPlacement
{
    // Height of the strip along the window's top edge that has to stay reachable to drag the window.
    internal const int GripHeight = 32;
    // How much of that strip must lie on a screen for the saved position to count as still visible.
    internal const int MinVisibleGrip = 100;

    // Keeps the saved bounds when their top strip still lies on one of the work areas (then only
    // shrinks and nudges the window into that area); otherwise, for example after a monitor was
    // unplugged or its resolution dropped, centres the window on the primary work area.
    // The size never exceeds the chosen work area.
    internal static ConsoleWindowRect Fit(ConsoleWindowRect saved, IReadOnlyList<ConsoleWindowRect> workAreas, int primaryIndex = 0)
    {
        if (workAreas.Count == 0) return saved;
        int width = Math.Max(1, saved.Width), height = Math.Max(1, saved.Height);
        var grip = new ConsoleWindowRect(saved.Left, saved.Top, saved.Left + width, saved.Top + Math.Min(GripHeight, height));

        int best = -1;
        long bestArea = 0;
        for (int i = 0; i < workAreas.Count; i++)
        {
            long overlap = Overlap(grip, workAreas[i], out int overlapWidth);
            if (overlapWidth >= Math.Min(MinVisibleGrip, width) && overlap > bestArea)
            {
                best = i;
                bestArea = overlap;
            }
        }

        if (best >= 0)
        {
            var area = workAreas[best];
            int w = Math.Min(width, area.Width), h = Math.Min(height, area.Height);
            int left = Math.Clamp(saved.Left, area.Left, area.Right - w);
            int top = Math.Clamp(saved.Top, area.Top, area.Bottom - h);
            return new ConsoleWindowRect(left, top, left + w, top + h);
        }

        var primary = workAreas[Math.Clamp(primaryIndex, 0, workAreas.Count - 1)];
        int cw = Math.Min(width, primary.Width), ch = Math.Min(height, primary.Height);
        int cx = primary.Left + (primary.Width - cw) / 2, cy = primary.Top + (primary.Height - ch) / 2;
        return new ConsoleWindowRect(cx, cy, cx + cw, cy + ch);
    }

    // With the aspect lock on: the window height that gives the viewport (window minus chrome) the
    // picture's ratio at the saved width, kept within maxHeight.
    internal static int LockedHeight(int windowWidth, int chromeWidth, int chromeHeight, double ratio, int maxHeight)
    {
        if (!(ratio > 0) || windowWidth <= chromeWidth) return maxHeight;
        int height = (int)Math.Round((windowWidth - chromeWidth) / ratio) + chromeHeight;
        return Math.Clamp(height, chromeHeight + 1, Math.Max(chromeHeight + 1, maxHeight));
    }

    private static long Overlap(ConsoleWindowRect a, ConsoleWindowRect b, out int width)
    {
        width = Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left));
        int height = Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));
        if (height == 0) width = 0;
        return (long)width * height;
    }
}
