using ExHyperV.Extensions;
using ExHyperV.Services;
using System.Text.Json.Serialization;

namespace ExHyperV.App.UI.Shared.Appearance;

internal enum StartupMode { Off, Normal, Silent }
internal enum WindowCloseBehavior { Exit, Tray }
// What closing the main window does while console windows are open.
internal enum OpenConsolesCloseAction { Exit, ExitAfterConsoles, Tray }
internal enum ConsoleSessionMode { RdpBasic, RdpEnhanced, External }

// Console title-bar items the user can hide (right-click on the title bar). Fullscreen and the caption
// buttons always show. AspectLock came later: a saved mask without TitleBarMaskV2 predates it and shows it.
[Flags]
internal enum ConsoleTitleBarItems
{
    None = 0,
    VmName = 1 << 0,
    Power = 1 << 1,
    SessionMode = 1 << 2,
    Audio = 1 << 3,
    Mic = 1 << 4,
    Sas = 1 << 5,
    Fps = 1 << 6,
    Screenshot = 1 << 7,
    Resolution = 1 << 8,
    Zoom = 1 << 9,
    Theme = 1 << 10,
    AspectLock = 1 << 11,
    // 画质偏好: hidden until shown from the display menu.
    EnhancedQuality = 1 << 12,
    // The menu's 个性化 row: only has a place in the order, never on a bar (so not in the masks below).
    Personalize = 1 << 13,
    Default = VmName | Power | SessionMode | Audio | Mic | Sas | Fps | Screenshot | Resolution | Zoom | Theme | AspectLock,
    All = Default | EnhancedQuality
}

// Order of the title bar's and the fullscreen capsule's items (控件位置调节).
internal static class ConsoleBarOrder
{
    internal static readonly ConsoleTitleBarItems[] Title =
    [
        ConsoleTitleBarItems.VmName, ConsoleTitleBarItems.Power, ConsoleTitleBarItems.Resolution,
        ConsoleTitleBarItems.Zoom, ConsoleTitleBarItems.SessionMode, ConsoleTitleBarItems.EnhancedQuality,
        ConsoleTitleBarItems.Audio, ConsoleTitleBarItems.Mic, ConsoleTitleBarItems.Sas, ConsoleTitleBarItems.AspectLock,
        ConsoleTitleBarItems.Screenshot, ConsoleTitleBarItems.Fps, ConsoleTitleBarItems.Theme,
        ConsoleTitleBarItems.Personalize
    ];

    // The capsule's VM name stays centred between the pin and the tools, so only the tools move.
    internal static readonly ConsoleTitleBarItems[] Capsule = Title[1..];

