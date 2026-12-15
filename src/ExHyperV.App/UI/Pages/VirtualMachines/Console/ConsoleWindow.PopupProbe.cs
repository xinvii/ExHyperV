using System.Runtime.InteropServices;
using System.Text;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Where windowed popups (menus opened with ShouldConstrainToRootBounds = false) really are on screen:
// their HWNDs on the UI thread and the console window's client origin, in physical pixels.
public sealed partial class ConsoleWindow
{
    [StructLayout(LayoutKind.Sequential)] private struct ProbePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct ProbeRect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumProbeProc(nint hwnd, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumThreadWindows(uint threadId, EnumProbeProc proc, nint lParam);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int ProbeClassName(nint hwnd, StringBuilder name, int max);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true, EntryPoint = "GetWindowRect")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ProbeWindowRect(nint hwnd, out ProbeRect rect);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true, EntryPoint = "ClientToScreen")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ProbeClientToScreen(nint hwnd, ref ProbePoint pt);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true, EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ProbeIsVisible(nint hwnd);

    // Visible top-level windows of this UI thread other than the console window itself.
    private List<(string Class, int Left, int Top, int Right, int Bottom)> ProbePopupWindows()
    {
        var found = new List<(string, int, int, int, int)>();
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            if (hwnd != windowHwnd && ProbeIsVisible(hwnd) && ProbeWindowRect(hwnd, out var r))
            {
                var name = new StringBuilder(256);
                ProbeClassName(hwnd, name, name.Capacity);
                found.Add((name.ToString(), r.Left, r.Top, r.Right, r.Bottom));
            }
            return true;
        }, 0);
        return found;
    }

    private (int X, int Y) ProbeClientOrigin()
    {
        var pt = new ProbePoint();
        ProbeClientToScreen(windowHwnd, ref pt);
        return (pt.X, pt.Y);
    }
}
