using System.Buffers.Binary;
using System.IO.Compression;

namespace ExHyperV.App.UI.Shared;

/// <summary>图标像素处理：缩小、PNG 编解码、多尺寸 ICO 的读写；不依赖 WinUI，测试工程直接链接本文件。</summary>
/// <remarks>像素均为每通道 8 位、非预乘透明度、自上而下排列。</remarks>
internal static class IconImaging
{
    /// <summary>
    /// ICO 中包含的尺寸：任务栏、标题栏、桌面与资源管理器在 100%–400% 缩放下直接用到的像素大小。
    /// 缺少对应尺寸时由 Windows 临时缩放，透明边缘会变粗糙。
    /// </summary>
    internal static readonly int[] IcoSizes = [16, 20, 24, 28, 30, 32, 36, 40, 42, 48, 54, 56, 60, 64, 72, 80, 96, 128, 256];

    private const ulong PngSignature = 0x89504E470D0A1A0A;
    private const int MaxIcoLayerSize = 256;
    private const int MaxDecodeSize = 4096;
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    /// <summary>按覆盖面积平均缩小。颜色先乘透明度再平均，透明像素里残留的颜色不会渗进边缘。</summary>
    /// <remarks>第 4 个通道必须是透明度，前三个通道的顺序不限。目标尺寸不得大于源尺寸。</remarks>
    internal static byte[] Downscale(byte[] source, int width, int height, int targetWidth, int targetHeight)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetWidth, width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetHeight, height);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetHeight, 1);
        if (targetWidth == width && targetHeight == height) return source;

        double stepX = (double)width / targetWidth, stepY = (double)height / targetHeight;
        var result = new byte[targetWidth * targetHeight * 4];
        var row = new double[targetWidth * 4];
        var sum = new double[targetWidth * 4];
        int accumulated = -1;

        for (int ty = 0; ty < targetHeight; ty++)
        {
            Array.Clear(sum);
            double top = ty * stepY, bottom = Math.Min(height, (ty + 1) * stepY);
            for (int y = (int)top; y < height && y < bottom; y++)
            {
                double weightY = Math.Min(bottom, y + 1) - Math.Max(top, y);
                if (weightY <= 0) continue;
                if (accumulated != y)
                {
                    AccumulateRow(source, y * width * 4, width, stepX, row);
                    accumulated = y;
                }
                for (int i = 0; i < sum.Length; i++) sum[i] += row[i] * weightY;
            }

            double area = stepX * stepY;
            for (int tx = 0; tx < targetWidth; tx++)
            {
                double alpha = sum[tx * 4 + 3];
                byte a = ToByte(alpha / area);
                if (a == 0) continue;
                int target = (ty * targetWidth + tx) * 4;
                result[target] = ToByte(sum[tx * 4] / alpha);
                result[target + 1] = ToByte(sum[tx * 4 + 1] / alpha);
                result[target + 2] = ToByte(sum[tx * 4 + 2] / alpha);
                result[target + 3] = a;
            }
        }
        return result;
    }

    /// <summary>生成多尺寸 ICO。imported 中已有的尺寸原样写入，其余尺寸由源图缩小得到；不会放大源图。</summary>
    internal static byte[] BuildIco(byte[] rgba, int size, IReadOnlyDictionary<int, byte[]>? imported = null)
    {
        var layers = new SortedDictionary<int, byte[]>();
        if (imported != null)
            foreach (var (layerSize, data) in imported) layers[layerSize] = data;
        foreach (int layerSize in IcoSizes.Append(Math.Min(size, MaxIcoLayerSize)))
        {
            if (layerSize > size || layers.ContainsKey(layerSize)) continue;
            byte[] pixels = Downscale(rgba, size, size, layerSize, layerSize);
            layers[layerSize] = layerSize == MaxIcoLayerSize ? EncodePng(pixels, layerSize, layerSize) : EncodeDib(pixels, layerSize);
        }

        int offset = 6 + 16 * layers.Count;
        var ico = new byte[offset + layers.Values.Sum(data => data.Length)];
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(4), (ushort)layers.Count);
        int entry = 6;
        foreach (var (layerSize, data) in layers)
        {
            ico[entry] = ico[entry + 1] = (byte)(layerSize % 256); // 256 写作 0
            BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(entry + 4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(entry + 6), 32);
            BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(entry + 8), data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(entry + 12), offset);
            data.CopyTo(ico, offset);
            offset += data.Length;
            entry += 16;
        }
        return ico;
    }

    /// <summary>读取 ICO 中带透明度的 32 位正方形图层，键为边长；低色深、损坏或非正方形的图层会被忽略。</summary>
    internal static Dictionary<int, byte[]> ReadIcoLayers(byte[] ico)
    {
        var layers = new Dictionary<int, byte[]>();
        if (ico.Length < 6 || BinaryPrimitives.ReadUInt32LittleEndian(ico) != 0x00010000) return layers;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        for (int i = 0; i < count && 6 + (i + 1) * 16 <= ico.Length; i++)
        {
            var entry = ico.AsSpan(6 + i * 16, 16);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if ((ulong)offset + length > (ulong)ico.Length) continue;
            byte[] data = ico.AsSpan((int)offset, (int)length).ToArray();
            int size = ReadLayerSize(data);
            if (size > 0) layers.TryAdd(size, data);
        }
        return layers;
    }

    /// <summary>取图标在指定边长下的像素：图层中有该尺寸时直接使用，否则由源图缩小；源图不够大时返回 null。</summary>
    internal static byte[]? RenderAtSize(byte[] rgba, int sourceSize, IReadOnlyDictionary<int, byte[]>? layers, int size)
    {
        if (layers != null && layers.TryGetValue(size, out byte[]? layer) && DecodeLayer(layer, size) is { } pixels) return pixels;
        return size <= sourceSize ? Downscale(rgba, sourceSize, sourceSize, size, size) : null;
    }

    internal static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        using var output = new MemoryStream(width * height);
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA，其余字段为 0：deflate、自适应滤波、非隔行
        WritePngChunk(output, "IHDR"u8, ihdr);

        byte[] idat;
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                int rowBytes = width * 4;
                for (int y = 0; y < height; y++)
                {
                    zlib.WriteByte(0); // filter type None
                    zlib.Write(rgba, y * rowBytes, rowBytes);
                }
            }
            idat = compressed.ToArray();
        }
        WritePngChunk(output, "IDAT"u8, idat);
        WritePngChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    /// <summary>解码 8 位 RGBA 非隔行 PNG（导入图标时保存的格式）；其他格式返回 false。</summary>
    internal static bool TryDecodePng(byte[] png, out byte[] rgba, out int width, out int height)
    {
        rgba = [];
        if (!TryReadPngHeader(png, out width, out height) || width > MaxDecodeSize || height > MaxDecodeSize) return false;
        try
        {
            using var idat = new MemoryStream();
            for (int position = 8; position + 12 <= png.Length;)
            {
                int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position));
                if (length < 0 || length > png.Length - position - 12) return false;
                if (png.AsSpan(position + 4, 4).SequenceEqual("IDAT"u8)) idat.Write(png, position + 8, length);
                position += length + 12;
            }
            idat.Position = 0;
            using var zlib = new ZLibStream(idat, CompressionMode.Decompress);

            int rowBytes = width * 4;
            var pixels = new byte[rowBytes * height];
            for (int y = 0; y < height; y++)
            {
                int filter = zlib.ReadByte();
                int start = y * rowBytes;
                zlib.ReadExactly(pixels, start, rowBytes);
                if (filter is < 0 or > 4) return false;
                for (int x = 0; x < rowBytes; x++)
                {
                    int left = x >= 4 ? pixels[start + x - 4] : 0;
                    int up = y > 0 ? pixels[start + x - rowBytes] : 0;
                    int upLeft = x >= 4 && y > 0 ? pixels[start + x - rowBytes - 4] : 0;
                    int predicted = filter switch
                    {
                        1 => left,
                        2 => up,
                        3 => (left + up) / 2,
                        4 => Paeth(left, up, upLeft),
                        _ => 0
                    };
                    pixels[start + x] = unchecked((byte)(pixels[start + x] + predicted));
                }
            }
            rgba = pixels;
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            return false;
        }
    }

    // 把一行源像素按预乘透明度累加到目标列；结果的颜色通道为 颜色×透明度，除以透明度后得到平均颜色。
    private static void AccumulateRow(byte[] source, int start, int width, double step, double[] row)
    {
        Array.Clear(row);
        for (int tx = 0; tx < row.Length / 4; tx++)
        {
            double left = tx * step, right = Math.Min(width, (tx + 1) * step);
            double c0 = 0, c1 = 0, c2 = 0, alpha = 0;
            for (int x = (int)left; x < width && x < right; x++)
            {
                int pixel = start + x * 4;
                double weight = (Math.Min(right, x + 1) - Math.Max(left, x)) * source[pixel + 3];
                if (weight <= 0) continue;
                c0 += source[pixel] * weight;
                c1 += source[pixel + 1] * weight;
                c2 += source[pixel + 2] * weight;
                alpha += weight;
            }
            row[tx * 4] = c0;
            row[tx * 4 + 1] = c1;
            row[tx * 4 + 2] = c2;
            row[tx * 4 + 3] = alpha;
        }
    }

    // 图标中的 32 位 DIB：BITMAPINFOHEADER（高度含掩码，为两倍）+ 自下而上的 BGRA + 1 位掩码。
    private static byte[] EncodeDib(byte[] rgba, int size)
    {
        int pixelBytes = size * size * 4, maskStride = MaskStride(size);
        var dib = new byte[40 + pixelBytes + maskStride * size];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), size);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), size * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20), pixelBytes + maskStride * size);
        for (int y = 0; y < size; y++)
        {
            int targetRow = size - 1 - y;
            for (int x = 0; x < size; x++)
            {
                int source = (y * size + x) * 4, target = 40 + (targetRow * size + x) * 4;
                dib[target] = rgba[source + 2];
                dib[target + 1] = rgba[source + 1];
                dib[target + 2] = rgba[source];
                dib[target + 3] = rgba[source + 3];
                if (rgba[source + 3] == 0) dib[40 + pixelBytes + targetRow * maskStride + x / 8] |= (byte)(0x80 >> (x % 8));
            }
        }
        return dib;
    }

    // layer 来自 ReadIcoLayers，DIB 的格式和长度已经检查过。
    private static byte[]? DecodeLayer(byte[] layer, int size)
    {
        if (TryReadPngHeader(layer, out _, out _)) return TryDecodePng(layer, out byte[] decoded, out _, out _) ? decoded : null;
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int source = 40 + ((size - 1 - y) * size + x) * 4, target = (y * size + x) * 4;
                rgba[target] = layer[source + 2];
                rgba[target + 1] = layer[source + 1];
                rgba[target + 2] = layer[source];
                rgba[target + 3] = layer[source + 3];
            }
        return rgba;
    }

    private static int ReadLayerSize(byte[] data)
    {
        if (TryReadPngHeader(data, out int width, out int height))
            return width == height && width <= MaxIcoLayerSize ? width : 0;
        if (data.Length < 40 || BinaryPrimitives.ReadInt32LittleEndian(data) != 40) return 0;
        int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (size is < 1 or > MaxIcoLayerSize ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)) != size * 2 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14)) != 32 ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16)) != 0 ||
            data.Length < 40 + size * size * 4 + MaskStride(size) * size)
            return 0;
        // 旧式图标可能只靠掩码表示透明，透明度全为 0，这类图层改由最大图层生成。
        for (int i = 0; i < size * size; i++)
            if (data[40 + i * 4 + 3] != 0) return size;
        return 0;
    }

    private static bool TryReadPngHeader(byte[] png, out int width, out int height)
    {
        width = height = 0;
        if (png.Length < 33 || BinaryPrimitives.ReadUInt64BigEndian(png) != PngSignature ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8) || png[24] != 8 || png[25] != 6 || png[28] != 0)
            return false;
        width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        return width > 0 && height > 0;
    }

    private static int MaskStride(int size) => (size + 31) / 32 * 4;

    private static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private static int Paeth(int left, int up, int upLeft)
    {
        int estimate = left + up - upLeft;
        int distanceLeft = Math.Abs(estimate - left), distanceUp = Math.Abs(estimate - up), distanceUpLeft = Math.Abs(estimate - upLeft);
        return distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft ? left : distanceUp <= distanceUpLeft ? up : upLeft;
    }

    private static void WritePngChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        stream.Write(buffer);
        stream.Write(type);
        stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(buffer, UpdateCrc32(UpdateCrc32(0xFFFFFFFFu, type), data) ^ 0xFFFFFFFFu);
        stream.Write(buffer);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