    // Stored order first (unknown or repeated names dropped), then any item it lacks at its default place;
    // 画质偏好 goes right after 会话模式 wherever that was moved to, and 个性化 last.
    internal static List<ConsoleTitleBarItems> Parse(string? stored, ConsoleTitleBarItems[] defaults)
    {
        const ConsoleTitleBarItems quality = ConsoleTitleBarItems.EnhancedQuality, personalize = ConsoleTitleBarItems.Personalize;
        var order = new List<ConsoleTitleBarItems>();
        foreach (var name in (stored ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (Enum.TryParse<ConsoleTitleBarItems>(name, out var item) && defaults.Contains(item) && !order.Contains(item))
                order.Add(item);
        var others = defaults.Where(item => item is not (quality or personalize)).ToList();
        for (int i = 0; i < others.Count; i++)
            if (!order.Contains(others[i])) order.Insert(Math.Min(i, order.Count), others[i]);
        if (!order.Contains(quality)) order.Insert(order.IndexOf(ConsoleTitleBarItems.SessionMode) + 1, quality);
        if (!order.Contains(personalize)) order.Add(personalize);
        return order;
    }
}

[Flags]
internal enum ConsoleFullscreenBarItems
{
    None = 0,
    VmName = 1 << 0,
    Power = 1 << 1,
    SessionMode = 1 << 2,
    Audio = 1 << 3,
    Mic = 1 << 4,
    Sas = 1 << 5,
    Fps = 1 << 6,
    Screenshot = 1 << 7,
    Resolution = 1 << 8,
    Zoom = 1 << 9,
    Theme = 1 << 10,
    AspectLock = 1 << 11,
    EnhancedQuality = 1 << 12,
    Default = VmName | Sas | Screenshot,
    All = VmName | Power | Resolution | Zoom | SessionMode | Audio | Mic | Sas | Fps | Screenshot | AspectLock | Theme | EnhancedQuality
}

internal sealed record VmConsolePreference
{
    public bool? AutoOpenConsole { get; init; }
    public ConsoleSessionMode? DefaultConsoleSession { get; init; }
    public ConsoleEnhancedQuality? EnhancedQuality { get; init; }
    public bool? AudioMuted { get; init; }
    public bool? MicrophoneEnabled { get; init; }
    public bool? AspectLocked { get; init; }
    public int? LastDisplayWidth { get; init; }
    public int? LastDisplayHeight { get; init; }
    // Console window state restored the next time this VM's console opens (absent = default).
    // Resolution choice: DisplayAuto true = "Auto", false = the fixed DisplayWidth x DisplayHeight.
    public bool? DisplayAuto { get; init; }
    public int? DisplayWidth { get; init; }
    public int? DisplayHeight { get; init; }
    // Zoom percent; 0 = "Auto".
    public int? Zoom { get; init; }
    // Last session mode picked in the console's title bar (the default session setting is separate).
    public ConsoleSessionMode? LastConsoleSession { get; init; }
    // Title bar theme button: "Light" or "Dark"; absent = follow the app theme.
    public string? WindowTheme { get; init; }
    // Restored (non-maximised) window bounds in physical screen pixels, plus the maximised state.
    public int? WindowX { get; init; }
    public int? WindowY { get; init; }
    public int? WindowWidth { get; init; }
    public int? WindowHeight { get; init; }
    public bool? WindowMaximized { get; init; }
    // Custom OS icon file name under %LOCALAPPDATA%\ExHyperV\CustomIcons (display only, this PC only).
    public string? CustomOsIcon { get; init; }
}

internal sealed partial record AppearanceSettings
{
    [JsonPropertyName("Theme")]
    public int ThemeValue { get; init; }
    public bool AccentEnabled { get; init; } = true;
    public string AccentColor { get; init; } = "#4CC2FF";
    public bool LoggingEnabled { get; init; } = true;
    public bool VerboseDiagnostics { get; init; }
    public string Language { get; init; } = "system";
    public bool AutoOpenConsole { get; init; } = false;
    public StartupMode AutoStart { get; init; }
    public string? RegisteredStartupPath { get; init; }
    public WindowCloseBehavior CloseBehavior { get; init; }
    // Closing the main window while console windows are open: ask each time, or run the remembered action.
    public bool AskWhenConsolesOpen { get; init; } = true;
    public OpenConsolesCloseAction OpenConsolesAction { get; init; } = OpenConsolesCloseAction.Tray;
    public ConsoleSessionMode DefaultConsoleSession { get; init; }
    public ConsoleEnhancedQuality EnhancedQuality { get; init; } = ConsoleEnhancedQuality.Balanced;
    public Dictionary<string, bool>? ExtensionEntries { get; init; }

    internal bool ShowsExtension(string slot) => ExtensionEntries?.GetValueOrDefault(slot) == true;

    internal bool ShowsConsole => ShowsExtension(ExtensionFeatures.ConsoleSlot);

    internal AppearanceSettings WithExtension(string slot, bool show)
    {
        var entries = new Dictionary<string, bool>(ExtensionEntries ?? [], StringComparer.OrdinalIgnoreCase) { [slot] = show };
        var result = this with { ExtensionEntries = entries };
        return !show && slot == ExtensionFeatures.ConsoleSlot ? result.WithoutExternalConsoleDefaults() : result;
    }
    public bool AutoCheckUpdate { get; init; } = true;
    public string DefaultPowerAction { get; init; } = "Shutdown";
    public int? ConsoleFullscreenBarMask { get; init; }
    // Console title bar (all console windows): the items shown, and the low-contrast bar (70%).
    public int? ConsoleTitleBarMask { get; init; }
    // Item order set with 位置调节 (comma-separated item names; absent = the default order).
    public string? ConsoleTitleBarOrder { get; init; }
    public string? ConsoleFullscreenBarOrder { get; init; }
    public bool ConsoleLowContrastBar { get; init; }
    // Fullscreen capsule pin, kept across runs (absent / false = pinned, the default).
    public bool ConsoleCapsuleUnpinned { get; init; }
    // 个性化 (console title bar, fullscreen capsule and console menus). Each has a switch and a value; the
    // value is kept while the switch is off. Text and icons 20-100 %, background 0-100 %, both 70 % and off
    // by default (a missing switch follows the older 低对比度 UI, which was both at 70 %).
    public bool? ConsoleTextOpacityOn { get; init; }
    public int ConsoleTextOpacity { get; init; } = 70;
    public bool? ConsoleBackgroundOpacityOn { get; init; }
    public int ConsoleBackgroundOpacity { get; init; } = 70;
    // 全屏顶栏展现延迟: with the capsule auto-hiding, the pointer rests at the top edge this long (0-3 s, in
    // tenths) before the capsule shows. On, 1 s by default.
    public bool ConsoleRevealDelayOn { get; init; } = true;
    public int ConsoleRevealDelayTenths { get; init; } = 10;
    // 应用到虚拟机图标: the title bar's VM icon follows 透明文字图标; off = always 100 %.
    public bool ConsoleTextOpacityOnVmIcon { get; init; } = true;
    // 显示虚拟机图标: the icon in the title bar's VM button; the menus always show theirs.
    public bool ConsoleShowVmIcon { get; init; } = true;
    // 窗口按钮放左侧: own close / maximise / minimise / fullscreen buttons at the left of the title bar.
    public bool ConsoleCaptionButtonsLeft { get; init; }
    // FPS 显示在画面左上角: where the number shows, the picture's corner or the FPS button; the button turns it on and off.
    public bool ConsoleFpsOverlay { get; init; }

    internal const int TextOpacityMin = 20, TextOpacityMax = 100, BackgroundOpacityMin = 0, BackgroundOpacityMax = 100,
        RevealDelayMinTenths = 0, RevealDelayMaxTenths = 30;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool TextOpacityEnabled => ConsoleTextOpacityOn ?? ConsoleLowContrastBar;
    [System.Text.Json.Serialization.JsonIgnore]
    public int TextOpacityPercent => Math.Clamp(ConsoleTextOpacity, TextOpacityMin, TextOpacityMax);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool BackgroundOpacityEnabled => ConsoleBackgroundOpacityOn ?? ConsoleLowContrastBar;
    [System.Text.Json.Serialization.JsonIgnore]
    public int BackgroundOpacityPercent => Math.Clamp(ConsoleBackgroundOpacity, BackgroundOpacityMin, BackgroundOpacityMax);
    [System.Text.Json.Serialization.JsonIgnore]
    public int RevealDelayTenths => Math.Clamp(ConsoleRevealDelayTenths, RevealDelayMinTenths, RevealDelayMaxTenths);

    [System.Text.Json.Serialization.JsonIgnore]
    public ConsoleFullscreenBarItems FullscreenBarItems =>
        ConsoleFullscreenBarMask.HasValue
            ? (ConsoleFullscreenBarItems)(ConsoleFullscreenBarMask.Value & (int)ConsoleFullscreenBarItems.All)
            : ConsoleFullscreenBarItems.Default;

    [System.Text.Json.Serialization.JsonIgnore]
    public ConsoleTitleBarItems TitleBarItems =>
        ConsoleTitleBarMask is not { } mask ? ConsoleTitleBarItems.Default
        : (ConsoleTitleBarItems)(mask & (int)ConsoleTitleBarItems.All)
            | ((mask & TitleBarMaskV2) == 0 ? ConsoleTitleBarItems.AspectLock : ConsoleTitleBarItems.None);

    // Marks a title-bar mask saved once AspectLock could be hidden (older masks show it).
    internal const int TitleBarMaskV2 = 1 << 30;

    // What the console draws with: 1 (and no delay) while a switch is off.
    [System.Text.Json.Serialization.JsonIgnore]
    public double ConsoleTextOpacityFactor => TextOpacityEnabled ? TextOpacityPercent / 100.0 : 1;
    [System.Text.Json.Serialization.JsonIgnore]
    public double ConsoleVmIconOpacityFactor => ConsoleTextOpacityOnVmIcon ? ConsoleTextOpacityFactor : 1;
    [System.Text.Json.Serialization.JsonIgnore]
    public double ConsoleBackgroundOpacityFactor => BackgroundOpacityEnabled ? BackgroundOpacityPercent / 100.0 : 1;
    [System.Text.Json.Serialization.JsonIgnore]
    public TimeSpan ConsoleRevealDelay => ConsoleRevealDelayOn ? TimeSpan.FromMilliseconds(RevealDelayTenths * 100) : TimeSpan.Zero;


    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, VmConsolePreference>? VmConsolePreferences { get; init; }

    internal static string FormatVmPreferenceKey(Guid vmId) => vmId.ToString("D").ToLowerInvariant();

    internal bool GetAutoOpenConsole(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) && pref.AutoOpenConsole.HasValue)
            return pref.AutoOpenConsole.Value;
        return AutoOpenConsole;
    }

