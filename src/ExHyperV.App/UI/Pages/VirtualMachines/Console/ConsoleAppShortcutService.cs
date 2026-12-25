using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ExHyperV.App.UI.Shared;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal readonly record struct ConsoleShortcutLaunchRequest(Guid VmId, string? DisplayName = null);

internal readonly record struct ConsoleTaskbarIdentity(
    string AppUserModelId,
    string? RelaunchCommand,
    string? DisplayName,
    string? IconPath);

/// <summary>
/// Manages per-window Windows Taskbar identity (SHGetPropertyStoreForWindow),
/// lossless PNG-in-ICO export, native ShellLink (.lnk) creation, and --launch-console CLI parsing.
/// </summary>
internal static unsafe class ConsoleAppShortcutService
{
    internal const string HostAppUserModelId = "ExHyperV.Desktop";
    internal const string PortableLauncherEnvVar = "EXHYPERV_PORTABLE_LAUNCHER";
    internal const string LaunchConsoleArg = "--launch-console";
    private const int MaxRelaunchCommandChars = 250;
    private const string VmArg = "--vm";
    private const string NameArg = "--name";

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid IidPersistFile = new("0000010B-0000-0000-C000-000000000046");
    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid IidD2D1DeviceContext5 = new("7836D248-68CC-4DF6-B9E8-DE991BF62EB7");
    private static readonly Guid FmtIdAppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    private static readonly PropertyKey PkeyAppUserModelId = new(FmtIdAppUserModel, 5);
    private static readonly PropertyKey PkeyAppUserModelRelaunchCommand = new(FmtIdAppUserModel, 2);
    private static readonly PropertyKey PkeyAppUserModelRelaunchIconResource = new(FmtIdAppUserModel, 3);
    private static readonly PropertyKey PkeyAppUserModelRelaunchDisplayName = new(FmtIdAppUserModel, 4);

    private const ushort VtEmpty = 0;
    private const ushort VtLpwstr = 31;
    private const uint ClsCtxInprocServer = 1;
    // SVG is rendered once at this size and every ICO layer is area-averaged down from it.
    private const int OsIconRasterSize = 1024;
    // Appended after the ICO images (ignored by icon loaders) to tell current cache files from older styles.
    private const string OsIconStyleTag = "multi-size-v2";

