using System.Globalization;
using ExHyperV.App.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Log only: how the guest picture lands on the physical pixels of the host screen. Nothing here changes
// the display. All sizes are physical pixels; oneToOne means no resampling and a whole-pixel position.
public sealed partial class ConsoleWindow
{
    private DispatcherQueueTimer? pixelLogTimer;
    private string? lastPixelLog;

    // Waits until sizes have settled, so one line describes the final layout.
    private void QueuePixelLog()
    {
        if (closing) return;
        if (pixelLogTimer == null)
        {
            pixelLogTimer = DispatcherQueue.CreateTimer();
            pixelLogTimer.Interval = TimeSpan.FromMilliseconds(500);
            pixelLogTimer.IsRepeating = false;
            pixelLogTimer.Tick += (_, _) => WritePixelLog();
        }
        pixelLogTimer.Stop();
        pixelLogTimer.Start();
    }

    private void WritePixelLog()
    {
        if (closing || liveSize is not { } guest || Root.XamlRoot == null) return;
        try
        {
            double scale = Root.XamlRoot.RasterizationScale;
            FrameworkElement picture = GpuScreen.Visibility == Visibility.Visible ? GpuScreen : Screen;
            var origin = picture.TransformToVisual(Root).TransformPoint(default);
            double drawnW = picture.ActualWidth * scale, drawnH = picture.ActualHeight * scale;
            double x = origin.X * scale, y = origin.Y * scale;
            // The size the swap chain really covers: its buffer times its transform.
            string chain = "none";
            double shownW = drawnW, shownH = drawnH;
            if (gpuRenderer?.OutputGeometry is { Width: > 0, Height: > 0 } output)
            {
                shownW = output.Width * output.ScaleX * GpuScreen.CompositionScaleX;
                shownH = output.Height * output.ScaleY * GpuScreen.CompositionScaleY;
                chain = Text($"{output.Width}x{output.Height}");
            }
            static bool Whole(double value) => Math.Abs(value - Math.Round(value)) < 0.02;
            bool sizeMatches = Math.Abs(shownW - guest.Width) < 0.05 && Math.Abs(shownH - guest.Height) < 0.05;
            bool oneToOne = sizeMatches && Whole(x) && Whole(y);
            var outer = AppWindow.Size;
            var client = AppWindow.ClientSize;
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            string choice = fixedSize is { } preset ? Text($"{preset.Width}x{preset.Height}") : "auto";
            string line = Text($"vmId={vm.Id:D} oneToOne={oneToOne} guest={guest.Width}x{guest.Height}") +
                Text($" shown={shownW:0.###}x{shownH:0.###} ratio={shownW / guest.Width * 100:0.###}%x{shownH / guest.Height * 100:0.###}%") +
                Text($" offset={x:0.###},{y:0.###} viewport={Viewport.ActualWidth * scale:0.###}x{Viewport.ActualHeight * scale:0.###}") +
                Text($" element={drawnW:0.###}x{drawnH:0.###} swapChain={chain} choice={choice} guestScale={appliedGuestScale}") +
                Text($" hostScale={scale:0.####} layoutScale={layoutScale:0.####} compositionScale={GpuScreen.CompositionScaleX:0.####}x{GpuScreen.CompositionScaleY:0.####}") +
                Text($" state={windowed.State} fullscreen={fullscreen} snapped={ConsoleUserResizeWatch.IsArranged(windowHwnd)} manual={manualWindowSize} keepBounds={keepRestoredBounds}") +
                Text($" outer={outer.Width}x{outer.Height} client={client.Width}x{client.Height} work={work.Width}x{work.Height}") +
                Text($" backend={sessionState.ActiveBackend} path={renderPath} quality={Appearance.Settings.GetEnhancedQuality(vm.Id)}");
            if (line == lastPixelLog) return;
            lastPixelLog = line;
            AppDiagnostics.Write("Display", "PixelMapping", line);
        }
        catch (Exception error)
        {
            AppDiagnostics.Failure("Display", "PixelMappingFailed", error);
        }

        static string Text(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
