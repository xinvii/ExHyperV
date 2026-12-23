using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Title strip aspect lock: while on, mouse resizes keep the guest picture's aspect ratio. The switch is
// remembered per VM in the settings file, as is the last guest resolution shown greyed while the VM is off.
public sealed partial class ConsoleWindow
{
    private bool aspectLocked;
    private ConsoleAspectLock? aspectLock;
    private (Guid Vm, int Width, int Height)? pendingLastDisplaySize;
    private DispatcherQueueTimer? lastDisplaySizeTimer;

    private void OnAspectLock(object sender, RoutedEventArgs args)
    {
        aspectLocked = !aspectLocked;
        PersistSetting(Appearance.Settings.WithVmConsoleAspectLocked(vm.Id, aspectLocked));
        SyncAspectLock();
        Render();
    }

    private void SyncAspectLock()
    {
        if (aspectLocked && !closing)
        {
            if (aspectLock == null && WinRT.Interop.WindowNative.GetWindowHandle(this) is var hwnd and not 0)
                aspectLock = new ConsoleAspectLock(hwnd, AspectGeometry, OnAspectResizeEnded);
        }
        else
        {
            aspectLock?.Dispose();
            aspectLock = null;
        }
    }

    // Null leaves the drag alone: maximised, minimised, fullscreen, or no live picture.
    private ConsoleAspectGeometry? AspectGeometry()
    {
        if (!aspectLocked || closing || fullscreen || windowed.State != OverlappedPresenterState.Restored ||
            view is not (View.Connected or View.WaitingForFrame) || !viewportReady)
            return null;

        double scale = HostScaleFactor();
        double ratio = liveSize is { Width: > 0, Height: > 0 } live
            ? (double)live.Width / live.Height
            : Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0 ? Viewport.ActualWidth / Viewport.ActualHeight : 0;
        if (!(ratio > 0)) return null;

        var outer = AppWindow.Size;
        var client = AppWindow.ClientSize;
        if (outer.Width <= 0 || client.Width <= 0 || outer.Width < client.Width || outer.Height < client.Height)
            return null;
        double titleDip = TitleStrip.ActualHeight > 0 ? TitleStrip.ActualHeight : TitleBarHeight;
        int chromeW = outer.Width - client.Width;
        int chromeH = ConsoleDisplayPolicy.WindowChromeHeight(outer.Height, client.Height, (int)Math.Round(titleDip * scale), ViewportPixelHeight(scale));
        int minW = windowed.PreferredMinimumWidth ?? (int)Math.Ceiling(760 * scale);
        int minH = windowed.PreferredMinimumHeight ?? (int)Math.Ceiling(440 * scale);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        return new ConsoleAspectGeometry(ratio, chromeW, chromeH, minW, minH, work.Width, work.Height);
    }

    // Settles a locked drag once: the window size counts as the user's, and a guest that follows the
    // window gets a single resize request (same aspect ratio) instead of one per WM_SIZING step.
    private void OnAspectResizeEnded(bool adjusted)
    {
        if (!adjusted || closing || fullscreen) return;
        manualWindowSize = true;
        RememberDisplay();
        if (fixedSize == null) ScheduleAutoGuestResize();
    }

    private void QueueLastDisplaySize(int width, int height)
    {
        if (vm.Id == Guid.Empty || width <= 0 || height <= 0) return;
        pendingLastDisplaySize = (vm.Id, width, height);
        if (lastDisplaySizeTimer == null)
        {
            lastDisplaySizeTimer = DispatcherQueue.CreateTimer();
            lastDisplaySizeTimer.Interval = TimeSpan.FromSeconds(2);
            lastDisplaySizeTimer.IsRepeating = false;
            lastDisplaySizeTimer.Tick += (_, _) => FlushLastDisplaySize();
        }
        lastDisplaySizeTimer.Stop();
        lastDisplaySizeTimer.Start();
    }

    private void FlushLastDisplaySize()
    {
        lastDisplaySizeTimer?.Stop();
        if (pendingLastDisplaySize is not { } pending) return;
        pendingLastDisplaySize = null;
        PersistSetting(Appearance.Settings.WithVmConsoleLastDisplaySize(pending.Vm, pending.Width, pending.Height));
    }

    private static void PersistSetting(AppearanceSettings next)
    {
        if (!ReferenceEquals(next, Appearance.Settings)) _ = Appearance.Set(next);
    }
}