    private static readonly object SvgRasterLock = new();
    private static readonly byte[] OsIconStyleMarker = Encoding.ASCII.GetBytes("ExHyperVStyle\0" + OsIconStyleTag);
    private static readonly Regex SvgOpenTagRegex = new(@"<svg\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex SvgWidthAttrRegex = new(@"\bwidth\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SvgHeightAttrRegex = new(@"\bheight\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SvgViewBoxAttrRegex = new(@"\bviewBox\s*=\s*""[^""]*""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SvgPreserveAspectAttrRegex = new(@"\bpreserveAspectRatio\s*=\s*""[^""]*""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string BuildConsoleAppUserModelId(Guid vmId) =>
        $"ExHyperV.Console.{vmId:N}";

    internal static string BuildConsoleLaunchArguments(Guid vmId, string? displayName = null)
    {
        var sb = new StringBuilder();
        sb.Append(LaunchConsoleArg).Append(' ').Append(VmArg).Append(' ').Append(vmId.ToString("D"));
        AppendNameArgument(sb, displayName);
        return sb.ToString();
    }

    private static void AppendNameArgument(StringBuilder sb, string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return;
        string cleanName = displayName.Replace("\"", "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (cleanName.Length > 0)
            sb.Append(' ').Append(NameArg).Append(" \"").Append(cleanName).Append('"');
    }

    internal static string? ResolveLaunchExecutablePath(string? targetExePath = null) =>
        ResolveLaunchExecutablePath(targetExePath, Environment.GetEnvironmentVariable(PortableLauncherEnvVar), Environment.ProcessPath);

    internal static string? ResolveLaunchExecutablePath(string? targetExePath, string? portableLauncherPath, string? processPath)
    {
        if (!string.IsNullOrWhiteSpace(targetExePath))
            return targetExePath;
        if (IsValidPortableLauncherPath(portableLauncherPath))
            return portableLauncherPath;
        return processPath;
    }

    private static bool IsValidPortableLauncherPath(string? candidate) =>
        !string.IsNullOrWhiteSpace(candidate) &&
        Path.IsPathFullyQualified(candidate) &&
        candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(candidate);

    internal static string? BuildConsoleRelaunchCommand(Guid vmId, string? displayName = null, string? targetExePath = null)
    {
        string? exe = ResolveLaunchExecutablePath(targetExePath);
        if (string.IsNullOrWhiteSpace(exe)) return null;
        string full = $"\"{exe}\" {BuildConsoleLaunchArguments(vmId, displayName)}";
        if (full.Length <= MaxRelaunchCommandChars)
            return full;
        return $"\"{exe}\" {BuildConsoleLaunchArguments(vmId, displayName: null)}";
    }

    internal static bool TryParseConsoleLaunchCommandLine(string commandLine, out ConsoleShortcutLaunchRequest request)
    {
        request = default;
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        var args = SplitCommandLine(commandLine);
        return TryParseConsoleLaunchArguments(args, out request);
    }

    internal static List<string> SplitCommandLine(string commandLine)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;
        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (hasToken) result.Add(current.ToString());
        return result;
    }

    internal static bool TryParseConsoleLaunchArguments(IReadOnlyList<string> args, out ConsoleShortcutLaunchRequest request)
    {
        request = default;
        if (args.Count == 0) return false;
        bool hasFlag = false;
        Guid vmId = Guid.Empty;
        string? name = null;
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, LaunchConsoleArg, StringComparison.OrdinalIgnoreCase))
                hasFlag = true;
            else if (string.Equals(arg, VmArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                Guid.TryParse(args[++i], out vmId);
            else if (string.Equals(arg, NameArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                name = args[++i];
        }
        if (!hasFlag || vmId == Guid.Empty) return false;
        request = new ConsoleShortcutLaunchRequest(vmId, string.IsNullOrWhiteSpace(name) ? null : name.Trim());
        return true;
    }

    internal static ConsoleTaskbarIdentity BuildConsoleIdentity(
        Guid vmId,
        string? vmName,
        string? osIconName,
        string? iconRootDirectory = null,
        string? assetsRootDirectory = null) =>
        new(
            BuildConsoleAppUserModelId(vmId),
            BuildConsoleRelaunchCommand(vmId, vmName),
            string.IsNullOrWhiteSpace(vmName) ? null : vmName.Trim(),
            EnsureOsIconFile(osIconName, iconRootDirectory, assetsRootDirectory));

    internal static string EnsureOsIconFile(
        string? osIconName,
        string? iconRootDirectory = null,
        string? assetsRootDirectory = null)
    {
        string baseDir = string.IsNullOrWhiteSpace(assetsRootDirectory) ? AppContext.BaseDirectory : assetsRootDirectory;
        string normalized;
        string svgPath;
        // Custom icon ("custom:file"): an imported PNG or SVG under %LOCALAPPDATA%\ExHyperV\CustomIcons.
        if (CustomOsIcons.GetPath(osIconName) is { } customPath && File.Exists(customPath))
        {
            normalized = "Custom_" + Path.GetFileNameWithoutExtension(customPath);
            svgPath = customPath;
        }
        else
        {
            normalized = CustomOsIcons.IsToken(osIconName) ? "Windows" : NormalizeOsIconName(osIconName);
            string osDir = Path.Combine(baseDir, "Assets", "OperatingSystems");
            svgPath = Path.Combine(osDir, normalized + ".svg");
            if (!File.Exists(svgPath))
            {
                normalized = "Windows";
                svgPath = Path.Combine(osDir, "Windows.svg");
            }
        }
        if (!File.Exists(svgPath))
            return ResolveFallbackAppIconFile(baseDir);

        string iconDir = ResolveOsIconRootDirectory(iconRootDirectory);
        string legacyCachePath = Path.Combine(iconDir, normalized + ".ico");
        try
        {
            var svgInfo = new FileInfo(svgPath);
            if (TryFindCurrentCachedOsIcon(iconDir, normalized, svgInfo.LastWriteTimeUtc, out string existingPath))
                return existingPath;

            if (TryBuildOsIconIco(svgPath, out byte[] icoBytes))
            {
                Directory.CreateDirectory(iconDir);
                string contentHash = ComputeShortContentHash(icoBytes);
                string versionedPath = Path.Combine(iconDir, $"{normalized}.{contentHash}.ico");
                WriteFileAtomicIfChanged(versionedPath, icoBytes);
                RefreshStaleVersionedIcons(iconDir, normalized + ".*.ico", versionedPath, icoBytes);
                if (File.Exists(legacyCachePath))
                {
                    try { WriteFileAtomicIfChanged(legacyCachePath, icoBytes); } catch { }
                }
                return versionedPath;
            }
        }
        catch
        {
            if (TryFindAnyVersionedIcon(iconDir, normalized + ".*.ico", out string fallbackVersioned))
                return fallbackVersioned;
            if (File.Exists(legacyCachePath)) return legacyCachePath;
        }
        return ResolveFallbackAppIconFile(baseDir);
    }

    internal static string ResolveFallbackAppIconFile(string? assetsRootDirectory = null) =>
        ResolveFallbackAppIconFile(assetsRootDirectory, Environment.GetEnvironmentVariable(PortableLauncherEnvVar), Environment.ProcessPath);

    internal static string ResolveFallbackAppIconFile(string? assetsRootDirectory, string? portableLauncherPath, string? processPath)
    {
        // Portable runs unpack into a transient admin-only directory under Program Files that
        // Explorer cannot read and that is deleted on exit. Use the persistent portable launcher
        // executable itself (which embeds AppIcon.ico at icon index 0) as the fallback icon.
        if (string.IsNullOrWhiteSpace(assetsRootDirectory) && IsValidPortableLauncherPath(portableLauncherPath))
            return portableLauncherPath!;
        string baseDir = string.IsNullOrWhiteSpace(assetsRootDirectory) ? AppContext.BaseDirectory : assetsRootDirectory;
        string appIcon = Path.Combine(baseDir, "Assets", "AppIcon.ico");
        if (File.Exists(appIcon)) return appIcon;
        return IsValidPortableLauncherPath(portableLauncherPath) ? portableLauncherPath! : (processPath ?? "");
    }

    /// <summary>
    /// Builds the multi-size taskbar / shortcut icon from a built-in or imported SVG, or from an imported PNG.
    /// Layers of an imported ICO (kept next to its PNG) are used as they are; only missing sizes are generated.
    /// </summary>
    private static bool TryBuildOsIconIco(string imagePath, out byte[] ico)
    {
        ico = [];
        if (imagePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            byte[] png = File.ReadAllBytes(imagePath);
            if (IconImaging.TryDecodePng(png, out byte[] pixels, out int width, out int height) && width == height)
            {
                string layersPath = CustomOsIcons.GetIcoLayersPath(imagePath);
                var layers = File.Exists(layersPath) ? IconImaging.ReadIcoLayers(File.ReadAllBytes(layersPath)) : null;
                ico = IconImaging.BuildIco(pixels, width, layers);
            }
            else if (!TryBuildIcoFromPng(png, out ico)) return false;
        }
        else
        {
            if (!TryRasterizeSvgToRgba(imagePath, OsIconRasterSize, out byte[] pixels)) return false;
            ico = IconImaging.BuildIco(pixels, OsIconRasterSize);
        }
        ico = [.. ico, .. OsIconStyleMarker];
        return true;
    }

    internal static bool TryBuildIcoFromPng(byte[] png, out byte[] ico)
    {
        ico = [];
        if (png.Length < 33 ||
            BinaryPrimitives.ReadUInt64BigEndian(png) != 0x89504E470D0A1A0A ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            return false;
        uint w = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        uint h = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (w is 0 or > 256 || h is 0 or > 256) return false;

        ico = new byte[22 + png.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(2, 2), 1); // ICON
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(4, 2), 1); // 1 image
        ico[6] = w >= 256 ? (byte)0 : (byte)w;
        ico[7] = h >= 256 ? (byte)0 : (byte)h;
        ico[8] = 0;
        ico[9] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(10, 2), 1);  // planes
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(12, 2), 32); // bpp
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(14, 4), png.Length);
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(18, 4), 22);
        Buffer.BlockCopy(png, 0, ico, 22, png.Length);
        return true;
    }

