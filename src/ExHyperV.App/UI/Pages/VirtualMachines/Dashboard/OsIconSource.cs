using ExHyperV.App.Backend;
using ExHyperV.App.UI.Shared;

using ExHyperV.Services;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

/// <summary>读取与 WPF 同源的操作系统矢量资源，以及本机导入的自定义图标（"custom:文件名"）；在界面线程使用。</summary>
internal static class OsIconSource
{
    private static readonly Dictionary<string, ImageSource> Images = new(StringComparer.Ordinal);

    public static ImageSource Get(string? osType)
    {
        var name = GetResourceName(osType);
        if (!Images.TryGetValue(name, out var image))
        {
            image = CustomOsIcons.IsToken(name)
                ? LoadCustom(name)
                : new SvgImageSource(new Uri($"ms-appx:///Assets/OperatingSystems/{name}.svg"));
            Images.Add(name, image);
        }
        return image;
    }

    /// <summary>该虚拟机要显示的图标名：本机设置了自定义图标时为 "custom:文件名"，否则为系统类型。</summary>
    public static string? ReadName(VmQueryRow row)
    {
        if (Guid.TryParse(row.Key, out var vmId) && CustomOsIcons.GetAssigned(vmId) is { } custom) return custom;
        return ReadOsType(row);
    }

    /// <summary>虚拟机配置中保存的系统类型（不考虑自定义图标）。</summary>
    public static string? ReadOsType(VmQueryRow row)
    {
        var metadata = row.GetCollection(VmQueryCollection.Metadata);
        if (metadata.State != VmQueryValueState.Available) return null;
        var os = metadata.Rows.FirstOrDefault(m => m.Get(VmMetadataFields.Key).Value == VmMetadataKeys.OsType)?.Get(VmMetadataFields.Value);
        return GetResourceName(os is { HasValue: true } ? os.Value : null);
    }

    public static string GetResourceName(string? osType)
    {
        if (CustomOsIcons.IsToken(osType))
            return CustomOsIcons.Exists(osType) ? CustomOsIcons.ToToken(CustomOsIcons.GetFileName(osType)!) : "Windows";
        return OsImageCatalog.SupportedTypes.FirstOrDefault(name => name.Equals(osType, StringComparison.OrdinalIgnoreCase)) ?? "Windows";
    }

    /// <summary>界面上显示的名称：系统名，或自定义图标的原文件名。</summary>
    public static string GetDisplayName(string? osType)
    {
        string name = GetResourceName(osType);
        return CustomOsIcons.IsToken(name) ? CustomOsIcons.DisplayName(name) : name;
    }

    // 自定义图标文件名带内容哈希，内容不会变化，可以长期缓存。
    private static ImageSource LoadCustom(string token)
    {
        string path = CustomOsIcons.GetPath(token)!;
        if (CustomOsIcons.IsSvg(token))
        {
            var svg = new SvgImageSource();
            _ = LoadAsync(path, async stream => await svg.SetSourceAsync(stream));
            return svg;
        }
        var bitmap = new BitmapImage();
        _ = LoadAsync(path, async stream => await bitmap.SetSourceAsync(stream));
        return bitmap;
    }

    private static async Task LoadAsync(string path, Func<IRandomAccessStream, Task> load)
    {
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path);
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            await load(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // 文件被删或无法解码时保持空白，不影响其他界面。
        }
    }
}
