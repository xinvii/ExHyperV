using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Shared.Appearance;

internal static unsafe partial class NativeTheme
{
    private const uint LoadLibrarySearchSystem32 = 0x00000800;

    internal enum PreferredAppMode
    {
        Default = 0,
        AllowDark = 1,
        ForceDark = 2,
        ForceLight = 3
    }

    private static readonly Lock Gate = new();
    private static bool resolved;
    private static delegate* unmanaged[Stdcall]<void> refreshImmersiveColorPolicyState;
    private static delegate* unmanaged[Stdcall]<nint, int, int> allowDarkModeForWindow;
    private static delegate* unmanaged[Stdcall]<int, int> setPreferredAppMode;
    private static delegate* unmanaged[Stdcall]<void> flushMenuThemes;

    internal static (PreferredAppMode Mode, bool AllowDarkWindow) ResolvePreferredAppMode(
        int themeValue,
        bool highContrast,
        bool systemDark)
    {
        if (highContrast) return (PreferredAppMode.Default, false);
        bool dark = themeValue switch
        {
            2 => true,
            1 => false,
            _ => systemDark
        };
        return (dark ? PreferredAppMode.ForceDark : PreferredAppMode.ForceLight, dark);
    }

    internal static void SyncResolved(nint window, int themeValue, bool highContrast, bool systemDark)
    {
        if (!EnsureEntryPoints()) return;
        var (mode, allowDark) = ResolvePreferredAppMode(themeValue, highContrast, systemDark);
        lock (Gate)
        {
            if (setPreferredAppMode != null) setPreferredAppMode((int)mode);
            if (window != 0 && allowDarkModeForWindow != null) allowDarkModeForWindow(window, allowDark ? 1 : 0);
            if (refreshImmersiveColorPolicyState != null) refreshImmersiveColorPolicyState();
            if (flushMenuThemes != null) flushMenuThemes();
        }
    }

    // Per-window only: leaves the process-wide preferred app mode alone, so one window can differ from
    // the rest of the app (used by a console window whose theme was toggled on its own).
    internal static void SyncWindow(nint window, bool dark, bool highContrast)
    {
        if (window == 0) return;
        bool allowDark = dark && !highContrast;
        if (EnsureEntryPoints())
        {
            lock (Gate)
            {
                if (allowDarkModeForWindow != null) allowDarkModeForWindow(window, allowDark ? 1 : 0);
            }
        }
        int value = allowDark ? 1 : 0;
        _ = DwmSetWindowAttribute(window, DwmwaUseImmersiveDarkMode, &value, sizeof(int));
    }

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const uint DwmwaColorDefault = 0xFFFFFFFF;

    // 1px window border drawn by DWM (Windows 11). Null restores the system colour.
    internal static void SetBorderColor(nint window, Windows.UI.Color? color)
    {
        // DWMWA_BORDER_COLOR exists from Windows 11 (build 22000); failures are ignored.
        if (window == 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        uint value = color is { } c ? (uint)(c.R | (c.G << 8) | (c.B << 16)) : DwmwaColorDefault;
        _ = DwmSetWindowAttribute(window, DwmwaBorderColor, &value, sizeof(uint));
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, void* value, int size);

    private static bool EnsureEntryPoints()
    {
        if (Volatile.Read(ref resolved)) return setPreferredAppMode != null || allowDarkModeForWindow != null;
        lock (Gate)
        {
            if (resolved) return setPreferredAppMode != null || allowDarkModeForWindow != null;
            nint module = LoadLibraryExW("uxtheme.dll", 0, LoadLibrarySearchSystem32);
            if (module != 0)
            {
                refreshImmersiveColorPolicyState = (delegate* unmanaged[Stdcall]<void>)GetProcAddress(module, 104);
                allowDarkModeForWindow = (delegate* unmanaged[Stdcall]<nint, int, int>)GetProcAddress(module, 133);
                setPreferredAppMode = (delegate* unmanaged[Stdcall]<int, int>)GetProcAddress(module, 135);
                flushMenuThemes = (delegate* unmanaged[Stdcall]<void>)GetProcAddress(module, 136);
            }
            Volatile.Write(ref resolved, true);
            return setPreferredAppMode != null || allowDarkModeForWindow != null;
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryExW(string lpLibFileName, nint hFile, uint dwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetProcAddress(nint hModule, nint lpProcName);
}
