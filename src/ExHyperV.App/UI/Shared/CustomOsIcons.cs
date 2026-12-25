using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Xaml;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExHyperV.App.UI.Shared;

/// <summary>用户导入的自定义系统图标。</summary>
/// <remarks>
/// 图标文件保存在 %LOCALAPPDATA%\ExHyperV\CustomIcons，文件名为 "原文件名.内容哈希.png|svg"；
/// 位图导入时统一转成透明背景的正方形 PNG，大于 256 的缩小到 256，小图保持原大小；SVG 原样保存。
/// 导入含多个尺寸的 ICO 时，另存一份同名 .ico，供任务栏图标直接使用各个尺寸。
/// 虚拟机与图标的对应关系保存在 appearance.json 的 VmConsolePreferences[vm].CustomOsIcon，
/// 只影响本机显示，不修改虚拟机配置中的系统类型（ExHyperV.OSType），导出虚拟机或换电脑后回到系统图标。
/// 界面里用 "custom:文件名" 作为图标名，与内置系统名共用 OsIconName 传递。
/// </remarks>
internal static partial class CustomOsIcons
{
    internal const int IconSize = 256;
    private const int MaxDecodeSize = 4096;
    internal const long MaxBitmapBytes = 20L * 1024 * 1024;
    internal const long MaxSvgBytes = 1024 * 1024;
    internal static readonly string[] PickerExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico", ".svg"];

    private static AppAppearance? appearance;

