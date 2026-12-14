using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Subclasses the console HWND while the title strip's aspect lock is on: WM_SIZING rectangles are
// corrected by ConsoleAspectLockPolicy so mouse resizes keep the guest picture's aspect ratio.
internal sealed unsafe partial class ConsoleAspectLock : IDisposable
{
    private const nuint SubclassId = 0x45584841; // "EXHA"
    private const uint WmSizing = 0x0214;
    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;
    private const uint WmNcDestroy = 0x0082;

    private readonly nint hwnd;
    private readonly Func<ConsoleAspectGeometry?> geometry;
    private readonly Action<bool> onExitSizeMove;
    private readonly GCHandle selfHandle;
    private bool subclassed, disposed, inSizeMove, adjustedThisLoop;

    internal ConsoleAspectLock(nint hwnd, Func<ConsoleAspectGeometry?> geometry, Action<bool> onExitSizeMove)
    {
        this.hwnd = hwnd;
        this.geometry = geometry;
        this.onExitSizeMove = onExitSizeMove;
        selfHandle = GCHandle.Alloc(this);
        if (hwnd != 0)
            subclassed = SetWindowSubclass(hwnd, &SubclassProc, SubclassId, unchecked((nuint)GCHandle.ToIntPtr(selfHandle)));
    }

    // True between WM_ENTERSIZEMOVE and WM_EXITSIZEMOVE once a sizing rectangle was corrected.
    internal bool IsAdjustingResize => inSizeMove && adjustedThisLoop && !disposed;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        try
        {
            if (dwRefData != 0 && GCHandle.FromIntPtr((nint)dwRefData).Target is ConsoleAspectLock host && !host.disposed)
            {
                switch (msg)
                {
                    case WmEnterSizeMove:
                        host.inSizeMove = true;
                        host.adjustedThisLoop = false;
                        break;
                    case WmSizing when lParam != 0 && host.geometry() is { } g:
                    {
                        var rect = (NativeRect*)lParam;
                        var adjusted = ConsoleAspectLockPolicy.Adjust(
                            new ConsoleWindowRect(rect->Left, rect->Top, rect->Right, rect->Bottom), (int)wParam, g);
                        rect->Left = adjusted.Left;
                        rect->Top = adjusted.Top;
                        rect->Right = adjusted.Right;
                        rect->Bottom = adjusted.Bottom;
                        host.adjustedThisLoop = true;
                        return 1;
                    }
                    case WmExitSizeMove:
                    {
                        bool adjusted = host.adjustedThisLoop;
                        host.inSizeMove = false;
                        host.adjustedThisLoop = false;
                        nint result = DefSubclassProc(hwnd, msg, wParam, lParam);
                        host.onExitSizeMove(adjusted);
                        return result;
                    }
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
    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);
}
