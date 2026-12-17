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
    public void CapsulePinAndRevealDelayRoundTrip()
    {
        Assert.IsFalse(new AppearanceSettings().ConsoleCapsuleUnpinned);
        Assert.IsTrue(RoundTrip(new AppearanceSettings() with { ConsoleCapsuleUnpinned = true }).ConsoleCapsuleUnpinned);
        Assert.IsFalse(new AppearanceSettings().ConsoleCapsuleRevealDelay);
        Assert.IsTrue(RoundTrip(new AppearanceSettings() with { ConsoleCapsuleRevealDelay = true }).ConsoleCapsuleRevealDelay);
        Assert.AreEqual(TimeSpan.FromSeconds(3), AppearanceSettings.CapsuleRevealDelayDuration);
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
