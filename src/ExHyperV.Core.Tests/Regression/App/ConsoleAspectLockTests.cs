using System.Text.Json;
using ExHyperV.App;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using P = ExHyperV.App.UI.Pages.VirtualMachines.Console.ConsoleAspectLockPolicy;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class ConsoleAspectLockTests
{
    // 16:9 picture, 16 px side borders, 8 px bottom border + 32 px title strip (100% scale).
    private static readonly ConsoleAspectGeometry Wide = new(16.0 / 9, 16, 40, 760, 440, 3840, 2100);

    private static (int W, int H) View(ConsoleWindowRect r, ConsoleAspectGeometry g) => (r.Width - g.ChromeWidth, r.Height - g.ChromeHeight);

    private static void AssertRatio(ConsoleWindowRect r, ConsoleAspectGeometry g)
    {
        var (w, h) = View(r, g);
        Assert.AreEqual(g.Ratio, (double)w / h, 0.01, $"viewport {w}x{h}");
    }

    [TestMethod]
    public void RightEdgeKeepsLeftTopAndAdjustsHeight()
    {
        var r = P.Adjust(new ConsoleWindowRect(100, 100, 100 + 1296, 100 + 600), P.Right, Wide);
        Assert.AreEqual(100, r.Left);
        Assert.AreEqual(100, r.Top);
        Assert.AreEqual((1280, 720), View(r, Wide));
    }

    [TestMethod]
    public void LeftEdgeKeepsRightEdge()
    {
        var r = P.Adjust(new ConsoleWindowRect(50, 100, 1346, 700), P.Left, Wide);
        Assert.AreEqual(1346, r.Right);
        Assert.AreEqual(100, r.Top);
        AssertRatio(r, Wide);
    }

    [TestMethod]
    public void TopAndBottomEdgesDriveWidthFromHeight()
    {
        var bottom = P.Adjust(new ConsoleWindowRect(0, 0, 1000, 40 + 900), P.Bottom, Wide);
        Assert.AreEqual((1600, 900), View(bottom, Wide));
        Assert.AreEqual(0, bottom.Left);

        var top = P.Adjust(new ConsoleWindowRect(0, 60, 1000, 1000), P.Top, Wide);
        Assert.AreEqual(1000, top.Bottom);
        Assert.AreEqual(0, top.Left);
        AssertRatio(top, Wide);
    }

    [TestMethod]
    public void CornersAnchorTheOppositeCorner()
    {
        var start = new ConsoleWindowRect(200, 200, 1400, 900);
        foreach (var (edge, anchorRight, anchorBottom) in new[]
                 {
                     (P.TopLeft, true, true), (P.TopRight, false, true),
                     (P.BottomLeft, true, false), (P.BottomRight, false, false)
                 })
        {
            var r = P.Adjust(start, edge, Wide);
            AssertRatio(r, Wide);
            if (anchorRight) Assert.AreEqual(start.Right, r.Right, $"edge {edge}");
            else Assert.AreEqual(start.Left, r.Left, $"edge {edge}");
            if (anchorBottom) Assert.AreEqual(start.Bottom, r.Bottom, $"edge {edge}");
            else Assert.AreEqual(start.Top, r.Top, $"edge {edge}");
        }
    }

    [TestMethod]
    public void CornerFollowsTheLargerViewport()
    {
        // Width asks for 1280x720, height asks for 1600x900: the corner takes the larger one.
        var r = P.Adjust(new ConsoleWindowRect(0, 0, 1296, 940), P.BottomRight, Wide);
        Assert.AreEqual((1600, 900), View(r, Wide));
    }

    [TestMethod]
    public void MinimumAndWorkAreaClampKeepTheRatio()
    {
        var small = P.Adjust(new ConsoleWindowRect(0, 0, 300, 200), P.BottomRight, Wide);
        Assert.IsTrue(small.Width >= Wide.MinWidth && small.Height >= Wide.MinHeight);
        AssertRatio(small, Wide);

        var narrowScreen = Wide with { MaxWidth = 1936, MaxHeight = 1040 };
        var big = P.Adjust(new ConsoleWindowRect(0, 0, 4000, 3000), P.BottomRight, narrowScreen);
        Assert.IsTrue(big.Width <= narrowScreen.MaxWidth && big.Height <= narrowScreen.MaxHeight);
        AssertRatio(big, narrowScreen);
    }

    [TestMethod]
    public void HighDpiChromeAndPortraitRatio()
    {
        // 150% scale: 24 px borders, 12 + 48 px title; 3:4 portrait guest.
        var g = new ConsoleAspectGeometry(0.75, 24, 60, 1140, 660, 3840, 2100);
        var r = P.Adjust(new ConsoleWindowRect(0, 0, 1224, 1500), P.Right, g);
        Assert.AreEqual((1200, 1600), View(r, g));
    }

    [TestMethod]
    public void InvalidInputLeavesTheRectangleAlone()
    {
        var rect = new ConsoleWindowRect(10, 20, 900, 700);
        Assert.AreEqual(rect, P.Adjust(rect, 0, Wide));
        Assert.AreEqual(rect, P.Adjust(rect, 9, Wide));
        Assert.AreEqual(rect, P.Adjust(rect, P.Right, Wide with { Ratio = 0 }));
    }

    [TestMethod]
    public void AspectLockAndLastDisplaySizePersistPerVm()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        var vmA = Guid.NewGuid();
        var vmB = Guid.NewGuid();
        var prefs = new AppearanceSettings();
        Assert.IsFalse(prefs.GetConsoleAspectLocked(vmA));
        Assert.IsNull(prefs.GetConsoleLastDisplaySize(vmA));

        var next = prefs.WithVmConsoleAspectLocked(vmA, true).WithVmConsoleLastDisplaySize(vmA, 2560, 1440);
        Assert.AreSame(next, next.WithVmConsoleAspectLocked(vmA, true));
        Assert.AreSame(next, next.WithVmConsoleLastDisplaySize(vmA, 2560, 1440));
        Assert.AreSame(next, next.WithVmConsoleLastDisplaySize(vmB, 0, 1080));

        var roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(next, type), type)!;
        Assert.IsTrue(roundTrip.GetConsoleAspectLocked(vmA));
        Assert.AreEqual((2560, 1440), roundTrip.GetConsoleLastDisplaySize(vmA));
        Assert.IsFalse(roundTrip.GetConsoleAspectLocked(vmB));
        Assert.IsNull(roundTrip.GetConsoleLastDisplaySize(vmB));
    }
}