    internal static Task ShowShortcutErrorAsync(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return Task.CompletedTask;
        return Task.Run(() => MessageBoxW(0, message, "ExHyperV", 0x00000030u | 0x00010000u)); // MB_ICONWARNING | MB_SETFOREGROUND
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint hwnd, string text, string caption, uint type);

    internal static void InitializeHostProcessAppUserModelId()
    {
        try { _ = SetCurrentProcessExplicitAppUserModelID(HostAppUserModelId); }
        catch { }
    }

    internal static void ApplyHostWindowTaskbarIdentity(nint hwnd)
    {
        if (hwnd == 0) return;
        string? exe = ResolveLaunchExecutablePath();
        string fallbackIcon = ResolveFallbackAppIconFile();
        string? iconPath = !string.IsNullOrWhiteSpace(fallbackIcon) ? fallbackIcon : exe;
        ApplyWindowTaskbarIdentity(hwnd, new ConsoleTaskbarIdentity(
            HostAppUserModelId,
            string.IsNullOrWhiteSpace(exe) ? null : $"\"{exe}\"",
            "ExHyperV",
            iconPath));
    }

    internal static void ApplyWindowTaskbarIdentity(nint hwnd, ConsoleTaskbarIdentity identity)
    {
        if (hwnd == 0 || string.IsNullOrWhiteSpace(identity.AppUserModelId)) return;
        Guid iid = IidPropertyStore;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out nint store) != 0 || store == 0) return;
        try
        {
            SetStoreString(store, PkeyAppUserModelId, identity.AppUserModelId);
            if (!string.IsNullOrWhiteSpace(identity.RelaunchCommand))
                SetStoreString(store, PkeyAppUserModelRelaunchCommand, identity.RelaunchCommand);
            if (!string.IsNullOrWhiteSpace(identity.DisplayName))
                SetStoreString(store, PkeyAppUserModelRelaunchDisplayName, identity.DisplayName);
            if (!string.IsNullOrWhiteSpace(identity.IconPath))
            {
                string iconResource = identity.IconPath.Contains(',') ? identity.IconPath : $"{identity.IconPath},0";
                SetStoreString(store, PkeyAppUserModelRelaunchIconResource, iconResource);
            }
            CommitStore(store);
        }
        finally
        {
            Marshal.Release(store);
        }
    }

    internal static void ClearWindowTaskbarIdentity(nint hwnd)
    {
        if (hwnd == 0) return;
        Guid iid = IidPropertyStore;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out nint store) != 0 || store == 0) return;
        try
        {
            ClearStoreValue(store, PkeyAppUserModelId);
            ClearStoreValue(store, PkeyAppUserModelRelaunchCommand);
            ClearStoreValue(store, PkeyAppUserModelRelaunchDisplayName);
            ClearStoreValue(store, PkeyAppUserModelRelaunchIconResource);
            CommitStore(store);
        }
        finally
        {
            Marshal.Release(store);
        }
    }

    internal static string BuildDefaultConsoleShortcutName(string vmName) =>
        SanitizeFileName(vmName, fallback: "VM");

    internal static string CreateConsoleDesktopShortcut(Guid vmId, string vmName, string? osIconName)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string path = Path.Combine(desktop, BuildDefaultConsoleShortcutName(vmName) + ".lnk");
        return CreateConsoleShortcut(path, vmId, vmName, osIconName);
    }

    internal static Task<string?> PickShortcutSavePathAsync(nint ownerHwnd, string defaultAppName, string filterLabel)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                string initialDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string fileName = SanitizeFileName(defaultAppName) + ".lnk";
                char[] buf = new char[1024];
                fileName.AsSpan(0, Math.Min(fileName.Length, buf.Length - 1)).CopyTo(buf);
                nint fileBuf = Marshal.AllocHGlobal(buf.Length * sizeof(char));
                try
                {
                    Marshal.Copy(buf, 0, fileBuf, buf.Length);
                    var ofn = new OpenFileNameW
                    {
                        StructSize = Marshal.SizeOf<OpenFileNameW>(),
                        HwndOwner = ownerHwnd,
                        Filter = $"{filterLabel} (*.lnk)\0*.lnk\0\0",
                        File = fileBuf,
                        MaxFile = buf.Length,
                        InitialDir = initialDir,
                        DefExt = "lnk",
                        Flags = 0x00000002u | 0x00000800u | 0x00000008u // OVERWRITEPROMPT | PATHMUSTEXIST | NOCHANGEDIR
                    };
                    bool ok = GetSaveFileNameW(ref ofn);
                    tcs.TrySetResult(ok ? Marshal.PtrToStringUni(fileBuf) : null);
                }
                finally
                {
                    Marshal.FreeHGlobal(fileBuf);
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "ExHyperV.ShortcutSaveDialog"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    internal static string CreateConsoleShortcut(
        string shortcutPath,
        Guid vmId,
        string vmName,
        string? osIconName,
        string? iconRootDirectory = null,
        string? assetsRootDirectory = null,
        string? targetExePath = null)
    {
        string targetExe = ResolveLaunchExecutablePath(targetExePath)
            ?? throw new InvalidOperationException("Cannot resolve executable path.");
        string iconPath = EnsureOsIconFile(osIconName, iconRootDirectory, assetsRootDirectory);
        string arguments = BuildConsoleLaunchArguments(vmId, vmName);
        string aumid = BuildConsoleAppUserModelId(vmId);
        string description = string.IsNullOrWhiteSpace(vmName) ? vmId.ToString("D") : vmName.Trim();
        return WriteShellLink(shortcutPath, targetExe, arguments, description, iconPath, aumid);
    }

    private static string WriteShellLink(
        string shortcutPath,
        string targetExe,
        string arguments,
        string description,
        string iconPath,
        string aumid)
    {
        string? dir = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        Guid clsid = ClsidShellLink;
        Guid iidLink = IidShellLinkW;
        int hr = CoCreateInstance(ref clsid, 0, ClsCtxInprocServer, ref iidLink, out nint linkPtr);
        if (hr < 0 || linkPtr == 0) Marshal.ThrowExceptionForHR(hr);
        nint persistPtr = 0;
        nint storePtr = 0;
        try
        {
            nint* vtbl = *(nint**)linkPtr;
            fixed (char* pTarget = targetExe)
            fixed (char* pArgs = arguments)
            fixed (char* pDesc = description)
            fixed (char* pWorkDir = Path.GetDirectoryName(targetExe) ?? "")
            fixed (char* pIcon = iconPath)
            {
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[20])(linkPtr, pTarget));
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[11])(linkPtr, pArgs));
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[7])(linkPtr, pDesc));
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[9])(linkPtr, pWorkDir));
                if (!string.IsNullOrWhiteSpace(iconPath))
                    CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int, int>)vtbl[17])(linkPtr, pIcon, 0));
            }

            Guid iidStore = IidPropertyStore;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtbl[0])(linkPtr, &iidStore, &storePtr) == 0 && storePtr != 0)
            {
                SetStoreString(storePtr, PkeyAppUserModelId, aumid);
                CommitStore(storePtr);
            }

            Guid iidPersist = IidPersistFile;
            CheckHr(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtbl[0])(linkPtr, &iidPersist, &persistPtr));
            nint* persistVtbl = *(nint**)persistPtr;
            fixed (char* pPath = shortcutPath)
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int, int>)persistVtbl[6])(persistPtr, pPath, 1));
            return shortcutPath;
        }
        finally
        {
            if (storePtr != 0) Marshal.Release(storePtr);
            if (persistPtr != 0) Marshal.Release(persistPtr);
            Marshal.Release(linkPtr);
        }
    }

    internal static string SanitizeFileName(string name, string fallback = "App")
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string cleaned = sb.ToString().Trim(' ', '.');
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static string NormalizeOsIconName(string? osIconName)
    {
        if (string.IsNullOrWhiteSpace(osIconName)) return "Windows";
        string cleaned = SanitizeFileName(osIconName, fallback: "Windows");
        return cleaned.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? cleaned[..^4] : cleaned;
    }

    private static string ResolveOsIconRootDirectory(string? iconRootDirectory = null) =>
        string.IsNullOrWhiteSpace(iconRootDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "OsIcons")
            : iconRootDirectory;

    private static string ComputeShortContentHash(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data).AsSpan(0, 4));

    private static void WriteFileAtomicIfChanged(string path, byte[] bytes)
    {
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            if (info.Length == bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                return;
        }
        string tempPath = path + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    // Shortcuts keep the .ico path they were created with, so older files get the new image instead of being deleted.
    private static void RefreshStaleVersionedIcons(string dir, string searchPattern, string currentPath, byte[] icoBytes)
    {
        try
        {
            foreach (string candidate in Directory.GetFiles(dir, searchPattern))
            {
                if (string.Equals(candidate, currentPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { WriteFileAtomicIfChanged(candidate, icoBytes); } catch { }
            }
        }
        catch { }
    }

    private static bool TryFindCurrentCachedOsIcon(string dir, string normalizedOs, DateTime svgLastWriteUtc, out string path)
    {
        path = "";
        if (!Directory.Exists(dir)) return false;
        try
        {
            foreach (string candidate in Directory.GetFiles(dir, normalizedOs + ".*.ico"))
            {
                var info = new FileInfo(candidate);
                if (info.Length > 22 &&
                    info.LastWriteTimeUtc >= svgLastWriteUtc &&
                    IsCurrentVersionedIcon(candidate))
                {
                    path = candidate;
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static bool TryFindAnyVersionedIcon(string dir, string searchPattern, out string path)
    {
        path = "";
        if (!Directory.Exists(dir)) return false;
        try
        {
            string? best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string candidate in Directory.GetFiles(dir, searchPattern))
            {
                var info = new FileInfo(candidate);
                if (info.Length <= 22) continue;
                if (info.LastWriteTimeUtc >= bestTime)
                {
                    best = candidate;
                    bestTime = info.LastWriteTimeUtc;
                }
            }
            path = best ?? "";
            return path.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    // The name must match the content: refreshed older files hold the same image, but Explorer may still cache their old one.
    private static bool IsCurrentVersionedIcon(string icoPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(icoPath);
            return bytes.AsSpan().EndsWith(OsIconStyleMarker) &&
                icoPath.EndsWith("." + ComputeShortContentHash(bytes) + ".ico", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryRasterizeSvgToPng(string svgPath, int size, out byte[] png)
    {
        png = [];
        if (!TryRasterizeSvgToRgba(svgPath, size, out byte[] rgba)) return false;
        png = IconImaging.EncodePng(rgba, size, size);
        return true;
    }

    private static bool TryRasterizeSvgToRgba(string svgPath, int size, out byte[] rgba)
    {
        rgba = [];
        if (size is <= 0 or > OsIconRasterSize || !File.Exists(svgPath)) return false;

        string svgText = File.ReadAllText(svgPath, Encoding.UTF8);
        string normalizedSvg = NormalizeSvgViewport(svgText, size);
        byte[] svgBytes = Encoding.UTF8.GetBytes(normalizedSvg);
        if (svgBytes.Length == 0) return false;

        lock (SvgRasterLock)
        {
            nint d3dDevice = 0;
            nint d3dContext = 0;
            nint dxgiDevice = 0;
            nint d2dDevice = 0;
            nint d2dContext = 0;
            nint dc5 = 0;
            nint targetBitmap = 0;
            nint stagingBitmap = 0;
            nint stream = 0;
            nint svgDoc = 0;
            try
            {
                const uint D3dDriverTypeWarp = 5;
                const uint D3d11CreateDeviceBgraSupport = 0x20;
                const uint D3d11SdkVersion = 7;
                int hr = D3D11CreateDevice(
                    0, D3dDriverTypeWarp, 0, D3d11CreateDeviceBgraSupport,
                    0, 0, D3d11SdkVersion, out d3dDevice, out _, out d3dContext);
                if (hr < 0 || d3dDevice == 0) return false;

                Guid iidDxgi = IidDxgiDevice;
                nint* d3dVtbl = *(nint**)d3dDevice;
                hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)d3dVtbl[0])(d3dDevice, &iidDxgi, &dxgiDevice);
                if (hr < 0 || dxgiDevice == 0) return false;

                var creationProps = new D2D1CreationProperties
                {
                    ThreadingMode = 0, // D2D1_THREADING_MODE_SINGLE_THREADED
                    DebugLevel = 0,    // D2D1_DEBUG_LEVEL_NONE
                    Options = 0        // D2D1_DEVICE_CONTEXT_OPTIONS_NONE
                };
                hr = D2D1CreateDevice(dxgiDevice, ref creationProps, out d2dDevice);
                if (hr < 0 || d2dDevice == 0) return false;

                nint* devVtbl = *(nint**)d2dDevice;
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)devVtbl[4])(d2dDevice, 0, &d2dContext);
                if (hr < 0 || d2dContext == 0) return false;

                Guid iidDc5 = IidD2D1DeviceContext5;
                nint* ctxVtbl = *(nint**)d2dContext;
                hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)ctxVtbl[0])(d2dContext, &iidDc5, &dc5);
                if (hr < 0 || dc5 == 0) return false;

                var pixelFormat = new D2D1PixelFormat
                {
                    Format = 87,    // DXGI_FORMAT_B8G8R8A8_UNORM
                    AlphaMode = 1   // D2D1_ALPHA_MODE_PREMULTIPLIED
                };
                var targetProps = new D2D1BitmapProperties1
                {
                    PixelFormat = pixelFormat,
                    DpiX = 96f,
                    DpiY = 96f,
                    BitmapOptions = 0x00000001u, // D2D1_BITMAP_OPTIONS_TARGET
                    ColorContext = 0
                };
                var stagingProps = new D2D1BitmapProperties1
                {
                    PixelFormat = pixelFormat,
                    DpiX = 96f,
                    DpiY = 96f,
                    BitmapOptions = 0x00000002u | 0x00000004u, // CANNOT_DRAW | CPU_READ
                    ColorContext = 0
                };

                nint* dc5Vtbl = *(nint**)dc5;
                var bitmapSize = new D2D1SizeU { Width = (uint)size, Height = (uint)size };
                hr = ((delegate* unmanaged[Stdcall]<nint, D2D1SizeU, nint, uint, D2D1BitmapProperties1*, nint*, int>)dc5Vtbl[57])(
                    dc5, bitmapSize, 0, 0, &targetProps, &targetBitmap);
                if (hr < 0 || targetBitmap == 0) return false;

                hr = ((delegate* unmanaged[Stdcall]<nint, D2D1SizeU, nint, uint, D2D1BitmapProperties1*, nint*, int>)dc5Vtbl[57])(
                    dc5, bitmapSize, 0, 0, &stagingProps, &stagingBitmap);
                if (hr < 0 || stagingBitmap == 0) return false;

                fixed (byte* pSvg = svgBytes)
                    stream = SHCreateMemStream(pSvg, (uint)svgBytes.Length);
                if (stream == 0) return false;

                var viewport = new D2D1SizeF { Width = size, Height = size };
                hr = ((delegate* unmanaged[Stdcall]<nint, nint, D2D1SizeF, nint*, int>)dc5Vtbl[115])(
                    dc5, stream, viewport, &svgDoc);
                if (hr < 0 || svgDoc == 0) return false;

                ((delegate* unmanaged[Stdcall]<nint, nint, void>)dc5Vtbl[74])(dc5, targetBitmap); // SetTarget
                ((delegate* unmanaged[Stdcall]<nint, void>)dc5Vtbl[48])(dc5); // BeginDraw
                var clearColor = new D2D1ColorF();
                ((delegate* unmanaged[Stdcall]<nint, D2D1ColorF*, void>)dc5Vtbl[47])(dc5, &clearColor); // Clear

                ((delegate* unmanaged[Stdcall]<nint, nint, void>)dc5Vtbl[116])(dc5, svgDoc); // DrawSvgDocument

                ulong tag1 = 0, tag2 = 0;
                hr = ((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)dc5Vtbl[49])(dc5, &tag1, &tag2); // EndDraw
                ((delegate* unmanaged[Stdcall]<nint, nint, void>)dc5Vtbl[74])(dc5, 0); // Clear target
                if (hr < 0) return false;

                nint* stagingVtbl = *(nint**)stagingBitmap;
                hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int>)stagingVtbl[8])(stagingBitmap, 0, targetBitmap, 0); // CopyFromBitmap
                if (hr < 0) return false;

                D2D1MappedRect mapped = default;
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, D2D1MappedRect*, int>)stagingVtbl[14])(stagingBitmap, 1u, &mapped); // Map(READ)
                if (hr < 0 || mapped.Bits == 0) return false;

                byte[] pixels = new byte[size * size * 4];
                try
                {
                    for (int y = 0; y < size; y++)
                    {
                        byte* srcRow = (byte*)mapped.Bits + (nuint)(y * mapped.Pitch);
                        int dstRow = y * size * 4;
                        for (int x = 0; x < size; x++)
                        {
                            byte b = srcRow[x * 4 + 0];
                            byte g = srcRow[x * 4 + 1];
                            byte r = srcRow[x * 4 + 2];
                            byte a = srcRow[x * 4 + 3];
                            int dst = dstRow + x * 4;
                            if (a == 0)
                            {
                                pixels[dst + 0] = 0;
                                pixels[dst + 1] = 0;
                                pixels[dst + 2] = 0;
                                pixels[dst + 3] = 0;
                            }
                            else if (a == 255)
                            {
                                pixels[dst + 0] = r;
                                pixels[dst + 1] = g;
                                pixels[dst + 2] = b;
                                pixels[dst + 3] = 255;
                            }
                            else
                            {
                                pixels[dst + 0] = (byte)Math.Min(255, (r * 255 + a / 2) / a);
                                pixels[dst + 1] = (byte)Math.Min(255, (g * 255 + a / 2) / a);
                                pixels[dst + 2] = (byte)Math.Min(255, (b * 255 + a / 2) / a);
                                pixels[dst + 3] = a;
                            }
                        }
                    }
                }
                finally
                {
                    _ = ((delegate* unmanaged[Stdcall]<nint, int>)stagingVtbl[15])(stagingBitmap); // Unmap
                }

                rgba = pixels;
                return true;
            }
            finally
            {
                if (svgDoc != 0) Marshal.Release(svgDoc);
                if (stream != 0) Marshal.Release(stream);
                if (stagingBitmap != 0) Marshal.Release(stagingBitmap);
                if (targetBitmap != 0) Marshal.Release(targetBitmap);
                if (dc5 != 0) Marshal.Release(dc5);
                if (d2dContext != 0) Marshal.Release(d2dContext);
                if (d2dDevice != 0) Marshal.Release(d2dDevice);
                if (dxgiDevice != 0) Marshal.Release(dxgiDevice);
                if (d3dContext != 0) Marshal.Release(d3dContext);
                if (d3dDevice != 0) Marshal.Release(d3dDevice);
            }
        }
    }

    private static string NormalizeSvgViewport(string svgText, int size)
    {
        return SvgOpenTagRegex.Replace(svgText, match =>
        {
            string tag = match.Value;
            string? widthVal = SvgWidthAttrRegex.Match(tag) is { Success: true } wm ? wm.Groups[1].Value : null;
            string? heightVal = SvgHeightAttrRegex.Match(tag) is { Success: true } hm ? hm.Groups[1].Value : null;

            bool hasViewBox = SvgViewBoxAttrRegex.IsMatch(tag);
            string sizeStr = size.ToString(System.Globalization.CultureInfo.InvariantCulture);

            if (SvgWidthAttrRegex.IsMatch(tag))
                tag = SvgWidthAttrRegex.Replace(tag, $"width=\"{sizeStr}\"", 1);
            else
                tag = tag.Insert(tag.Length - 1, $" width=\"{sizeStr}\"");

            if (SvgHeightAttrRegex.IsMatch(tag))
                tag = SvgHeightAttrRegex.Replace(tag, $"height=\"{sizeStr}\"", 1);
            else
                tag = tag.Insert(tag.Length - 1, $" height=\"{sizeStr}\"");

            if (!hasViewBox && !string.IsNullOrWhiteSpace(widthVal) && !string.IsNullOrWhiteSpace(heightVal))
                tag = tag.Insert(tag.Length - 1, $" viewBox=\"0 0 {widthVal} {heightVal}\"");

            if (!SvgPreserveAspectAttrRegex.IsMatch(tag))
                tag = tag.Insert(tag.Length - 1, " preserveAspectRatio=\"xMidYMid meet\"");

            return tag;
        }, 1);
    }

    private static void SetStoreString(nint store, PropertyKey key, string value)
    {
        var pv = new PropVariant { Vt = VtLpwstr, Pointer = Marshal.StringToCoTaskMemUni(value) };
        try
        {
            nint* vtbl = *(nint**)store;
            _ = ((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)vtbl[6])(store, &key, &pv);
        }
        finally
        {
            _ = PropVariantClear(ref pv);
        }
    }

    private static void ClearStoreValue(nint store, PropertyKey key)
    {
        var pv = new PropVariant { Vt = VtEmpty };
        nint* vtbl = *(nint**)store;
        _ = ((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)vtbl[6])(store, &key, &pv);
    }

    private static void CommitStore(nint store)
    {
        nint* vtbl = *(nint**)store;
        _ = ((delegate* unmanaged[Stdcall]<nint, int>)vtbl[7])(store);
    }

    private static void CheckHr(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid formatId, uint propertyId)
    {
        public Guid FormatId = formatId;
        public uint PropertyId = propertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Vt, Reserved1, Reserved2, Reserved3;
        public nint Pointer;
        public nint Pad;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileNameW
    {
        public int StructSize;
        public nint HwndOwner, Instance;
        public string? Filter;
        public nint CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public nint File;
        public int MaxFile;
        public nint FileTitle;
        public int MaxFileTitle;
        public string? InitialDir, Title;
        public uint Flags;
        public ushort FileOffset, FileExtension;
        public string? DefExt;
        public nint CustData, Hook;
        public string? TemplateName;
        public nint PvReserved;
        public int DwReserved;
        public uint FlagsEx;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1CreationProperties
    {
        public uint ThreadingMode;
        public uint DebugLevel;
        public uint Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1PixelFormat
    {
        public uint Format;
        public uint AlphaMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1BitmapProperties1
    {
        public D2D1PixelFormat PixelFormat;
        public float DpiX;
        public float DpiY;
        public uint BitmapOptions;
        public nint ColorContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1SizeU
    {
        public uint Width;
        public uint Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1SizeF
    {
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1ColorF
    {
        public float R, G, B, A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1Matrix3x2F
    {
        public float M11, M12, M21, M22, Dx, Dy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1MappedRect
    {
        public uint Pitch;
        public nint Bits;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint hwnd, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid rclsid, nint pUnkOuter, uint dwClsContext, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("comdlg32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileNameW(ref OpenFileNameW ofn);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        nint pAdapter,
        uint driverType,
        nint software,
        uint flags,
        nint pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("d2d1.dll", ExactSpelling = true)]
    private static extern int D2D1CreateDevice(
        nint dxgiDevice,
        ref D2D1CreationProperties creationProperties,
        out nint d2dDevice);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern nint SHCreateMemStream(byte* pInit, uint cbInit);
}
