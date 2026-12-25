using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

/// <summary>按窗口当前缩放设置标题栏小图标和任务栏图标，各取 ICO 中大小正好的图层，避免 Windows 再缩放。</summary>
/// <remarks>
/// Windows 11 任务栏显示窗口的 ICON_BIG，按 24 逻辑像素绘制；任务栏设置为始终显示较小的按钮时为 16。
/// AppWindow.SetIcon 给两个图标都用系统大图标的尺寸，任务栏只能缩小显示，因此这里直接设置。
/// 任务栏只在排满时才缩小按钮的情况无法得知，仍按 24 处理。
/// </remarks>
internal sealed partial class ConsoleWindowIcon(nint hwnd) : IDisposable
{
    private const uint WmSetIcon = 0x0080, ImageIcon = 1, LrLoadFromFile = 0x0010;
    private const nuint IconSmall = 0, IconBig = 1;
    private const int SmCxSmIcon = 49;

    private string? path;
    private (int Small, int Taskbar) sizes;
    private nint small, big;

    /// <summary>改用指定的 ICO 文件；无法加载时返回 false，窗口图标不变。</summary>
    internal bool Apply(string icoPath)
    {
        uint dpi = GetDpiForWindow(hwnd);
        if (dpi == 0) return false;
        var target = (GetSystemMetricsForDpi(SmCxSmIcon, dpi), TaskbarIconSize(dpi, ReadAlwaysSmallButtons()));
        if (icoPath == path && target == sizes) return true;

        nint newSmall = LoadImage(0, icoPath, ImageIcon, target.Item1, target.Item1, LrLoadFromFile);
        nint newBig = LoadImage(0, icoPath, ImageIcon, target.Item2, target.Item2, LrLoadFromFile);
        if (newSmall == 0 || newBig == 0)
        {
            Destroy(newSmall, newBig);
            return false;
        }
        SendMessage(hwnd, WmSetIcon, IconSmall, newSmall);
        SendMessage(hwnd, WmSetIcon, IconBig, newBig);
        Destroy(small, big);
        (small, big, path, sizes) = (newSmall, newBig, icoPath, target);
        return true;
    }

    /// <summary>缩放或任务栏设置改变后，按新尺寸重新加载。</summary>
    internal void Refresh()
    {
        if (path != null) Apply(path);
    }

    /// <summary>窗口图标改由 AppWindow.SetIcon 设置后，释放之前的图标。</summary>
    internal void Release()
    {
        Destroy(small, big);
        (small, big, path, sizes) = (0, 0, null, default);
    }

    public void Dispose() => Release();

    internal static int TaskbarIconSize(uint dpi, bool smallButtons) =>
        (int)Math.Round((smallButtons ? 16 : 24) * dpi / 96.0, MidpointRounding.AwayFromZero);

    private static bool ReadAlwaysSmallButtons()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return key?.GetValue("IconSizePreference") is 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static void Destroy(nint first, nint second)
    {
        if (first != 0) DestroyIcon(first);
        if (second != 0) DestroyIcon(second);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImage(nint instance, string name, uint type, int cx, int cy, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}
