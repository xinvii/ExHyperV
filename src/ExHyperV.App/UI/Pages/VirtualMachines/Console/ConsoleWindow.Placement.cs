using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Window size and position per VM across app restarts. Saved when the window closes (or switches to
// another VM) in physical screen pixels: the last restored (non-maximised) bounds plus the maximised
// state. Restored when the console window for that VM is created.
public sealed partial class ConsoleWindow
{
    // Bounds restored from the settings: the automatic fit to the guest picture leaves them alone until
    // the user picks a resolution or zoom (which resets the window fit).
    private bool keepRestoredBounds;
    private bool restoredFromSettings;
    private ConsoleWindowRect? restoredBounds;

    private void RestoreSavedBounds()
    {
        var saved = Appearance.Settings.GetVmConsolePreference(vm.Id);
        if (saved.WindowX is not { } x || saved.WindowY is not { } y ||
            saved.WindowWidth is not { } width || saved.WindowHeight is not { } height || width <= 0 || height <= 0)
            return;

        var areas = new List<ConsoleWindowRect>();
        int primaryIndex = 0;
        var primaryId = DisplayArea.Primary?.DisplayId.Value;
        foreach (var display in DisplayArea.FindAll())
        {
            var work = display.WorkArea;
            if (display.DisplayId.Value == primaryId) primaryIndex = areas.Count;
            areas.Add(new ConsoleWindowRect(work.X, work.Y, work.X + work.Width, work.Y + work.Height));
        }

        var rect = new ConsoleWindowRect(x, y, x + width, y + height);
        // Aspect lock on: match the last guest picture's ratio at the saved width.
        if (Appearance.Settings.GetConsoleAspectLocked(vm.Id) && Appearance.Settings.GetConsoleLastDisplaySize(vm.Id) is { } last)
        {
            var outer = AppWindow.Size;
            var client = AppWindow.ClientSize;
            int chromeW = Math.Max(0, outer.Width - client.Width);
            int chromeH = Math.Max(0, outer.Height - client.Height) + (int)Math.Round(TitleBarHeight * HostScaleFactor());
            int lockedHeight = ConsoleWindowPlacement.LockedHeight(width, chromeW, chromeH, (double)last.Width / last.Height, int.MaxValue);
            rect = rect with { Bottom = rect.Top + lockedHeight };
        }
        rect = ConsoleWindowPlacement.Fit(rect, areas, primaryIndex);

        updatingWindowSize = true;
        try
        {
            AppWindow.MoveAndResize(new RectInt32(rect.Left, rect.Top, rect.Width, rect.Height));
        }
        finally
        {
            updatingWindowSize = false;
        }
        lastWindowSize = AppWindow.Size;
        restoredBounds = rect;
        restoredFromSettings = true;
        if (saved.WindowMaximized == true) windowed.Maximize();
    }

    // After BeginMonitoring (which resets the window fit): the restored size counts as the user's.
    private void KeepRestoredBounds()
    {
        if (!restoredFromSettings) return;
        restoredFromSettings = false;
        manualWindowSize = true;
        keepRestoredBounds = true;
    }

    private void TrackRestoredBounds()
    {
        if (closing || fullscreen || !AppWindow.IsVisible || AppWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped ||
            windowed.State != OverlappedPresenterState.Restored)
            return;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        if (size.Width > 0 && size.Height > 0)
            restoredBounds = new ConsoleWindowRect(position.X, position.Y, position.X + size.Width, position.Y + size.Height);
    }

    private void SaveWindowBounds()
    {
        if (closing) return;
        TrackRestoredBounds();
        if (restoredBounds is not { } bounds) return;
        bool maximized = windowed.State == OverlappedPresenterState.Maximized;
        PersistSetting(Appearance.Settings.WithVmConsole(vm.Id, p => p with
        {
            WindowX = bounds.Left,
            WindowY = bounds.Top,
            WindowWidth = bounds.Width,
            WindowHeight = bounds.Height,
            WindowMaximized = maximized
        }));
    }
}