    internal ConsoleSessionMode GetDefaultConsoleSession(Guid vmId)
    {
        ConsoleSessionMode mode = DefaultConsoleSession;
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref)
            && pref.DefaultConsoleSession is { } vmMode && Enum.IsDefined(vmMode))
        {
            mode = vmMode;
        }
        if (!Enum.IsDefined(mode)) mode = ConsoleSessionMode.RdpBasic;
        if (!ShowsConsole && mode == ConsoleSessionMode.External) mode = ConsoleSessionMode.RdpBasic;
        return mode;
    }

    internal ConsoleEnhancedQuality GetEnhancedQuality(Guid vmId)
    {
        ConsoleEnhancedQuality quality = Enum.IsDefined(EnhancedQuality) ? EnhancedQuality : ConsoleEnhancedQuality.Balanced;
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref)
            && pref.EnhancedQuality is { } vmQuality && Enum.IsDefined(vmQuality))
        {
            quality = vmQuality;
        }
        return quality;
    }

    internal bool GetConsoleAudioMuted(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) && pref.AudioMuted.HasValue)
            return pref.AudioMuted.Value;
        return false;
    }

    internal bool GetConsoleMicrophoneEnabled(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) && pref.MicrophoneEnabled.HasValue)
            return pref.MicrophoneEnabled.Value;
        return false;
    }

    internal bool GetConsoleAspectLocked(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) && pref.AspectLocked.HasValue)
            return pref.AspectLocked.Value;
        return false;
    }

    // Last guest frame size seen in a console window, shown greyed while the VM is off.
    internal (int Width, int Height)? GetConsoleLastDisplaySize(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref)
            && pref.LastDisplayWidth is > 0 and var w && pref.LastDisplayHeight is > 0 and var h)
            return (w, h);
        return null;
    }

    internal VmConsolePreference GetVmConsolePreference(Guid vmId) =>
        vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) ? pref : new VmConsolePreference();

    // Updates one VM's console preference; returns this instance when nothing changes (no save).
    internal AppearanceSettings WithVmConsole(Guid vmId, Func<VmConsolePreference, VmConsolePreference> change)
    {
        if (vmId == Guid.Empty) return this;
        TryGetVmConsolePreference(vmId, out var current);
        var next = change(current ?? new VmConsolePreference());
        if (next == (current ?? new VmConsolePreference())) return this;
        var map = CloneVmPreferences();
        map[FormatVmPreferenceKey(vmId)] = next;
        return this with { VmConsolePreferences = map };
    }

    // Clears a deleted custom OS icon from every VM that uses it.
    internal AppearanceSettings WithoutCustomOsIcon(string fileName)
    {
        if (VmConsolePreferences == null || !VmConsolePreferences.Values.Any(p =>
                p != null && string.Equals(p.CustomOsIcon, fileName, StringComparison.OrdinalIgnoreCase)))
            return this;
        var map = CloneVmPreferences();
        foreach (var key in map.Keys.ToList())
        {
            if (string.Equals(map[key].CustomOsIcon, fileName, StringComparison.OrdinalIgnoreCase))
                map[key] = map[key] with { CustomOsIcon = null };
        }
        return this with { VmConsolePreferences = NormalizeVmConsolePreferences(map, allowExternal: true) };
    }

    internal AppearanceSettings WithVmConsoleAspectLocked(Guid vmId, bool locked)
    {
        if (vmId == Guid.Empty) return this;
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.AspectLocked == locked) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { AspectLocked = locked };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmConsoleLastDisplaySize(Guid vmId, int width, int height)
    {
        if (vmId == Guid.Empty || width <= 0 || height <= 0) return this;
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.LastDisplayWidth == width && current.LastDisplayHeight == height)
            return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { LastDisplayWidth = width, LastDisplayHeight = height };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmConsoleAudioMuted(Guid vmId, bool muted)
    {
        if (vmId == Guid.Empty) return this;
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.AudioMuted == muted) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { AudioMuted = muted };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmConsoleMicrophoneEnabled(Guid vmId, bool enabled)
    {
        if (vmId == Guid.Empty) return this;
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.MicrophoneEnabled == enabled) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { MicrophoneEnabled = enabled };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmAutoOpenConsole(Guid vmId, bool enabled)
    {
        if (vmId == Guid.Empty) return this with { AutoOpenConsole = enabled };
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.AutoOpenConsole == enabled) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { AutoOpenConsole = enabled };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmDefaultConsoleSession(Guid vmId, ConsoleSessionMode mode)
    {
        if (!Enum.IsDefined(mode)) mode = ConsoleSessionMode.RdpBasic;
        if (vmId == Guid.Empty) return this with { DefaultConsoleSession = mode };
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.DefaultConsoleSession == mode) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { DefaultConsoleSession = mode };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmEnhancedQuality(Guid vmId, ConsoleEnhancedQuality quality)
    {
        if (!Enum.IsDefined(quality)) quality = ConsoleEnhancedQuality.Balanced;
        if (vmId == Guid.Empty) return this with { EnhancedQuality = quality };
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.EnhancedQuality == quality) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { EnhancedQuality = quality };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithoutExternalConsoleDefaults()
    {
        var globalMode = DefaultConsoleSession == ConsoleSessionMode.External ? ConsoleSessionMode.RdpBasic : DefaultConsoleSession;
        var map = NormalizeVmConsolePreferences(VmConsolePreferences, allowExternal: false);
        return this with { DefaultConsoleSession = globalMode, VmConsolePreferences = map };
    }

    internal static Dictionary<string, VmConsolePreference>? NormalizeVmConsolePreferences(
        Dictionary<string, VmConsolePreference>? source,
        bool allowExternal)
    {
        if (source == null || source.Count == 0) return null;
        Dictionary<string, VmConsolePreference>? result = null;
        foreach (var (rawKey, rawValue) in source)
        {
            if (rawValue == null || !Guid.TryParse(rawKey, out var vmId) || vmId == Guid.Empty) continue;
            ConsoleSessionMode? mode = rawValue.DefaultConsoleSession is { } m && Enum.IsDefined(m)
                ? (!allowExternal && m == ConsoleSessionMode.External ? ConsoleSessionMode.RdpBasic : m)
                : null;
            ConsoleEnhancedQuality? quality = rawValue.EnhancedQuality is { } q && Enum.IsDefined(q) ? q : null;
            bool hasLastSize = rawValue.LastDisplayWidth is > 0 && rawValue.LastDisplayHeight is > 0;
            // Console window state (resolution, zoom, session, theme, bounds): keep every valid value.
            bool hasFixedSize = rawValue.DisplayWidth is > 0 && rawValue.DisplayHeight is > 0;
            int? zoom = rawValue.Zoom is >= 0 and <= 400 ? rawValue.Zoom : null;
            ConsoleSessionMode? lastSession = rawValue.LastConsoleSession is { } ls && Enum.IsDefined(ls)
                ? (!allowExternal && ls == ConsoleSessionMode.External ? ConsoleSessionMode.RdpBasic : ls)
                : null;
            string? windowTheme = rawValue.WindowTheme is "Light" or "Dark" ? rawValue.WindowTheme : null;
            string? customOsIcon = ExHyperV.App.UI.Shared.CustomOsIcons.IsStoredFileName(rawValue.CustomOsIcon) ? rawValue.CustomOsIcon : null;
            bool hasBounds = rawValue.WindowX.HasValue && rawValue.WindowY.HasValue &&
                rawValue.WindowWidth is > 0 && rawValue.WindowHeight is > 0;
            if (!rawValue.AutoOpenConsole.HasValue && !mode.HasValue && !quality.HasValue &&
                !rawValue.AudioMuted.HasValue && !rawValue.MicrophoneEnabled.HasValue &&
                !rawValue.AspectLocked.HasValue && !hasLastSize &&
                !rawValue.DisplayAuto.HasValue && !hasFixedSize && !zoom.HasValue && !lastSession.HasValue &&
                windowTheme == null && !hasBounds && !rawValue.WindowMaximized.HasValue && customOsIcon == null) continue;
            result ??= new Dictionary<string, VmConsolePreference>(StringComparer.OrdinalIgnoreCase);
            result[FormatVmPreferenceKey(vmId)] = new VmConsolePreference
            {
                AutoOpenConsole = rawValue.AutoOpenConsole,
                DefaultConsoleSession = mode,
                EnhancedQuality = quality,
                AudioMuted = rawValue.AudioMuted,
                MicrophoneEnabled = rawValue.MicrophoneEnabled,
                AspectLocked = rawValue.AspectLocked,
                LastDisplayWidth = hasLastSize ? rawValue.LastDisplayWidth : null,
                LastDisplayHeight = hasLastSize ? rawValue.LastDisplayHeight : null,
                DisplayAuto = rawValue.DisplayAuto,
                DisplayWidth = hasFixedSize ? rawValue.DisplayWidth : null,
                DisplayHeight = hasFixedSize ? rawValue.DisplayHeight : null,
                Zoom = zoom,
                LastConsoleSession = lastSession,
                WindowTheme = windowTheme,
                WindowX = hasBounds ? rawValue.WindowX : null,
                WindowY = hasBounds ? rawValue.WindowY : null,
                WindowWidth = hasBounds ? rawValue.WindowWidth : null,
                WindowHeight = hasBounds ? rawValue.WindowHeight : null,
                WindowMaximized = rawValue.WindowMaximized,
                CustomOsIcon = customOsIcon
            };
        }
        return result;
    }

    private bool TryGetVmConsolePreference(Guid vmId, out VmConsolePreference preference)
    {
        preference = null!;
        if (VmConsolePreferences == null || VmConsolePreferences.Count == 0) return false;
        string key = FormatVmPreferenceKey(vmId);
        if (VmConsolePreferences.TryGetValue(key, out var exact) && exact != null)
        {
            preference = exact;
            return true;
        }
        foreach (var (entryKey, entryValue) in VmConsolePreferences)
        {
            if (entryValue != null && Guid.TryParse(entryKey, out var parsed) && parsed == vmId)
            {
                preference = entryValue;
                return true;
            }
        }
        return false;
    }

    private Dictionary<string, VmConsolePreference> CloneVmPreferences()
        => NormalizeVmConsolePreferences(VmConsolePreferences, allowExternal: true)
            ?? new Dictionary<string, VmConsolePreference>(StringComparer.OrdinalIgnoreCase);
}
