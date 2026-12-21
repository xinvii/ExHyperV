using System.Text.Json;
using ExHyperV.App;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

// Console options kept per VM in appearance.json across app restarts, and where a saved window reopens.
[TestClass, TestCategory("Regression")]
public sealed class ConsolePreferencePersistenceTests
{
    private static readonly ConsoleWindowRect Primary = new(0, 0, 1920, 1040);
    private static readonly ConsoleWindowRect Right = new(1920, 0, 1920 + 2560, 1400);

    private static AppearanceSettings RoundTrip(AppearanceSettings settings)
    {
        var type = DesktopJson.Default.AppearanceSettings;
        return JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, type), type)!;
    }

    [TestMethod]
    public void ConsoleWindowStateRoundTripsPerVm()
    {
        var vmA = Guid.NewGuid();
        var vmB = Guid.NewGuid();
        var next = new AppearanceSettings().WithVmConsole(vmA, p => p with
        {
            DisplayAuto = false,
            DisplayWidth = 2560,
            DisplayHeight = 1440,
            Zoom = 150,
            LastConsoleSession = ConsoleSessionMode.RdpEnhanced,
            WindowTheme = "Light",
            WindowX = -1200,
            WindowY = 80,
            WindowWidth = 1100,
            WindowHeight = 700,
            WindowMaximized = true
        });

        var saved = RoundTrip(next).GetVmConsolePreference(vmA);
        Assert.AreEqual(false, saved.DisplayAuto);
        Assert.AreEqual(2560, saved.DisplayWidth);
        Assert.AreEqual(1440, saved.DisplayHeight);
        Assert.AreEqual(150, saved.Zoom);
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, saved.LastConsoleSession);
        Assert.AreEqual("Light", saved.WindowTheme);
        Assert.AreEqual((-1200, 80, 1100, 700), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight));
        Assert.AreEqual(true, saved.WindowMaximized);
        Assert.AreEqual(new VmConsolePreference(), RoundTrip(next).GetVmConsolePreference(vmB));
    }

    // Regression: the load-time normalisation (and the copy made on every per-VM write) only kept the
    // original eight fields, so resolution, zoom, session, theme and bounds were lost after a restart.
    [TestMethod]
    public void ConsoleWindowStateSurvivesLoadNormalisationAndOtherVmWrites()
    {
        var vmA = Guid.NewGuid();
        var vmB = Guid.NewGuid();
        var expected = new VmConsolePreference
        {
            DisplayAuto = false,
            DisplayWidth = 2560,
            DisplayHeight = 1440,
            Zoom = 150,
            LastConsoleSession = ConsoleSessionMode.RdpEnhanced,
            WindowTheme = "Light",
            WindowX = -1200,
            WindowY = 80,
            WindowWidth = 1100,
            WindowHeight = 700,
            WindowMaximized = true
        };
        var written = new AppearanceSettings().WithVmConsole(vmA, _ => expected);

        // What AppearanceSettings.Load applies to the file's map.
        var loaded = RoundTrip(written);
        loaded = loaded with
        {
            VmConsolePreferences = AppearanceSettings.NormalizeVmConsolePreferences(loaded.VmConsolePreferences, allowExternal: true)
        };
        Assert.AreEqual(expected, loaded.GetVmConsolePreference(vmA));

        // Saving another VM's options copies the whole map; vmA must keep its state.
        var afterOther = loaded.WithVmConsoleAspectLocked(vmB, true).WithVmConsole(vmB, p => p with { WindowTheme = "Dark" });
        Assert.AreEqual(expected, RoundTrip(afterOther).GetVmConsolePreference(vmA));

        // An entry holding only console window state is kept; invalid values are dropped.
        var onlyTheme = new AppearanceSettings().WithVmConsole(vmA, p => p with { WindowTheme = "Dark", Zoom = 999, LastConsoleSession = (ConsoleSessionMode)42 });
        var normalised = AppearanceSettings.NormalizeVmConsolePreferences(onlyTheme.VmConsolePreferences, allowExternal: true);
        Assert.IsNotNull(normalised);
        var kept = normalised.Values.Single();
        Assert.AreEqual("Dark", kept.WindowTheme);
        Assert.IsNull(kept.Zoom);
        Assert.IsNull(kept.LastConsoleSession);
    }

    [TestMethod]
    public void CapsulePinStateRoundTrips()
    {
        Assert.IsFalse(new AppearanceSettings().ConsoleCapsuleUnpinned);
        Assert.IsTrue(RoundTrip(new AppearanceSettings() with { ConsoleCapsuleUnpinned = true }).ConsoleCapsuleUnpinned);
    }

    // 个性化: text / icon opacity 20-100 %, background 0-100 % (both off, 70 %), reveal delay 0-3 s (on, 1 s).
    [TestMethod]
    public void PersonalizationDefaults()
    {
        var d = new AppearanceSettings();
        Assert.IsFalse(d.TextOpacityEnabled);
        Assert.AreEqual(70, d.TextOpacityPercent);
        Assert.AreEqual(1.0, d.ConsoleTextOpacityFactor);
        Assert.IsFalse(d.BackgroundOpacityEnabled);
        Assert.AreEqual(70, d.BackgroundOpacityPercent);
        Assert.AreEqual(1.0, d.ConsoleBackgroundOpacityFactor);
        Assert.IsTrue(d.ConsoleRevealDelayOn);
        Assert.AreEqual(TimeSpan.FromSeconds(1), d.ConsoleRevealDelay);
    }

    [TestMethod]
    public void PersonalizationRoundTripsAndValueIsKeptWhileOff()
    {
        var on = RoundTrip(new AppearanceSettings() with
        {
            ConsoleTextOpacityOn = true, ConsoleTextOpacity = 45,
            ConsoleBackgroundOpacityOn = true, ConsoleBackgroundOpacity = 0,
            ConsoleRevealDelayOn = true, ConsoleRevealDelayTenths = 25
        });
        Assert.AreEqual(0.45, on.ConsoleTextOpacityFactor, 1e-9);
        Assert.AreEqual(0.0, on.ConsoleBackgroundOpacityFactor, 1e-9);
        Assert.AreEqual(TimeSpan.FromMilliseconds(2500), on.ConsoleRevealDelay);

        var off = RoundTrip(on with { ConsoleTextOpacityOn = false, ConsoleBackgroundOpacityOn = false, ConsoleRevealDelayOn = false });
        Assert.AreEqual(1.0, off.ConsoleTextOpacityFactor);
        Assert.AreEqual(1.0, off.ConsoleBackgroundOpacityFactor);
        Assert.AreEqual(TimeSpan.Zero, off.ConsoleRevealDelay);
        Assert.AreEqual(45, off.TextOpacityPercent);
        Assert.AreEqual(0, off.BackgroundOpacityPercent);
        Assert.AreEqual(25, off.RevealDelayTenths);
    }

    [TestMethod]
    public void PersonalizationSwitchesDefaultAndRoundTrip()
    {
        var d = new AppearanceSettings();
        Assert.IsTrue(d.ConsoleTextOpacityOnVmIcon);
        Assert.IsTrue(d.ConsoleShowVmIcon);
        Assert.IsFalse(d.ConsoleCaptionButtonsLeft);
        Assert.IsFalse(d.ConsoleFpsOverlay);
        // A file from before these switches keeps the defaults.
        var old = JsonSerializer.Deserialize("{\"ConsoleTextOpacityOn\":true}", DesktopJson.Default.AppearanceSettings)!;
        Assert.IsTrue(old.ConsoleTextOpacityOnVmIcon);
        Assert.IsTrue(old.ConsoleShowVmIcon);
        Assert.IsFalse(old.ConsoleCaptionButtonsLeft);
        Assert.IsFalse(old.ConsoleFpsOverlay);

        var saved = RoundTrip(d with { ConsoleTextOpacityOnVmIcon = false, ConsoleShowVmIcon = false, ConsoleCaptionButtonsLeft = true, ConsoleFpsOverlay = true });
        Assert.IsFalse(saved.ConsoleTextOpacityOnVmIcon);
        Assert.IsFalse(saved.ConsoleShowVmIcon);
        Assert.IsTrue(saved.ConsoleCaptionButtonsLeft);
        Assert.IsTrue(saved.ConsoleFpsOverlay);
    }

    [TestMethod]
    public void VmIconOpacityFollowsTextOnlyWhileApplied()
    {
        var on = new AppearanceSettings() with { ConsoleTextOpacityOn = true, ConsoleTextOpacity = 40 };
        Assert.AreEqual(0.4, on.ConsoleVmIconOpacityFactor, 1e-9);
        Assert.AreEqual(1.0, (on with { ConsoleTextOpacityOnVmIcon = false }).ConsoleVmIconOpacityFactor);
        Assert.AreEqual(1.0, (on with { ConsoleTextOpacityOn = false }).ConsoleVmIconOpacityFactor);
    }

    [TestMethod]
    public void EnhancedQualityItemIsHiddenUntilChosenAndPersists()
    {
        const ConsoleTitleBarItems quality = ConsoleTitleBarItems.EnhancedQuality;
        var d = new AppearanceSettings();
        Assert.IsFalse(d.TitleBarItems.HasFlag(quality));
        Assert.IsFalse(d.FullscreenBarItems.HasFlag(ConsoleFullscreenBarItems.EnhancedQuality));
        Assert.IsTrue(d.TitleBarItems.HasFlag(ConsoleTitleBarItems.AspectLock));
        // A mask saved before the item existed leaves it hidden.
        Assert.IsFalse((d with { ConsoleTitleBarMask = 0xFFF }).TitleBarItems.HasFlag(quality));

        var saved = RoundTrip(d with
        {
            ConsoleTitleBarMask = (int)(d.TitleBarItems | quality) | AppearanceSettings.TitleBarMaskV2,
            ConsoleFullscreenBarMask = (int)(d.FullscreenBarItems | ConsoleFullscreenBarItems.EnhancedQuality)
        });
        Assert.IsTrue(saved.TitleBarItems.HasFlag(quality));
        Assert.IsTrue(saved.FullscreenBarItems.HasFlag(ConsoleFullscreenBarItems.EnhancedQuality));
    }

    [TestMethod]
    public void EnhancedQualityItemGoesAfterSessionModeInSavedOrders()
    {
        const ConsoleTitleBarItems session = ConsoleTitleBarItems.SessionMode, quality = ConsoleTitleBarItems.EnhancedQuality;
        CollectionAssert.AreEqual(ConsoleBarOrder.Title, ConsoleBarOrder.Parse(null, ConsoleBarOrder.Title));
        CollectionAssert.AreEqual(ConsoleBarOrder.Capsule, ConsoleBarOrder.Parse(null, ConsoleBarOrder.Capsule));
        var old = ConsoleBarOrder.Parse("Fps,SessionMode,Theme,Power,VmName,Resolution,Zoom,Audio,Mic,Sas,AspectLock,Screenshot", ConsoleBarOrder.Title);
        CollectionAssert.AreEqual(new[] { ConsoleTitleBarItems.Fps, session, quality, ConsoleTitleBarItems.Theme }, old.Take(4).ToArray());
        Assert.AreEqual(ConsoleBarOrder.Title.Length, old.Distinct().Count());
        // Once placed by hand it stays there.
        Assert.AreEqual(quality, ConsoleBarOrder.Parse("EnhancedQuality,VmName,Fps,SessionMode", ConsoleBarOrder.Title)[0]);
    }

    [TestMethod]
    public void PersonalizeRowGoesLastUntilMovedAndIsNeverABarItem()
    {
        const ConsoleTitleBarItems personalize = ConsoleTitleBarItems.Personalize;
        foreach (var saved in new[] { null, "Fps,Sas", "VmName,Power,Resolution,Zoom,SessionMode,EnhancedQuality,Audio,Mic,Sas,AspectLock,Screenshot,Fps,Theme" })
        {
            Assert.AreEqual(personalize, ConsoleBarOrder.Parse(saved, ConsoleBarOrder.Title)[^1]);
            Assert.AreEqual(personalize, ConsoleBarOrder.Parse(saved, ConsoleBarOrder.Capsule)[^1]);
        }
        string moved = string.Join(",", ConsoleBarOrder.Title.Where(i => i != personalize).Prepend(personalize));
        Assert.AreEqual(moved, string.Join(",", ConsoleBarOrder.Parse(moved, ConsoleBarOrder.Title)));
        Assert.IsFalse(ConsoleTitleBarItems.All.HasFlag(personalize));
    }

    [TestMethod]
    public void PersonalizationValuesAreClamped()
    {
        var low = new AppearanceSettings() with
        {
            ConsoleTextOpacityOn = true, ConsoleTextOpacity = 5,
            ConsoleBackgroundOpacityOn = true, ConsoleBackgroundOpacity = -10,
            ConsoleRevealDelayTenths = -3
        };
        Assert.AreEqual(20, low.TextOpacityPercent);
        Assert.AreEqual(0, low.BackgroundOpacityPercent);
        Assert.AreEqual(TimeSpan.Zero, low.ConsoleRevealDelay);
        var high = low with { ConsoleTextOpacity = 300, ConsoleBackgroundOpacity = 101, ConsoleRevealDelayTenths = 99 };
        Assert.AreEqual(100, high.TextOpacityPercent);
        Assert.AreEqual(100, high.BackgroundOpacityPercent);
        Assert.AreEqual(TimeSpan.FromSeconds(3), high.ConsoleRevealDelay);
    }

    // The older 低对比度 UI (everything at 70 %) becomes both opacity switches on at 70 %.
    [TestMethod]
    public void LowContrastSettingMigratesToBothOpacities()
    {
        const string json = "{\"ConsoleLowContrastBar\":true}";
        var loaded = JsonSerializer.Deserialize(json, DesktopJson.Default.AppearanceSettings)!;
        Assert.AreEqual(0.7, loaded.ConsoleTextOpacityFactor, 1e-9);
        Assert.AreEqual(0.7, loaded.ConsoleBackgroundOpacityFactor, 1e-9);
        Assert.IsTrue(loaded.ConsoleRevealDelayOn);
        // An explicit switch wins over the old setting.
        Assert.AreEqual(1.0, (loaded with { ConsoleTextOpacityOn = false }).ConsoleTextOpacityFactor);
        var plain = JsonSerializer.Deserialize("{}", DesktopJson.Default.AppearanceSettings)!;
        Assert.AreEqual(1.0, plain.ConsoleTextOpacityFactor);
        Assert.AreEqual(TimeSpan.FromSeconds(1), plain.ConsoleRevealDelay);
    }

    [TestMethod]
    public void UnchangedConsoleStateDoesNotCreateNewSettings()
    {
        var vm = Guid.NewGuid();
        var next = new AppearanceSettings().WithVmConsole(vm, p => p with { Zoom = 0, DisplayAuto = true });
        Assert.AreSame(next, next.WithVmConsole(vm, p => p with { Zoom = 0, DisplayAuto = true }));
        Assert.AreSame(next, next.WithVmConsole(Guid.Empty, p => p with { Zoom = 200 }));
        // Other options of the same VM stay as they were.
        var locked = next.WithVmConsoleAspectLocked(vm, true).WithVmConsole(vm, p => p with { WindowTheme = "Dark" });
        Assert.IsTrue(locked.GetConsoleAspectLocked(vm));
        Assert.AreEqual(0, locked.GetVmConsolePreference(vm).Zoom);
    }

    [TestMethod]
    public void SettingsFileWithoutConsoleWindowStateStillLoads()
    {
        var vm = Guid.NewGuid();
        string legacy = $$"""
            { "VmConsolePreferences": { "{{vm:D}}": { "AspectLocked": true, "AudioMuted": true, "LastDisplayWidth": 1920, "LastDisplayHeight": 1080 } } }
            """;
        var settings = JsonSerializer.Deserialize(legacy, DesktopJson.Default.AppearanceSettings)!;
        Assert.IsTrue(settings.GetConsoleAspectLocked(vm));
        Assert.IsTrue(settings.GetConsoleAudioMuted(vm));
        Assert.AreEqual((1920, 1080), settings.GetConsoleLastDisplaySize(vm));
        var pref = settings.GetVmConsolePreference(vm);
        Assert.IsNull(pref.DisplayAuto);
        Assert.IsNull(pref.Zoom);
        Assert.IsNull(pref.LastConsoleSession);
        Assert.IsNull(pref.WindowTheme);
        Assert.IsNull(pref.WindowX);
        Assert.IsNull(pref.WindowMaximized);
    }

    [TestMethod]
    public void VisibleSavedBoundsAreKept()
    {
        var saved = new ConsoleWindowRect(2100, 200, 2100 + 1200, 200 + 800);
        Assert.AreEqual(saved, ConsoleWindowPlacement.Fit(saved, [Primary, Right]));
    }

    [TestMethod]
    public void BoundsOnARemovedMonitorMoveToThePrimaryCentre()
    {
        var saved = new ConsoleWindowRect(2100, 200, 2100 + 1200, 200 + 800);
        var fitted = ConsoleWindowPlacement.Fit(saved, [Primary]);
        Assert.AreEqual(new ConsoleWindowRect(360, 120, 360 + 1200, 120 + 800), fitted);
    }

    [TestMethod]
    public void BoundsLargerThanTheScreenShrinkIntoIt()
    {
        var saved = new ConsoleWindowRect(100, 50, 100 + 2500, 50 + 1500);
        var fitted = ConsoleWindowPlacement.Fit(saved, [Primary]);
        Assert.AreEqual(Primary, fitted);
    }

    [TestMethod]
    public void PartlyOffScreenBoundsAreNudgedBackOnScreen()
    {
        // Title strip still reachable on the primary screen, the rest hangs off the bottom right.
        var saved = new ConsoleWindowRect(1500, 900, 1500 + 1000, 900 + 600);
        var fitted = ConsoleWindowPlacement.Fit(saved, [Primary]);
        Assert.AreEqual(new ConsoleWindowRect(920, 440, 1920, 1040), fitted);
        // Only a sliver of the title strip on screen counts as lost: centred instead.
        var sliver = new ConsoleWindowRect(1880, 300, 1880 + 1000, 300 + 600);
        Assert.AreEqual(new ConsoleWindowRect(460, 220, 1460, 820), ConsoleWindowPlacement.Fit(sliver, [Primary]));
    }

    [TestMethod]
    public void BoundsAboveTheScreenTopAreCentred()
    {
        var saved = new ConsoleWindowRect(300, -700, 300 + 1000, -700 + 600);
        Assert.AreEqual(new ConsoleWindowRect(460, 220, 1460, 820), ConsoleWindowPlacement.Fit(saved, [Primary]));
    }

    [TestMethod]
    public void LockedHeightMatchesThePictureRatio()
    {
        // 16 px side borders, 40 px title strip and bottom border: viewport 1280 x 720.
        Assert.AreEqual(760, ConsoleWindowPlacement.LockedHeight(1296, 16, 40, 16.0 / 9, int.MaxValue));
        Assert.AreEqual(500, ConsoleWindowPlacement.LockedHeight(1296, 16, 40, 16.0 / 9, 500));
        Assert.AreEqual(900, ConsoleWindowPlacement.LockedHeight(1296, 16, 40, 0, 900));
    }
}
