using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Subclasses the console HWND to tell the user's own window sizing from the app's: a drag of the
// window edge (WM_ENTERSIZEMOVE .. WM_EXITSIZEMOVE that changed the size) and the maximise / restore
// commands (WM_SYSCOMMAND: caption button, title-bar double-click, Win+arrow keys). The app's own
// AppWindow resizes and presenter changes send neither, so they never report.
// It also hands a right-click on the title bar's caption (drag) area to the window, which shows its own
// menu there instead of the Windows system menu (Alt+Space still opens that).
internal enum ConsoleUserResize { EdgeDrag, Maximize, RestoreFromMaximized }

internal sealed unsafe partial class ConsoleUserResizeWatch : IDisposable
{
    private const nuint SubclassId = 0x45584857; // "EXHW"
    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;
    private const uint WmSysCommand = 0x0112;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmDpiChanged = 0x02E0, WmSettingChange = 0x001A;
    private const uint WmNcRButtonDown = 0x00A4, WmNcRButtonUp = 0x00A5;
    private const uint WmNcHitTest = 0x0084, WmNcLButtonDown = 0x00A1, WmNcLButtonUp = 0x00A2, WmNcLButtonDblClk = 0x00A3;
    private const nuint HtCaption = 2, HtMaxButton = 9;
    private const nuint ScMaximize = 0xF030, ScRestore = 0xF120;

    private readonly nint hwnd;
    private readonly Action<ConsoleUserResize> onUserResize;
    private readonly GCHandle selfHandle;
    private bool subclassed, disposed;
    // Screen point (physical px) of a right-click on the caption; returns true when the window showed its menu.
    internal Func<int, int, bool>? CaptionRightClick { get; set; }
    // 窗口按钮放左侧: whether a screen point is on the window's own maximise button. It answers as the system's
    // (HTMAXBUTTON), so Windows shows the snap layouts there; its left button down / up go to the window.
    internal Func<int, int, bool>? IsOverMaximizeButton { get; set; }
    internal Action<bool>? MaximizeButtonPointer { get; set; }
    // The window moved to another scale, or a Windows setting (such as smaller taskbar buttons) changed.
    internal Action? IconSizeChanged { get; set; }
    private (int Width, int Height) sizeAtEnter;

    internal static void SendMaximizeCommand(nint hwnd, bool maximize) =>
        SendMessage(hwnd, WmSysCommand, maximize ? ScMaximize : ScRestore, 0);

    private bool OnMaximizeButton(nint lParam) =>
        IsOverMaximizeButton?.Invoke((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF)) == true;

    internal ConsoleUserResizeWatch(nint hwnd, Action<ConsoleUserResize> onUserResize)
    {
        this.hwnd = hwnd;
        this.onUserResize = onUserResize;
        selfHandle = GCHandle.Alloc(this);
        if (hwnd != 0)
            subclassed = SetWindowSubclass(hwnd, &SubclassProc, SubclassId, unchecked((nuint)GCHandle.ToIntPtr(selfHandle)));
    }

    // True while the window is snapped (arranged) by the shell. IsWindowArranged is missing on older
    // Windows 10 builds, where this always reports false.
    private static readonly delegate* unmanaged[Stdcall]<nint, int> isWindowArranged = LoadIsWindowArranged();

    private static delegate* unmanaged[Stdcall]<nint, int> LoadIsWindowArranged()
    {
        try
        {
            if (NativeLibrary.TryLoad("user32.dll", typeof(ConsoleUserResizeWatch).Assembly, DllImportSearchPath.System32, out nint user32) &&
                NativeLibrary.TryGetExport(user32, "IsWindowArranged", out nint export))
                return (delegate* unmanaged[Stdcall]<nint, int>)export;
        }
        catch { }
        return null;
    }

    internal static bool IsArranged(nint hwnd)
    {
        if (hwnd == 0 || isWindowArranged == null) return false;
        try { return isWindowArranged(hwnd) != 0; }
        catch { return false; }
    }

    private (int Width, int Height) WindowSize() =>
        GetWindowRect(hwnd, out var r) ? (r.Right - r.Left, r.Bottom - r.Top) : default;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        try
        {
            if (dwRefData != 0 && GCHandle.FromIntPtr((nint)dwRefData).Target is ConsoleUserResizeWatch host && !host.disposed)
            {
                switch (msg)
                {
                    case WmEnterSizeMove:
                        host.sizeAtEnter = host.WindowSize();
                        break;
                    case WmExitSizeMove:
                    {
                        nint result = DefSubclassProc(hwnd, msg, wParam, lParam);
                        // A move keeps the size: only a resize counts.
                        if (host.sizeAtEnter != default && host.WindowSize() != host.sizeAtEnter) host.onUserResize(ConsoleUserResize.EdgeDrag);
                        host.sizeAtEnter = default;
                        return result;
                    }
                    case WmSysCommand:
                    {
                        nuint command = wParam & 0xFFF0;
                        // Restore counts only from maximised; restoring a minimised window keeps its size.
                        if (command == ScMaximize) host.onUserResize(ConsoleUserResize.Maximize);
                        else if (command == ScRestore && IsZoomed(hwnd)) host.onUserResize(ConsoleUserResize.RestoreFromMaximized);
                        break;
                    }
                    case WmNcHitTest when host.OnMaximizeButton(lParam):
                        return (nint)HtMaxButton;
                    // Handled here, not by DefWindowProc, which would track (and draw) a classic button.
                    case WmNcLButtonDown or WmNcLButtonDblClk or WmNcLButtonUp when wParam == HtMaxButton && host.OnMaximizeButton(lParam):
                        host.MaximizeButtonPointer?.Invoke(msg != WmNcLButtonUp);
                        return 0;
                    case WmNcRButtonDown when wParam == HtCaption && host.CaptionRightClick != null:
                        return 0;
                    case WmNcRButtonUp when wParam == HtCaption && host.CaptionRightClick is { } onRightClick:
                        if (onRightClick((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF))) return 0;
                        break;
                    case WmDpiChanged or WmSettingChange:
                        host.IconSizeChanged?.Invoke();
                        break;
                    case WmNcDestroy:
                        host.Dispose();
                        break;
                }
            }
        }
        catch { }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (subclassed) RemoveWindowSubclass(hwnd, &SubclassProc, SubclassId);
        subclassed = false;
        if (selfHandle.IsAllocated) selfHandle.Free();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hWnd, out NativeRect rect);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass,
        nuint dwRefData);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);
}
