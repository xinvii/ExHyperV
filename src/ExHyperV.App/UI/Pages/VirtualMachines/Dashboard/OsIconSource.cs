using ExHyperV.App.Backend;
using ExHyperV.App.UI.Shared;

using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Streams;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

/// <summary>读取与 WPF 同源的操作系统矢量资源，以及本机导入的自定义图标（"custom:文件名"）；在界面线程使用。</summary>
internal static class OsIconSource
{
    private static readonly Dictionary<string, ImageSource> Images = new(StringComparer.Ordinal);
    private static readonly Dictionary<(string Name, int Pixels), Task<ImageSource?>> SizedImages = [];
    private static readonly ConditionalWeakTable<Image, IconSlot> Slots = [];

    /// <summary>
    /// 在已指定 Width 的 Image 中显示图标。导入的位图先按实际像素缩好再 1:1 显示，不让界面临时缩小大图；
    /// 屏幕缩放变化时自动换成对应大小。内置图标和 SVG 由系统按显示大小绘制。
    /// </summary>
    public static void Show(Image image, string? osType) => Slots.GetValue(image, static key => new IconSlot(key)).Show(GetResourceName(osType));

    public static void Clear(Image image)
    {
        if (Slots.TryGetValue(image, out var slot)) slot.Clear();
        image.Source = null;
    }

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

    private static Task<ImageSource?> GetSizedAsync(string token, int pixels)
    {
        if (!SizedImages.TryGetValue((token, pixels), out var image))
            SizedImages.Add((token, pixels), image = LoadSizedAsync(CustomOsIcons.GetPath(token)!, pixels));
        return image;
    }

    /// <summary>原图比显示尺寸小，或文件无法读取时返回 null，由 <see cref="Get"/> 的图片代替。</summary>
    private static async Task<ImageSource?> LoadSizedAsync(string path, int pixels)
    {
        try
        {
            byte[]? rgba = await Task.Run(() =>
            {
                if (!IconImaging.TryDecodePng(File.ReadAllBytes(path), out byte[] source, out int width, out int height) || width != height)
                    return null;
                string layersPath = CustomOsIcons.GetIcoLayersPath(path);
                var layers = File.Exists(layersPath) ? IconImaging.ReadIcoLayers(File.ReadAllBytes(layersPath)) : null;
                return IconImaging.RenderAtSize(source, width, layers, pixels);
            });
            if (rgba == null) return null;

            // WriteableBitmap 使用预乘透明度的 BGRA。
            var bgra = new byte[rgba.Length];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                int alpha = rgba[i + 3];
                bgra[i] = (byte)((rgba[i + 2] * alpha + 127) / 255);
                bgra[i + 1] = (byte)((rgba[i + 1] * alpha + 127) / 255);
                bgra[i + 2] = (byte)((rgba[i] * alpha + 127) / 255);
                bgra[i + 3] = (byte)alpha;
            }
            var bitmap = new WriteableBitmap(pixels, pixels);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(bgra);
            bitmap.Invalidate();
            return bitmap;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException)
        {
            return null;
        }
    }

    private sealed class IconSlot
    {
        private readonly Image image;
        private XamlRoot? root;
        private string name = "";
        private int shownPixels = -1;

        public IconSlot(Image image)
        {
            this.image = image;
            image.Loaded += (_, _) => Attach();
            image.Unloaded += (_, _) => Detach();
            if (image.IsLoaded) Attach();
        }

        public void Show(string iconName)
        {
            if (name == iconName) return;
            name = iconName;
            shownPixels = -1;
            Update();
        }

        public void Clear()
        {
            name = "";
            shownPixels = -1;
        }

        private void Attach()
        {
            Detach();
            root = image.XamlRoot;
            if (root != null) root.Changed += OnRootChanged;
            Update();
        }

        private void Detach()
        {
            if (root != null) root.Changed -= OnRootChanged;
            root = null;
        }

        private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Update();

        private async void Update()
        {
            if (name.Length == 0) return;
            if (!CustomOsIcons.IsToken(name) || CustomOsIcons.IsSvg(name))
            {
                if (shownPixels == 0) return;
                shownPixels = 0;
                image.Source = Get(name);
                return;
            }
            // 进入界面后才知道屏幕缩放，由 Loaded 再调用一次。
            if (root == null) return;
            int pixels = Math.Max(1, (int)Math.Round(image.Width * root.RasterizationScale));
            if (shownPixels == pixels) return;
            shownPixels = pixels;
            string requested = name;
            var source = await GetSizedAsync(requested, pixels) ?? Get(requested);
            if (name == requested && shownPixels == pixels) image.Source = source;
        }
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException)
        {
            // 文件被删或无法解码时保持空白，不影响其他界面。
        }
    }
}
