using ExHyperV.App.Localization;

namespace ExHyperV.App.UI.Shared;

/// <summary>自定义图标的命名与路径规则；不依赖 WinUI，测试工程直接链接本文件。</summary>
internal static partial class CustomOsIcons
{
    internal const string TokenPrefix = "custom:";

    internal static string RootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "CustomIcons");

    internal static bool IsToken(string? name) =>
        name != null && name.StartsWith(TokenPrefix, StringComparison.OrdinalIgnoreCase);

    internal static string ToToken(string fileName) => TokenPrefix + fileName;

    /// <summary>只接受本功能自己写入的文件名：不含路径，扩展名为 .png 或 .svg。</summary>
    internal static bool IsStoredFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        string ext = Path.GetExtension(fileName);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase) || ext.Equals(".svg", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? GetFileName(string? token)
    {
        if (!IsToken(token)) return null;
        string fileName = token![TokenPrefix.Length..];
        return IsStoredFileName(fileName) ? fileName : null;
    }

    internal static string? GetPath(string? token) =>
        GetFileName(token) is { } fileName ? Path.Combine(RootDirectory, fileName) : null;

    /// <summary>导入多尺寸 ICO 时，与 PNG 同名保存的原 ICO 文件；任务栏图标直接使用其中的各个尺寸。</summary>
    internal static string GetIcoLayersPath(string imagePath) => Path.ChangeExtension(imagePath, ".ico");

    internal static bool Exists(string? token) => GetPath(token) is { } path && File.Exists(path);

    internal static bool IsSvg(string? token) =>
        GetFileName(token) is { } fileName && fileName.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    /// <summary>界面显示的名称：导入时的原文件名（不含扩展名），取不到时显示“自定义”。</summary>
    internal static string DisplayName(string? token)
    {
        if (GetFileName(token) is not { } fileName) return L10n.Get("Dash_CustomOsIcon");
        string stem = Path.GetFileNameWithoutExtension(fileName);
        int dot = stem.LastIndexOf('.');
        if (dot > 0) stem = stem[..dot];
        return string.IsNullOrWhiteSpace(stem) ? L10n.Get("Dash_CustomOsIcon") : stem;
    }
}