    /// <summary>图标库中已导入的图标，按导入时间排序。</summary>
    internal static IReadOnlyList<string> List()
    {
        try
        {
            var dir = new DirectoryInfo(RootDirectory);
            if (!dir.Exists) return [];
            return dir.EnumerateFiles()
                .Where(file => IsStoredFileName(file.Name))
                .OrderBy(file => file.CreationTimeUtc)
                .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Select(file => ToToken(file.Name))
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>该虚拟机在本机设置的自定义图标；未设置或文件已不存在时返回 null。</summary>
    internal static string? GetAssigned(Guid vmId)
    {
        if (vmId == Guid.Empty || Appearance is not { } current) return null;
        string? fileName = current.Settings.GetVmConsolePreference(vmId).CustomOsIcon;
        if (!IsStoredFileName(fileName)) return null;
        string token = ToToken(fileName!);
        return Exists(token) ? token : null;
    }

    /// <summary>设置或清除（token 为 null）虚拟机的自定义图标；返回错误信息，成功时为 null。</summary>
    internal static string? Assign(Guid vmId, string? token)
    {
        if (vmId == Guid.Empty || Appearance is not { } current) return null;
        string? fileName = token == null ? null : GetFileName(token);
        if (token != null && fileName == null) return null;
        var next = current.Settings.WithVmConsole(vmId, pref => pref with { CustomOsIcon = fileName });
        if (ReferenceEquals(next, current.Settings)) return null;
        return current.Set(next);
    }

    /// <summary>从图标库删除图标，并清除所有使用它的虚拟机设置；返回错误信息，成功时为 null。</summary>
    internal static string? Delete(string token)
    {
        if (GetFileName(token) is not { } fileName) return null;
        if (Appearance is { } current)
        {
            var next = current.Settings.WithoutCustomOsIcon(fileName);
            if (!ReferenceEquals(next, current.Settings) && current.Set(next) is { } error) return error;
        }
        try
        {
            string path = Path.Combine(RootDirectory, fileName);
            File.Delete(path);
            File.Delete(GetIcoLayersPath(path));
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return L10n.Format("Dash_CustomOsIconDeleteFailed", exception.Message);
        }
    }

    /// <summary>导入本地图片到图标库，返回新图标名；同一内容重复导入时返回已有图标。图片偏小时另外返回提醒。</summary>
    /// <param name="canRenderSvg">用任务栏图标的渲染器试画指定路径的 SVG；由页面层传入，Shared 不引用 Pages。</param>
    internal static async Task<(string? Token, string? Error, string? Warning)> ImportAsync(string sourcePath, Func<string, bool> canRenderSvg)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists) return (null, L10n.Get("Dash_CustomOsIconUnreadable"), null);
            string ext = info.Extension.ToLowerInvariant();
            if (!PickerExtensions.Contains(ext)) return (null, L10n.Get("Dash_CustomOsIconUnsupported"), null);
            bool svg = ext == ".svg";
            if (info.Length > (svg ? MaxSvgBytes : MaxBitmapBytes))
                return (null, L10n.Format("Dash_CustomOsIconTooLarge", svg ? "1 MB" : "20 MB"), null);

            byte[] source = await File.ReadAllBytesAsync(sourcePath);
            byte[]? output;
            byte[]? icoLayers = null;
            string? warning = null;
            if (svg) output = ValidateSvg(source, canRenderSvg);
            else
            {
                (output, int width, int height) = await NormalizeBitmapAsync(source);
                if (Math.Max(width, height) < IconSize) warning = L10n.Format("Dash_CustomOsIconSmallImage", width, height);
                if (IconImaging.ReadIcoLayers(source).Count > 1) icoLayers = source;
            }
            if (output == null) return (null, L10n.Get("Dash_CustomOsIconUnreadable"), null);

            // 只有大图相同、小尺寸不同的 ICO 也要算作不同图标。
            byte[] identity = icoLayers == null ? output : [.. output, .. icoLayers];
            string hash = Convert.ToHexString(SHA256.HashData(identity).AsSpan(0, 4)).ToLowerInvariant();
            Directory.CreateDirectory(RootDirectory);
            string existing = Directory.EnumerateFiles(RootDirectory, "*." + hash + (svg ? ".svg" : ".png"))
                .Select(Path.GetFileName).FirstOrDefault(IsStoredFileName) ?? "";
            if (existing.Length > 0)
            {
                if (icoLayers != null) await WriteAtomicAsync(GetIcoLayersPath(Path.Combine(RootDirectory, existing)), icoLayers);
                return (ToToken(existing), null, warning);
            }

            string fileName = $"{SafeStem(Path.GetFileNameWithoutExtension(sourcePath))}.{hash}{(svg ? ".svg" : ".png")}";
            string target = Path.Combine(RootDirectory, fileName);
            if (icoLayers != null) await WriteAtomicAsync(GetIcoLayersPath(target), icoLayers);
            await WriteAtomicAsync(target, output);
            return (ToToken(fileName), null, warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, L10n.Format("Dash_CustomOsIconImportFailed", exception.Message), null);
        }
        catch (Exception exception) when (exception is COMException or ArgumentException)
        {
            // WIC 无法解码的图片（格式损坏或不支持）。
            return (null, L10n.Get("Dash_CustomOsIconUnreadable"), null);
        }
    }

    private static async Task WriteAtomicAsync(string target, byte[] bytes)
    {
        string temporary = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>用任务栏图标的同一渲染器试画一次；画不出来的 SVG 不收录。</summary>
    private static byte[]? ValidateSvg(byte[] source, Func<string, bool> canRenderSvg)
    {
        string text = Encoding.UTF8.GetString(source);
        if (!text.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return null;
        string probe = Path.Combine(Path.GetTempPath(), "ExHyperV-icon-" + Guid.NewGuid().ToString("N") + ".svg");
        try
        {
            File.WriteAllBytes(probe, source);
            return canRenderSvg(probe) ? source : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try { File.Delete(probe); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>解码位图（ICO 取最大一帧），大于 256 时等比缩小，居中放进透明的正方形画布，编码为 PNG；同时返回原图大小。</summary>
    private static async Task<(byte[]? Png, int Width, int Height)> NormalizeBitmapAsync(byte[] source)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(source.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        BitmapFrame frame = await decoder.GetFrameAsync(0);
        for (uint i = 1; i < decoder.FrameCount; i++)
        {
            var candidate = await decoder.GetFrameAsync(i);
            if ((ulong)candidate.PixelWidth * candidate.PixelHeight > (ulong)frame.PixelWidth * frame.PixelHeight)
                frame = candidate;
        }
        uint width = frame.PixelWidth, height = frame.PixelHeight;
        if (width == 0 || height == 0) return (null, 0, 0);

        // 特别大的图片由解码器先缩到 4096 以内，控制内存占用。
        double decodeScale = Math.Min(1, (double)MaxDecodeSize / Math.Max(width, height));
        uint decodedWidth = Math.Max(1u, (uint)Math.Round(width * decodeScale));
        uint decodedHeight = Math.Max(1u, (uint)Math.Round(height * decodeScale));
        var transform = new BitmapTransform
        {
            ScaledWidth = decodedWidth,
            ScaledHeight = decodedHeight,
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        var data = await frame.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
        byte[] decoded = data.DetachPixelData();

        double scale = Math.Min(1, (double)IconSize / Math.Max(decodedWidth, decodedHeight));
        int scaledWidth = Math.Max(1, (int)Math.Round(decodedWidth * scale));
        int scaledHeight = Math.Max(1, (int)Math.Round(decodedHeight * scale));
        byte[] pixels = await Task.Run(() =>
            IconImaging.Downscale(decoded, (int)decodedWidth, (int)decodedHeight, scaledWidth, scaledHeight));

        int side = Math.Max(scaledWidth, scaledHeight);
        byte[] canvas = new byte[side * side * 4];
        int offsetX = (side - scaledWidth) / 2;
        int offsetY = (side - scaledHeight) / 2;
        int rowBytes = scaledWidth * 4;
        for (int y = 0; y < scaledHeight; y++)
            System.Buffer.BlockCopy(pixels, y * rowBytes, canvas, ((offsetY + y) * side + offsetX) * 4, rowBytes);

        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)side, (uint)side, 96, 96, canvas);
        await encoder.FlushAsync();
        byte[] png = new byte[output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)png.Length);
        reader.ReadBytes(png);
        return (png, (int)width, (int)height);
    }

    private static string SafeStem(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name.Trim())
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || c == '.' ? '_' : c);
        string cleaned = sb.ToString().Trim(' ', '_');
        if (cleaned.Length > 40) cleaned = cleaned[..40];
        return cleaned.Length == 0 ? "icon" : cleaned;
    }

    private static AppAppearance? Appearance
    {
        get
        {
            if (appearance != null) return appearance;
            try
            {
                if (Application.Current is App { Appearance: { } current }) appearance = current;
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException)
            {
                // 尚未创建 Application 时没有本机设置可读。
            }
            return appearance;
        }
    }
}
