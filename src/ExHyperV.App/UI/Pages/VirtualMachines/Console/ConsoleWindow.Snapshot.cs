using System.Runtime.InteropServices;
#if DEBUG
using System.Runtime.InteropServices.WindowsRuntime;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

#if DEBUG
public sealed partial class ConsoleWindow
{
    private bool isDebugSnapshotInstance;

    internal FrameworkElement DebugSnapshotRoot => Root;

    internal static async Task<ConsoleWindow> CreateDebugSnapshotWindowAsync(ElementTheme? theme)
    {
        var dummyVm = new VmListItem(
            new Guid("b3880814-dc25-4902-81a6-cd583543441b"),
            "Windows 11 Dev",
            VmState.Running,
            "02:18:45")
        {
            OsIconName = "Windows"
        };

        var win = new ConsoleWindow(dummyVm) { isDebugSnapshotInstance = true };
        if (theme is { } explicitTheme)
            win.Root.RequestedTheme = explicitTheme;
        win.AppWindow.Resize(new SizeInt32(1040, 680));
        win.Activate();
        await Task.Delay(180);
        double scale = win.Root.XamlRoot?.RasterizationScale ?? 1.0;
        win.AppWindow.Resize(new SizeInt32(
            Math.Max(640, (int)Math.Round(1040 * scale)),
            Math.Max(480, (int)Math.Round(680 * scale))));
        await Task.Delay(100);
        if (Environment.GetEnvironmentVariable("EXHYPERV_PROBE_MAXIMIZE") == "1")
        {
            win.windowed.Maximize();
            await Task.Delay(400);
        }
        return win;
    }

    internal async Task ApplyDebugSnapshotStageAsync(string stage, ElementTheme? theme)
    {
        if (theme is { } explicitTheme)
            Root.RequestedTheme = explicitTheme;

        capsuleTimer.Stop();
        fpsTimer.Stop();
        manualHandshake.Stop();
        firstFrameTimer.Stop();

        TitleStrip.Visibility = Visibility.Visible;
        Capsule.Visibility = Visibility.Collapsed;
        Notice.Hide();
        Screen.Visibility = Visibility.Collapsed;
        GpuScreen.Visibility = Visibility.Collapsed;

        string key = stage.ToLowerInvariant();
        ClearLauncher();
        if (key == "console-apps-switching")
        {
            powerState = VmState.Running;
            appCatalogBusy = true;
            ShowSwitchFreeze(CreateDebugConsoleFrameBitmap(960, 540));
            SetView(View.AppSession);
            if (SwitchFreeze.Source == null || SwitchSpinner.IsActive || PageContent.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Switching must preserve the desktop before the spinner delay.");
            await Task.Delay(520);
            if (!SwitchSpinner.IsActive || SwitchOverlay.Visibility != Visibility.Visible ||
                !SessionMode.IsEnabled || TitleStrip.Visibility != Visibility.Visible)
                throw new InvalidOperationException("App loading must use the interactive console switch overlay.");
            DisplayApps(new[] { new Backend.ConsoleGuestApp("test", "test", null) });
            await Task.Delay(450);
            if (switchFreezeActive || SwitchSpinner.IsActive || SwitchFreeze.Source != null ||
                PageContent.Visibility != Visibility.Visible || !AppsSearch.IsEnabled)
                throw new InvalidOperationException("The first app batch must reveal the launcher and release the previous frame.");

            // Capture the same overlay without a video source for a reproducible reference.
            ClearLauncher();
            appCatalogBusy = true;
            ShowSwitchFreeze(null);
            Render();
            await Task.Delay(700);
            if (!SwitchSpinner.IsActive || SwitchConnectingText.Text != L10n.Get("Console_Connecting"))
                throw new InvalidOperationException("No-frame fallback must show the connecting animation.");
            return;
        }
        if (key is "console-apps" or "console-apps-filtered" or "console-apps-empty" or "console-apps-opening" or "console-apps-shortcut-menu")
        {
            powerState = VmState.Running;
            if (key == "console-apps-opening") VerifyAppModeNavigation();
            view = View.AppSession;
            liveSize = null;
            string[] sample = ["计算器", "记事本", "画图", "截图工具", "文件资源管理器", "设置", "时钟", "照片",
                "Microsoft Edge", "Microsoft Store", "Microsoft To Do", "便笺", "控制面板", "任务管理器", "终端", "相机"];
            if (key == "console-apps-opening") sample[^1] = "录音机";
            var apps = sample.Select(name => new Backend.ConsoleGuestApp(name, name, null)).ToArray();
            DisplayApps(apps);
            AppsSearch.Text = key switch { "console-apps-filtered" => "Microsoft", "console-apps-empty" => "xyzxyz", _ => "" };
            FilterApps();
            Render();
            if (key == "console-apps-opening")
            {
                // Exercise the same tile launch and render paths without connecting
                // a VM or invoking the Windows credentials dialog in a snapshot.
                debugLaunchAppOverride = app =>
                {
                    appLaunchQueue.Begin(app);
                };
                LaunchApp(apps[^1]);
                Render();
                await Task.Delay(500);
                var activeTile = appTiles[^1];
                if (debugLaunchAppOverride != null || PageContent.Visibility != Visibility.Visible ||
                    TitleStrip.Visibility != Visibility.Visible || !SessionMode.IsEnabled ||
                    SessionModeLabel.Text != L10n.Get("Settings_AppSession") ||
                    Overlay.Visibility == Visibility.Visible || AppTiles.Children.Count != apps.Length ||
                    !AppsSearch.IsEnabled || Notice.Visibility == Visibility.Visible ||
                    !activeTile.IsLaunching || !activeTile.Spinner.IsActive ||
                    activeTile.Spinner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Opening a guest app must show the tile dots ring without bottom notice text.");
                appLaunchQueue.Clear();
                Notice.Hide();
            }
            else if (key == "console-apps-shortcut-menu" && appTiles.Count > 2)
            {
                Activate();
                Root.UpdateLayout();
                var target = appTiles[2];
                target.IsHovered = true;
                target.MenuOpen = true;
                target.SyncShortcutVisibility();
                target.Tile.Background = SelectedFill;
                Root.UpdateLayout();
                var menuTheme = theme ?? Root.ActualTheme;
                var panel = BuildCompactMenuPanel(BuildAppShortcutOptions(target.App), theme: menuTheme);
                var card = new Border
                {
                    RequestedTheme = menuTheme,
                    Background = new SolidColorBrush(menuTheme == ElementTheme.Light
                        ? Microsoft.UI.Colors.White : Windows.UI.Color.FromArgb(255, 44, 44, 44)),
                    BorderBrush = new SolidColorBrush(menuTheme == ElementTheme.Light
                        ? Windows.UI.Color.FromArgb(31, 0, 0, 0) : Windows.UI.Color.FromArgb(38, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(4),
                    Child = panel
                };
                var anchorPos = target.ShortcutButton.TransformToVisual(Root)
                    .TransformPoint(new Windows.Foundation.Point(0, target.ShortcutButton.ActualHeight + 4));
                var popup = new Popup
                {
                    XamlRoot = Root.XamlRoot,
                    IsLightDismissEnabled = false,
                    HorizontalOffset = anchorPos.X,
                    VerticalOffset = anchorPos.Y,
                    Child = card,
                    IsOpen = true
                };
                _ = popup;
                await Task.Delay(180);
            }
            return;
        }
        if (key == "console-connecting")
        {
            powerState = VmState.Running;
            view = View.Connecting;
            liveSize = null;
            Render();
            return;
        }

        if (key is "console-stopped" or "console-stopped-locked")
        {
            aspectLocked = key == "console-stopped-locked";
            powerState = VmState.PoweredOff;
            view = View.Stopped;
            liveSize = null;
            Render();
            return;
        }

        // Connected desktop presentation with deterministic synthetic frame
        powerState = VmState.Running;
        view = View.Connected;
        liveSize = (1920, 1080);
        Render();

        Scroll.Visibility = Visibility.Visible;
        Overlay.Visibility = Visibility.Collapsed;
        Connecting.Visibility = Visibility.Collapsed;
        Spinner.IsActive = false;
        StateCard.Visibility = Visibility.Collapsed;

        ResolutionLabel.Text = L10n.Format("Console_Size", 1920, 1080);
        ResolutionLabel.Visibility = Visibility.Visible;
        Resolution.IsEnabled = true;
        ZoomLabel.Text = L10n.Get("Common_Auto");
        SessionMode.IsEnabled = true;
        SessionModeLabel.Text = L10n.Get("Settings_Enhanced");
        Sas.IsEnabled = true;
        Screenshot.IsEnabled = true;
        Audio.IsEnabled = true;
        AudioIcon.Kind = ConsoleIconKind.Speaker;

        Screen.Source = CreateDebugConsoleFrameBitmap(960, 540);
        Screen.Width = 960;
        Screen.Height = 540;
        Screen.Visibility = Visibility.Visible;

        if (key == "console-fps-notice")
        {
            TitleStrip.Visibility = Visibility.Collapsed;
            CapsuleFpsLabel.Text = L10n.Format("Console_FpsButtonReadout", 60);
            Notify(L10n.Get("Console_Copied"), InfoBarSeverity.Success);
            Capsule.Visibility = Visibility.Visible;
        }
        else if (key == "console-glow")
        {
            // Five-state icon buttons: hover (speaker), pressed (screenshot), active (aspect lock, FPS),
            // default (keyboard), disabled (microphone).
            Fps.IsEnabled = true;
            ConsoleGlowButton.SetActive(Fps, true);
            FpsButtonLabel.Text = L10n.Format("Console_FpsButtonReadout", 60);
            ZoomLabel.Text = L10n.Format("Console_Percent", 100);
            ConsoleGlowButton.SetActive(AspectLockButton, true);
            AspectLockIcon.Kind = ConsoleIconKind.LockRatioOn;
            ConsoleGlowButton.ForceState(Audio, hover: true, press: false);
            ConsoleGlowButton.ForceState(Screenshot, hover: true, press: true);
            ConsoleGlowButton.ForceState(SessionMode, hover: true, press: false);
            Zoom.IsEnabled = true;
            ConsoleGlowButton.ForceState(Zoom, hover: true, press: false);
        }
        else if (key == "console-zoom-menu")
        {
            Activate();
            Root.UpdateLayout();
            Zoom.IsEnabled = true;
            ProbePress(Zoom);
            OnZoomMenu(Zoom, new RoutedEventArgs());
            await Task.Delay(300);
            HoverMenuItem(2);
            DumpMenuMetrics(key);
            if (Environment.GetEnvironmentVariable("EXHYPERV_PROBE_HOLD") is { } hold) await Task.Delay(int.Parse(hold));
        }
        else if (key == "console-switcher-menu")
        {
            Activate();
            Root.UpdateLayout();
            // The real menu builder with the Figma sample machines (the fixture has no live VM query).
            // Debug snapshot only: this window stands in for the current and the "already open" machine.
            var openSample = Guid.NewGuid();
            WindowsByVm.TryAdd(vm.Id, this);
            WindowsByVm.TryAdd(openSample, this);
            ProbePress(Switcher);
            ShowSwitcherMenu(Switcher,
            (VmListItem[])[
                new VmListItem(vm.Id, vm.Name, VmState.Running, "") { OsIconName = "windows" },
                new VmListItem(Guid.NewGuid(), "ubuntu-srv", VmState.Running, "") { OsIconName = "ubuntu" },
                new VmListItem(openSample, "win11-dev", VmState.Running, "") { OsIconName = "windows" },
                new VmListItem(Guid.NewGuid(), "win2025-lab", VmState.PoweredOff, "") { OsIconName = "windows" },
            ]);
            await Task.Delay(800);
            HoverMenuItem(2);
            DumpMenuMetrics(key);
            if (Environment.GetEnvironmentVariable("EXHYPERV_PROBE_HOLD") is { } hold) await Task.Delay(int.Parse(hold));
        }
        else if (key is "console-power-menu" or "console-resolution-menu")
        {
            // Real flyouts, so the capture shows the live placement next to the title strip.
            Activate();
            Root.UpdateLayout();
            if (key == "console-power-menu")
            {
                powerState = VmState.Running;
                PowerIcon.Kind = ConsoleIconKind.Power;
                Power.IsEnabled = true;
                SyncPlayIconColors();
                ProbePress(Power);
                OnPowerMenu(Power, new RoutedEventArgs());
            }
            else
            {
                // The real enhanced-session builder (the fixture only skips the CanChangeDisplay gate).
                ProbePress(Resolution);
                ShowFixedResolutionMenu(Resolution);
            }
            await Task.Delay(300);
            DumpMenuMetrics(key);
            if (Environment.GetEnvironmentVariable("EXHYPERV_PROBE_HOLD") is { } hold) await Task.Delay(int.Parse(hold));
        }
        else if (key == "console-session-menu")
        {
            Activate();
            Root.UpdateLayout();
            // The real menu (ShowCompactFlyout) with the live order; only availability and selection are simulated.
            ProbePress(SessionMode);
            ShowCompactFlyout(SessionMode, SessionModeOptions().Select(option => option with
            {
                Selected = option.Label == L10n.Get("Settings_Enhanced"),
                Enabled = true,
                Tooltip = null,
                OnClick = static () => { }
            }));
            await Task.Delay(300);
            HoverMenuItem(2);
            DumpMenuMetrics(key);
            if (Environment.GetEnvironmentVariable("EXHYPERV_PROBE_HOLD") is { } hold) await Task.Delay(int.Parse(hold));
        }
        else if (key == "console-power-confirm" && Root.XamlRoot != null)
        {
            string label = L10n.Get("Dash_Power_ForceTurnOff");
            var dlg = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme,
                Title = L10n.Format("Dash_PowerConfirmTitle", label, vm.Name),
                Content = L10n.Get("Dash_PowerConfirm_TurnOffBody"),
                PrimaryButtonText = label,
                PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                CloseButtonText = L10n.Get("Common_Cancel"),
                DefaultButton = ContentDialogButton.None
            };
            _ = dlg.ShowAsync();
            await Task.Delay(180);
        }
    }

    // Interactive test window (debug builds, --ui-snapshot --snapshot-target=console-playground): the connected fixture with
    // every title-bar menu opened by a real click through the builders the snapshots use. Nothing is
    // captured or simulated; the window stays open until it is closed, which ends the process.
    internal async Task EnterDebugPlaygroundAsync()
    {
        await ApplyDebugSnapshotStageAsync("console-connected", null);
        Activate();
        Zoom.IsEnabled = true;
        Power.IsEnabled = true;
        PowerIcon.Kind = ConsoleIconKind.Power;
        SyncPlayIconColors();
        Power.Click -= OnPrimaryPower;
        Power.Click += (sender, args) => { OnPowerMenu(sender, args); RecordPlaygroundMenu("console-power-menu"); };
        Resolution.Click -= OnResolutionMenu;
        Resolution.Click += (_, _) => { ShowFixedResolutionMenu(Resolution); RecordPlaygroundMenu("console-resolution-menu"); };
        Zoom.Click += (_, _) => RecordPlaygroundMenu("console-zoom-menu");
        SessionMode.Click -= OnSessionModeMenu;
        SessionMode.Click += (_, _) => RecordPlaygroundMenu("console-session-menu");
        SessionMode.Click += (_, _) => ShowCompactFlyout(SessionMode, SessionModeOptions().Select(option => option with
        {
            Selected = option.Label == L10n.Get("Settings_Enhanced"),
            Enabled = true,
            Tooltip = null,
            OnClick = static () => { }
        }));
        var openSample = Guid.NewGuid();
        WindowsByVm.TryAdd(vm.Id, this);
        WindowsByVm.TryAdd(openSample, this);
        Switcher.Click -= OnSwitcher;
        Switcher.Click += (_, _) => RecordPlaygroundMenu("console-switcher-menu");
        Switcher.Click += (_, _) => ShowSwitcherMenu(Switcher,
        (VmListItem[])[
            new VmListItem(vm.Id, vm.Name, VmState.Running, "") { OsIconName = "windows" },
            new VmListItem(Guid.NewGuid(), "ubuntu-srv", VmState.Running, "") { OsIconName = "ubuntu" },
            new VmListItem(openSample, "win11-dev", VmState.Running, "") { OsIconName = "windows" },
            new VmListItem(Guid.NewGuid(), "win2025-lab", VmState.PoweredOff, "") { OsIconName = "windows" },
        ]);
        AppWindow.Closing -= OnClosing;
        Closed += (_, _) => Environment.Exit(0);
        // A preset resolution, as after choosing one (the fixture has no guest to resize), so window
        // sizing by the user can be seen to switch it to Auto.
        fixedSize = requestedSize = (1920, 1080);
        // The fixture has no frame to copy: show the success notice the real capture would.
        Screenshot.Click -= OnScreenshot;
        Screenshot.Click += async (_, _) =>
        {
            ShowToolNotice(L10n.Get("Console_Copied"));
            await Task.Delay(300);
            WritePlaygroundButtons();
        };
        await Task.Delay(300);
        WritePlaygroundButtons();
        AppWindow.Changed += (_, _) => WritePlaygroundButtons();
    }

    // Debug self-check: the screenshot notice stays centred on the picture across window sizes, and a
    // preset held as Auto while maximised / fullscreen comes back afterwards. Programmatic, no input.
    internal async Task RunDebugSelfCheckAsync(string reportPath)
    {
        var sb = new System.Text.StringBuilder();
        await ApplyDebugSnapshotStageAsync("console-connected", null);
        Activate();
        async Task Notice(string label)
        {
            // Render() hides the picture layer without a real connection, and a hidden layer is not laid out.
            Scroll.Visibility = Visibility.Visible;
            await Task.Delay(400);
            ShowToolNotice(L10n.Get("Console_Copied"));
            await Task.Delay(300);
            FrameworkElement picture = Screen.Visibility == Visibility.Visible && Screen.ActualWidth > 0 ? Screen : Viewport;
            var p = picture.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, picture.ActualWidth, picture.ActualHeight));
            var v = Viewport.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, Viewport.ActualWidth, Viewport.ActualHeight));
            double pl = Math.Max(p.Left, v.Left), pr = Math.Min(p.Right, v.Right), pt = Math.Max(p.Top, v.Top);
            var n = ToolNotice.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, ToolNotice.ActualWidth, ToolNotice.ActualHeight));
            double s = Root.XamlRoot.RasterizationScale;
            sb.AppendLine($"{label}: window {AppWindow.Size.Width}x{AppWindow.Size.Height} picture {pl * s:0}-{pr * s:0} centre {(pl + pr) / 2 * s:0.#} top {pt * s:0} | notice {n.Left * s:0}-{n.Right * s:0} centre {(n.Left + n.Right) / 2 * s:0.#} top {n.Top * s:0} | diff {((n.Left + n.Right) - (pl + pr)) / 2 * s:0.#} px, gap {(n.Top - pt) * s:0.#} px");
        }
        string Choice() => fixedSize is { } f ? $"{f.Width}x{f.Height}" : "auto";
        string Saved() => Appearance.Settings.GetVmConsolePreference(vm.Id) is { } pref ? (pref.DisplayAuto == true ? "auto" : $"{pref.DisplayWidth}x{pref.DisplayHeight}") : "none";

        // A preset's picture must equal the viewport to the pixel: when chosen, fitted again (a reconnect) and
        // in a window reopened a pixel short, which keeps its saved bounds.
        sessionState.Preference = ConsoleSessionMode.RdpEnhanced;
        sessionState.Activate(Backend.ConsoleBackendIds.RdpEnhanced, ConsoleCapabilities.None, ConsoleCapabilities.None, new(false, false, 0));
        foreach (var size in new[] { (Width: 1920, Height: 1080), (Width: 2560, Height: 1440), (Width: 1920, Height: 1440) })
        {
            void ReportPreset(string label)
            {
                double s = HostScaleFactor(), w = Viewport.ActualWidth * s, h = Viewport.ActualHeight * s;
                bool exact = Math.Abs(w - size.Width) < 0.01 && Math.Abs(h - size.Height) < 0.01;
                sb.AppendLine($"preset {size.Width}x{size.Height} {label}: viewport {w:0.##}x{h:0.##} picture {Surface.ActualWidth * s:0.##}x{Surface.ActualHeight * s:0.##} window {AppWindow.Size.Width}x{AppWindow.Size.Height} {(exact ? "EXACT" : "OFF")}");
            }
            manualWindowSize = keepRestoredBounds = false;
            fixedSize = requestedSize = size;
            liveSize = size;
            FitWindowToAspect(size.Width, size.Height);
            SizeSurface();
            await Task.Delay(700);
            ReportPreset("chosen");
            FitWindowToAspect(size.Width, size.Height);
            SizeSurface();
            await Task.Delay(700);
            ReportPreset("reconnected");
            manualWindowSize = keepRestoredBounds = true;
            updatingWindowSize = true;
            AppWindow.Resize(new SizeInt32(AppWindow.Size.Width, AppWindow.Size.Height - 1));
            updatingWindowSize = false;
            await Task.Delay(700);
            ReportPreset("reopened");
        }
        // Auto keeps the window as it is: from a preset, and after a reconnect, a maximised spell and fullscreen.
        string Sizes() => $"window {AppWindow.Size.Width}x{AppWindow.Size.Height} viewport {Viewport.ActualWidth * HostScaleFactor():0.##}x{Viewport.ActualHeight * HostScaleFactor():0.##}";
        var kept = AppWindow.Size;
        void ReportAuto(string label) =>
            sb.AppendLine($"auto {label}: {Sizes()} {(AppWindow.Size == kept ? "KEPT" : $"CHANGED from {kept.Width}x{kept.Height}")}");
        ChooseAutoResolution();
        await Task.Delay(500);
        ReportAuto("chosen from preset 1920x1440");
        ResetWindowFit();
        FitWindowToAspect();
        await Task.Delay(400);
        ReportAuto("reconnected");
        windowed.Maximize();
        await Task.Delay(500);
        var maximisedLimits = NormalViewportLimits();
        windowed.Restore();
        await Task.Delay(500);
        ReportAuto("maximised and restored");
        OnFullscreen(Fullscreen, new RoutedEventArgs());
        await Task.Delay(500);
        var fullscreenLimits = NormalViewportLimits();
        OnFullscreen(LeaveFullscreen, new RoutedEventArgs());
        await Task.Delay(500);
        ReportAuto("fullscreen and back");
        sb.AppendLine($"viewport limits: normal {NormalViewportLimits()} maximised {maximisedLimits} fullscreen {fullscreenLimits}");
        sessionState.Clear();
        keepRestoredBounds = false;
        fixedSize = null;
        liveSize = (1920, 1080);

        foreach (var (w, h) in new[] { (1200, 800), (1800, 900), (900, 1000) })
        {
            AppWindow.Resize(new SizeInt32(w, h));
            await Notice($"notice {w}x{h}");
        }
        windowed.Maximize();
        await Notice("notice maximised");
        windowed.Restore();
        await Task.Delay(400);

        fixedSize = requestedSize = (1920, 1080);
        RememberDisplay();
        sb.AppendLine($"preset chosen: {Choice()} saved {Saved()}");
        OnUserResizedWindow(ConsoleUserResize.Maximize);
        windowed.Maximize();
        await Task.Delay(500);
        sb.AppendLine($"maximised: {Choice()} saved {Saved()}");
        await Notice("notice maximised, preset held as auto");
        OnUserResizedWindow(ConsoleUserResize.RestoreFromMaximized);
        windowed.Restore();
        await Task.Delay(600);
        sb.AppendLine($"restored: {Choice()} saved {Saved()}");
        OnFullscreen(Fullscreen, new RoutedEventArgs());
        await Task.Delay(600);
        sb.AppendLine($"fullscreen: {Choice()} saved {Saved()}");
        await Notice("notice fullscreen");
        OnFullscreen(LeaveFullscreen, new RoutedEventArgs());
        await Task.Delay(600);
        sb.AppendLine($"left fullscreen: {Choice()} saved {Saved()}");
        // A resolution chosen while maximised wins over the preset from before.
        OnUserResizedWindow(ConsoleUserResize.Maximize);
        windowed.Maximize();
        await Task.Delay(400);
        ForgetExpandedPreset();
        RememberDisplay();
        OnUserResizedWindow(ConsoleUserResize.RestoreFromMaximized);
        windowed.Restore();
        await Task.Delay(600);
        sb.AppendLine($"auto chosen while maximised, then restored: {Choice()} saved {Saved()}");
        // An edge drag ends a preset for good.
        fixedSize = requestedSize = (1920, 1080);
        RememberDisplay();
        OnUserResizedWindow(ConsoleUserResize.EdgeDrag);
        sb.AppendLine($"edge drag: {Choice()} saved {Saved()}");
        // Menus: the selected Auto row shows its value; the other rows keep their columns.
        AppWindow.Resize(new SizeInt32(1800, 1000));
        await Task.Delay(500);
        async Task Menu(string label, Action open)
        {
            open();
            await Task.Delay(700);
            double sc = Root.XamlRoot.RasterizationScale;
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
            {
                if (popup.Child is not FrameworkElement child) continue;
                sb.AppendLine($"{label}: panel width {child.ActualWidth * sc:0}");
                foreach (var button in Descendants(child).OfType<Button>())
                {
                    var parts = Descendants(button).OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text)).Select(t =>
                    {
                        var x = t.TransformToVisual(child).TransformPoint(default).X;
                        string color = t.Foreground is SolidColorBrush b ? b.Color.ToString() : "?";
                        return $"\"{t.Text}\"@{x * sc:0} {t.FontSize} {color}";
                    });
                    bool check = Descendants(button).OfType<ConsoleStrokeIcon>().Any(i => i.Kind == ConsoleIconKind.Check);
                    sb.AppendLine("  " + string.Join("  ", parts) + (check ? "  ✓" : ""));
                }
                popup.IsOpen = false;
            }
            await Task.Delay(900);  // a menu button ignores a press right after its menu closed
        }
        fixedSize = null;
        Render();
        await Menu("resolution menu, auto", () => ShowFixedResolutionMenu(Resolution));
        fixedSize = requestedSize = (1920, 1080);
        await Menu("resolution menu, 1920x1080", () => ShowFixedResolutionMenu(Resolution));
        fixedSize = requestedSize = (3840, 2160);
        await Menu("resolution menu, 3840x2160 kept", () => ShowFixedResolutionMenu(Resolution));
        fixedSize = requestedSize = (800, 600);
        await Menu("resolution menu, 800x600 kept", () => ShowFixedResolutionMenu(Resolution));
        fixedSize = requestedSize = (1920, 1080);
        await Menu("zoom menu", () => OnZoomMenu(Zoom, new RoutedEventArgs()));
        zoom = 0;
        foreach (var (w, h) in new[] { (1200, 800), (1800, 1000), (2600, 1500) })
        {
            AppWindow.Resize(new SizeInt32(w, h));
            await Task.Delay(500);
            sb.AppendLine($"zoom button at window {w}x{h}: \"{ZoomLabel.Text}\" (capsule \"{CapsuleZoomLabel.Text}\")");
        }
        zoom = 100;
        Render();
        sb.AppendLine($"zoom button with 100% chosen: \"{ZoomLabel.Text}\"");
        // Round 2 (Figma 2.0 Components): title-bar geometry, type and colours, press scale, title-bar menu.
        var savedAppearance = Appearance.Settings;
        try
        {
            fixedSize = null;
            Render();
            await Task.Delay(400);
            double rs = Root.XamlRoot.RasterizationScale;
            sb.AppendLine($"title strip height {TitleStrip.ActualHeight} opacity {TitleStrip.Opacity} theme {Root.ActualTheme}");
            foreach (var b in new Button[] { Switcher }.Concat(Actions.Children.OfType<Button>()).Concat(TrailingActions.Children.OfType<Button>()))
            {
                if (b.Visibility != Visibility.Visible) { sb.AppendLine($"  {b.Name}: hidden"); continue; }
                var x = b.TransformToVisual(Root).TransformPoint(default).X;
                var texts = Descendants(b).OfType<TextBlock>().Where(t => t.Visibility == Visibility.Visible && !string.IsNullOrEmpty(t.Text))
                    .Select(t => $"\"{t.Text}\" {t.FontSize} {t.FontWeight.Weight}");
                var icons = Descendants(b).OfType<ConsoleStrokeIcon>().Select(i => $"{i.Kind}:{i.IconSize}/{i.StrokeWidth}");
                string fg = b.Foreground is SolidColorBrush f ? f.Color.ToString() : "?";
                sb.AppendLine($"  {b.Name}: x {x:0.#} {b.ActualWidth:0.#}x{b.ActualHeight:0.#} r{b.CornerRadius.TopLeft} pad {b.Padding.Left} fg {fg} | {string.Join(", ", icons)} | {string.Join(", ", texts)}");
            }
            foreach (var b in new[] { Sas, Power, Resolution, Zoom, Switcher })
            {
                ConsoleGlowButton.ForceState(b, false, true);
                var v = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(b);
                sb.AppendLine($"press {b.Name}: width {b.ActualWidth:0.#} scale {v.Scale.X:0.000} lost {b.ActualWidth * (1 - v.Scale.X):0.00} content opacity {((UIElement)b.Content).Opacity} fill {(b.Background as SolidColorBrush)?.Color}");
                ConsoleGlowButton.ForceState(b, false, false);
            }
            // Title-bar menu through the window's own caption right-click path.
            var hit = DragSpace.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(DragSpace.ActualWidth / 2, 16));
            var pt = new PointStruct { X = (int)(hit.X * rs), Y = (int)(hit.Y * rs) };
            ClientToScreen(windowHwnd, ref pt);
            SendMessageW(windowHwnd, 0x00A5, 2, (nint)((pt.Y << 16) | (pt.X & 0xFFFF)));
            await Task.Delay(700);
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
            {
                if (popup.Child is not FrameworkElement child) continue;
                var card = Descendants(child).OfType<Border>().FirstOrDefault(x => x.Name == ConsoleMenuSurface.SurfaceName);
                var origin = card?.TransformToVisual(Root).TransformPoint(default);
                sb.AppendLine($"title-bar menu (right-click at {hit.X:0},{hit.Y:0}): card at {origin?.X:0.#},{origin?.Y:0.#} width {card?.ActualWidth:0}");
                var rowsList = Descendants(child).OfType<StackPanel>().First(sp => sp.Children.Count > 10).Children.OfType<Button>().ToList();
                static void Invoke(Button b) =>
                    ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(b)
                        .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
                List<Button> Inner(Button row) => Descendants(row).OfType<Button>().ToList();
                // Rows by label (rows can be inserted, e.g. 画质偏好 under 会话模式).
                Button RowNamed(string label) => rowsList.First(r => Descendants(r).OfType<TextBlock>().FirstOrDefault()?.Text == label);
                var micRow = RowNamed(L10n.Get("Console_FsItem_Mic"));
                var aspectRow = RowNamed(L10n.Get("Console_TitleItem_AspectLock"));
                var personalRow = RowNamed(L10n.Get("Console_Personalize"));
                var sessionRow = RowNamed(L10n.Get("Console_FsItem_SessionMode"));
                var powerRow = RowNamed(L10n.Get("Console_FsItem_Power"));
                void Dump()
                {
                    for (int i = 0; i < rowsList.Count; i++)
                    {
                        var r = rowsList[i];
                        var y = r.TransformToVisual(child).TransformPoint(default).Y;
                        var t = Descendants(r).OfType<TextBlock>().FirstOrDefault();
                        var icons = Descendants(r).OfType<ConsoleStrokeIcon>().ToList();
                        bool caret = icons.Any(ic => ic.Kind == ConsoleIconKind.CaretRight);
                        var inner = Inner(r);
                        string tool = inner.Count > 1 ? $" tool {Descendants(inner[0]).OfType<ConsoleStrokeIcon>().First().Kind}{(inner[0].IsEnabled ? "" : " (disabled)")}" : "";
                        var check = icons.FirstOrDefault(ic => ic.Kind == ConsoleIconKind.Check);
                        var grip = icons.FirstOrDefault(ic => ic.Kind == ConsoleIconKind.Grip);
                        string trailing = grip?.Visibility == Visibility.Visible ? "grip"
                            : check != null ? "check " + (check.Visibility == Visibility.Visible ? (check.Opacity < 1 ? "38%" : "on") : "off")
                            : icons.Any(ic => ic.Kind == ConsoleIconKind.More) ? "more"
                            : SwitchState(r) is { } sw ? $"switch {sw}" : "?";
                        sb.AppendLine($"  y {y:0.#} h {r.ActualHeight}: {(caret ? "> " : "  ")}\"{t?.Text}\" {t?.FontSize} opacity {t?.Opacity}{tool} {trailing}{(r.IsEnabled ? "" : " (row disabled)")}{(r.Tag is SubmenuTag ? " submenu" : "")}");
                    }
                }
                Dump();
                // Rows without a submenu: a click on the row shows / hides the item (and flips switches).
                Invoke(micRow);
                await Task.Delay(300);
                sb.AppendLine($"row click on 麦克风: Mic {Mic.Visibility}");
                Invoke(micRow);
                await Task.Delay(300);
                sb.AppendLine($"row click on 麦克风 again: Mic {Mic.Visibility}");
                Invoke(aspectRow);
                await Task.Delay(300);
                sb.AppendLine($"row click on 保持窗口比例: lock button {AspectLockButton.Visibility}");
                Invoke(aspectRow);
                // 画质偏好: hidden by default; its check area shows the button, its row opens the three modes.
                var qualityRow = RowNamed(L10n.Get("Advanced_EnhancedQuality"));
                sb.AppendLine($"画质偏好 default: title {Quality.Visibility} capsule {CapsuleQuality.Visibility}");
                Invoke(Inner(qualityRow).Last());
                await Task.Delay(300);
                sb.AppendLine($"画质偏好 checked: title {Quality.Visibility} capsule {CapsuleQuality.Visibility} \"{QualityLabel.Text}\" enabled {Quality.IsEnabled} (enhanced {IsEnhanced} target {TargetEnhanced}) order {string.Join(" ", Actions.Children.OfType<FrameworkElement>().Where(e => e.Visibility == Visibility.Visible).Select(e => e.Name))}");
                Invoke(qualityRow);
                await Task.Delay(500);
                foreach (var sub in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Where(x => x != popup))
                {
                    sb.AppendLine($"画质偏好 submenu: {string.Join(", ", Descendants(sub.Child).OfType<Button>().Select(b => $"{Descendants(b).OfType<TextBlock>().First().Text} enabled {b.IsEnabled}{(Descendants(b).OfType<ConsoleStrokeIcon>().Any(ic => ic.Kind == ConsoleIconKind.Check) ? " ✓" : "")}"))}");
                    sub.IsOpen = false;
                }
                await Task.Delay(300);
                Invoke(Inner(qualityRow).Last());
                await Task.Delay(200);
                sb.AppendLine($"画质偏好 unchecked: title {Quality.Visibility}");
                // 个性化 submenu.
                Invoke(personalRow);
                await Task.Delay(700);
                var personal = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).FirstOrDefault(x => x != popup);
                var personalRows = personal == null ? [] : Descendants(personal.Child).OfType<StackPanel>().First().Children.OfType<Button>().ToList();
                Button Personal(string key) => personalRows.First(r => Descendants(r).OfType<TextBlock>().First().Text == L10n.Get(key));
                var personalCard = personal == null ? null : Descendants(personal.Child).OfType<Border>().First(x => x.Name == ConsoleMenuSurface.SurfaceName);
                void DumpPersonal()
                {
                    foreach (var r in personalRows)
                    {
                        var tb = Descendants(r).OfType<TextBlock>().Select(t => t.Text).ToList();
                        string trail = SwitchState(r) is { } sw ? $"switch {sw}" : Descendants(r).OfType<ConsoleStrokeIcon>().Any(ic => ic.Kind == ConsoleIconKind.More) ? "more" : "?";
                        sb.AppendLine($"    \"{string.Join("\" \"", tb)}\" {trail}{(r.IsEnabled ? "" : " (row disabled)")}");
                    }
                }
                var mainRect = popup.Child.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, ((FrameworkElement)popup.Child).ActualWidth, ((FrameworkElement)popup.Child).ActualHeight));
                sb.AppendLine($"个性化 submenu: open {personal?.IsOpen}, parent open {popup.IsOpen}, rows {personalRows.Count}");
                DumpPersonal();
                string Effects() => $"strip content {TitleStrip.Children.OfType<UIElement>().First().Opacity:0.##} strip fill {(TitleStrip.Background as SolidColorBrush)?.Opacity:0.##}, capsule content {Capsule.Child.Opacity:0.##} fill {(Capsule.Background as SolidColorBrush)?.Opacity:0.##}, menu content {personalCard?.Child.Opacity:0.##} menu fill {((VisualTreeHelper.GetParent(personalCard) as Panel)?.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().FirstOrDefault()?.Fill as SolidColorBrush)?.Opacity:0.##}, caption fg {AppWindow.TitleBar.ButtonForegroundColor}";
                sb.AppendLine($"  defaults: {Effects()}");
                foreach (var r in personalRows.Take(8))
                    sb.AppendLine($"  switch {SwitchState(r)} ({Root.ActualTheme}): {SwitchDetails(r, Root, Root.XamlRoot.RasterizationScale)}");
                Invoke(Personal("Console_TextOpacity"));
                Invoke(Personal("Console_BackgroundOpacity"));
                await Task.Delay(400);
                sb.AppendLine($"  text + background switched on: {Effects()}");
                DumpPersonal();
                // Wheel steps go through the same change as the rows (value + switch on), checked live:
                Appearance.Set(Appearance.Settings with { ConsoleTextOpacity = 5, ConsoleBackgroundOpacity = 0 });
                await Task.Delay(300);
                sb.AppendLine($"  text 5 (clamped to {Appearance.Settings.TextOpacityPercent}) background 0: {Effects()}");
                Invoke(Personal("Console_TextOpacity"));
                Invoke(Personal("Console_BackgroundOpacity"));
                await Task.Delay(300);
                sb.AppendLine($"  switched off again: {Effects()}");
                // 应用到虚拟机图标: the strip at 40 %, with the icon following and at 100 %.
                double Seen(DependencyObject e)
                {
                    double o = 1;
                    for (DependencyObject? n = e; n is UIElement u && n != Root; n = VisualTreeHelper.GetParent(n)) o *= u.Opacity;
                    return o;
                }
                string Icons() => $"icon {Seen(SwitchIcon):0.##} name {Seen(SwitchName):0.##} power {Seen(PowerIcon):0.##} theme {Seen(ThemeToggleIcon):0.##}";
                Appearance.Set(Appearance.Settings with { ConsoleTextOpacity = 40 });
                Invoke(Personal("Console_TextOpacity")); // from its row: 应用到虚拟机图标 is greyed out until then
                await Task.Delay(200);
                sb.AppendLine($"  text 40 %, applied to VM icon: {Icons()}");
                Invoke(Personal("Console_TextOpacityVmIcon"));
                await Task.Delay(200);
                sb.AppendLine($"  text 40 %, not applied to VM icon: {Icons()} (saved {Appearance.Settings.ConsoleTextOpacityOnVmIcon})");
                Invoke(Personal("Console_TextOpacityVmIcon"));
                Invoke(Personal("Console_TextOpacity"));
                await Task.Delay(200);
                sb.AppendLine($"  text opacity off: {Icons()}");
                var applyRow = Personal("Console_TextOpacityVmIcon");
                string Apply() => $"enabled {applyRow.IsEnabled} switch {SwitchState(applyRow)} saved {Appearance.Settings.ConsoleTextOpacityOnVmIcon}, drawn at {string.Join("/", Descendants(applyRow).OfType<UIElement>().Where(e => e.Opacity < 1).Select(e => $"{e.GetType().Name} {e.Opacity:0.##}"))}";
                sb.AppendLine($"  应用到虚拟机图标 with 透明文字图标 off: {Apply()}");
                Invoke(Personal("Console_TextOpacity"));
                await Task.Delay(300);
                sb.AppendLine($"  应用到虚拟机图标 with 透明文字图标 on: {Apply()}");
                Invoke(Personal("Console_TextOpacity"));
                string VmButton() => $"icon {SwitchIcon.Visibility} button x {Switcher.TransformToVisual(Root).TransformPoint(default).X:0.#} w {Switcher.ActualWidth:0.#}, name x {SwitchName.TransformToVisual(Switcher).TransformPoint(default).X:0.#} w {SwitchName.ActualWidth:0.#}, 电源 x {Power.TransformToVisual(Root).TransformPoint(default).X:0.#}";
                sb.AppendLine($"  显示虚拟机图标 on: {VmButton()}");
                Invoke(Personal("Console_ShowVmIcon"));
                await Task.Delay(300);
                sb.AppendLine($"  显示虚拟机图标 off: {VmButton()}");
                Invoke(Personal("Console_ShowVmIcon"));
                await Task.Delay(300);
                sb.AppendLine($"  显示虚拟机图标 on again: {VmButton()}");
                Invoke(Personal("Console_FpsOverlay"));
                Invoke(Personal("Console_CaptionLeft"));
                await Task.Delay(300);
                sb.AppendLine($"  switches: FPS overlay {Appearance.Settings.ConsoleFpsOverlay}, left buttons {Appearance.Settings.ConsoleCaptionButtonsLeft} shown {LeftCaption.Visibility}, menus still open {popup.IsOpen} {personal?.IsOpen}");
                Invoke(Personal("Console_FpsOverlay"));
                Invoke(Personal("Console_CaptionLeft"));
                await Task.Delay(300);
                sb.AppendLine($"  switched back: FPS overlay {Appearance.Settings.ConsoleFpsOverlay}, left buttons {Appearance.Settings.ConsoleCaptionButtonsLeft} shown {LeftCaption.Visibility}, height option {AppWindow.TitleBar.PreferredHeightOption}, right inset {AppWindow.TitleBar.RightInset}");
                // 控件位置调节 from the submenu: handles in the main menu, clicks pause; the submenu still opens.
                Invoke(Personal("Console_ArrangeItems"));
                await Task.Delay(400);
                sb.AppendLine("控件位置调节 on:");
                Dump();
                Invoke(micRow);
                await Task.Delay(300);
                sb.AppendLine($"arrange: row click on 麦克风: Mic {Mic.Visibility}");
                Invoke(Personal("Console_ArrangeItems"));
                await Task.Delay(300);
                foreach (var sub in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)) if (sub != popup) sub.IsOpen = false;
                await Task.Delay(300);
                {
                    // The switches in the other window theme.
                    var before = Root.RequestedTheme;
                    Root.RequestedTheme = Root.ActualTheme == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
                    await Task.Delay(300);
                    ShowTitleBarMenu(hit);
                    await Task.Delay(700);
                    var main2 = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).FirstOrDefault(x => Descendants(x.Child).OfType<StackPanel>().Any(sp => sp.Children.Count > 10));
                    if (main2 != null)
                    {
                        Invoke(Descendants(main2.Child).OfType<StackPanel>().First(sp => sp.Children.Count > 10).Children.OfType<Button>().Last());
                        await Task.Delay(700);
                        var other = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).FirstOrDefault(x => x != main2 && x != popup);
                        if (other != null)
                            foreach (var r in Descendants(other.Child).OfType<StackPanel>().First().Children.OfType<Button>().Take(8))
                                sb.AppendLine($"  switch {SwitchState(r)} ({Root.ActualTheme}): {SwitchDetails(r, Root, Root.XamlRoot.RasterizationScale)}");
                    }
                    foreach (var sub in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)) if (sub != popup) sub.IsOpen = false;
                    Root.RequestedTheme = before;
                    await Task.Delay(300);
                }
                // Area 1: the 会话模式 row opens the session menu to its right.
                Invoke(sessionRow);
                await Task.Delay(700);
                var rowBox = sessionRow.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, sessionRow.ActualWidth, sessionRow.ActualHeight));
                foreach (var sub in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
                {
                    if (sub == popup || sub.Child is not FrameworkElement subChild) continue;
                    var subCard = Descendants(subChild).OfType<Border>().FirstOrDefault(x => x.Name == ConsoleMenuSurface.SurfaceName);
                    var firstRow = Descendants(subChild).OfType<Button>().FirstOrDefault();
                    var cardAt = subCard?.TransformToVisual(Root).TransformPoint(default);
                    var firstAt = firstRow?.TransformToVisual(Root).TransformPoint(default);
                    var firstText = firstRow == null ? null : Descendants(firstRow).OfType<TextBlock>().FirstOrDefault()?.Text;
                    sb.AppendLine($"submenu from 会话模式 row (row right {rowBox.Right:0.#}, top {rowBox.Top:0.#}): card left {cardAt?.X:0.#}, first item top {firstAt?.Y:0.#} \"{firstText}\"; parent menu open {popup.IsOpen}");
                }
                // One click switches submenus: 电源 while the session submenu is open, then 电源 again closes it.
                string Open() => string.Join(", ", VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Where(x => x != popup)
                    .Select(x => Descendants(x.Child).OfType<Button>().Select(b => Descendants(b).OfType<TextBlock>().FirstOrDefault()?.Text).FirstOrDefault(t => t != null)));
                Invoke(powerRow);
                await Task.Delay(700);
                sb.AppendLine($"one click on 电源 while 会话 submenu open: submenus [{Open()}], parent open {popup.IsOpen}");
                Invoke(powerRow);
                await Task.Delay(700);
                sb.AppendLine($"click 电源 again: submenus [{Open()}], parent open {popup.IsOpen}");
                Invoke(powerRow);
                await Task.Delay(700);
                sb.AppendLine($"click 电源 a third time: submenus [{Open()}], parent open {popup.IsOpen}");
                foreach (var sub in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)) if (sub != popup) sub.IsOpen = false;
                popup.IsOpen = false;
            }
            // Saved orders put the bar buttons in place.
            Appearance.Set(Appearance.Settings with { ConsoleTitleBarOrder = "Fps,Sas,VmName", ConsoleFullscreenBarOrder = "Screenshot,Sas" });
            await Task.Delay(300);
            sb.AppendLine($"title order Fps,Sas,VmName: {string.Join(" ", Actions.Children.OfType<FrameworkElement>().Select(e => e.Name))}");
            sb.AppendLine($"capsule order Screenshot,Sas: {string.Join(" ", CapsuleTools.Children.OfType<FrameworkElement>().Select(e => e.Name))}");
            Appearance.Set(Appearance.Settings with { ConsoleTitleBarOrder = null, ConsoleFullscreenBarOrder = null, ConsoleFullscreenBarMask = (int)ConsoleFullscreenBarItems.All });
            OnFullscreen(Fullscreen, new RoutedEventArgs());
            await Task.Delay(1200);
            Capsule.Visibility = Visibility.Visible;
            await Task.Delay(300);
            string Box(FrameworkElement e) { var o = e.TransformToVisual(Capsule).TransformPoint(default); return $"{e.Name} x {o.X:0.#} w {e.ActualWidth:0.#} h {e.ActualHeight:0.#}"; }
            sb.AppendLine($"capsule (all items): width {Capsule.ActualWidth:0.#} height {Capsule.ActualHeight:0.#}; pin rotate {(PinIcon.RenderTransform as RotateTransform)?.Angle} opacity {PinIcon.Opacity}");
            foreach (var e in new FrameworkElement[] { Pin, CapsuleSwitcher }.Concat(CapsuleTools.Children.OfType<FrameworkElement>()).Append(LeaveFullscreen))
                sb.AppendLine("  " + Box(e));
            OnPin(Pin, new RoutedEventArgs());
            await Task.Delay(200);
            sb.AppendLine($"unpinned: pin rotate {(PinIcon.RenderTransform as RotateTransform)?.Angle} opacity {PinIcon.Opacity}");
            OnPin(Pin, new RoutedEventArgs());
            Capsule.Visibility = Visibility.Visible;
            Appearance.Set(Appearance.Settings with { ConsoleFullscreenBarMask = null });
            await Task.Delay(300);
            sb.AppendLine($"capsule (default items): width {Capsule.ActualWidth:0.#}; name centre {CapsuleSwitcher.TransformToVisual(Capsule).TransformPoint(default).X + CapsuleSwitcher.ActualWidth / 2:0.#}");
            ShowTitleBarMenu(new Windows.Foundation.Point(Capsule.TransformToVisual(Root).TransformPoint(default).X + 40, 30));
            await Task.Delay(700);
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
            {
                if (popup.Child is not FrameworkElement child) continue;
                sb.AppendLine("capsule menu rows:");
                foreach (var r in Descendants(child).OfType<StackPanel>().First(sp => sp.Children.Count > 10).Children.OfType<Button>())
                {
                    var icons = Descendants(r).OfType<ConsoleStrokeIcon>().ToList();
                    var check = icons.FirstOrDefault(ic => ic.Kind == ConsoleIconKind.Check);
                    sb.AppendLine($"  \"{Descendants(r).OfType<TextBlock>().FirstOrDefault()?.Text}\" check {(check == null ? "-" : check.Visibility == Visibility.Visible ? "on" : "off")}{(r.Tag is SubmenuTag ? " submenu" : "")}");
                }
                popup.IsOpen = false;
            }
            var (displays, primary) = DisplayWorkAreas(new ConsoleWindowRect(0, 0, 800, 600));
            sb.AppendLine($"displays: {displays.Count} primary {primary} first {(displays.Count > 0 ? displays[0].ToString() : "-")}");
            // Auto hide / show animation (unpinned).
            OnPin(Pin, new RoutedEventArgs());
            capsuleTimer.Stop();
            string Frame() => $"y {(Capsule.RenderTransform as TranslateTransform)?.Y:0.#} opacity {Capsule.Opacity:0.##} {Capsule.Visibility}";
            AnimateCapsule(false);
            await Task.Delay(90);
            sb.AppendLine($"capsule hide: at ~90 ms {Frame()}");
            await Task.Delay(400);
            sb.AppendLine($"capsule hide: done {Frame()}");
            AnimateCapsule(true);
            await Task.Delay(40);
            sb.AppendLine($"capsule show: at ~40 ms {Frame()}");
            await Task.Delay(500);
            sb.AppendLine($"capsule show: done {Frame()}");
            // 全屏顶栏展现延迟: pointer resting at the top edge shows the capsule only after 3 s.
            Appearance.Set(Appearance.Settings with { ConsoleRevealDelayOn = true, ConsoleRevealDelayTenths = 30 });
            capsuleTimer.Stop();
            AnimateCapsule(false);
            await Task.Delay(400);
            lastRootPointerY = 0;
            capsuleRevealTimer.Interval = Appearance.Settings.ConsoleRevealDelay;
            capsuleRevealTimer.Start();
            await Task.Delay(1500);
            sb.AppendLine($"reveal delay: at 1.5 s {Capsule.Visibility} timer {capsuleRevealTimer.IsEnabled} fullscreen {fullscreen} pinned {pinned} y {lastRootPointerY}");
            await Task.Delay(2000);
            sb.AppendLine($"reveal delay: at 3.5 s {Capsule.Visibility}");
            Appearance.Set(Appearance.Settings with { ConsoleRevealDelayOn = true, ConsoleRevealDelayTenths = 10 });
            OnPin(Pin, new RoutedEventArgs());
            OnFullscreen(LeaveFullscreen, new RoutedEventArgs());
            await Task.Delay(1000);
            // Notice colours in both window themes.
            foreach (var t in new[] { ElementTheme.Dark, ElementTheme.Light })
            {
                Root.RequestedTheme = t;
                await Task.Delay(200);
                ShowToolNotice(L10n.Get("Console_Copied"));
                await Task.Delay(200);
                sb.AppendLine($"notice {t}: \"{ToolNoticeText.Text}\" background {(ToolNotice.Background as SolidColorBrush)?.Color} text {(ToolNoticeText.Foreground as SolidColorBrush)?.Color} size {ToolNoticeText.FontSize} box {ToolNotice.ActualWidth:0.#}x{ToolNotice.ActualHeight:0.#}");
            }
            await CheckLeftCaptionAsync(sb, reportPath);
            // Play icon colours (title strip, capsule, state card) per power state, in both window themes.
            var (stateBefore, viewBefore) = (powerState, view);
            string Paint(ConsoleStrokeIcon icon) =>
                $"{icon.Kind} {string.Join(",", Descendants(icon).OfType<Microsoft.UI.Xaml.Shapes.Path>().Select(x => ((x.Fill ?? x.Stroke) as SolidColorBrush)?.Color.ToString() ?? "none"))}";
            foreach (var t in new[] { ElementTheme.Dark, ElementTheme.Light })
            {
                Root.RequestedTheme = t;
                foreach (var (state, v) in new (VmState, View)[] { (VmState.PoweredOff, View.Stopped), (VmState.Saved, View.Stopped), (VmState.Suspended, View.Stopped), (VmState.Running, View.Disconnected) })
                {
                    powerState = state;
                    view = v;
                    Render();
                    await Task.Delay(200);
                    sb.AppendLine($"play icon {t} {state}: window active {active} power enabled {Power.IsEnabled} strip {Paint(PowerIcon)}; capsule {Paint(CapsulePowerIcon)}; card enabled {StateAction.IsEnabled} \"{StateActionText.Text}\" {Paint(StateActionIcon)}; tools: power button {(Power.Foreground as SolidColorBrush)?.Color} presenter {(Descendants(Power).OfType<ContentPresenter>().FirstOrDefault()?.Foreground as SolidColorBrush)?.Color}, theme button {(ThemeToggle.Foreground as SolidColorBrush)?.Color} icon {Paint(ThemeToggleIcon)}, actual theme {Power.ActualTheme}");
                }
                OnPowerMenu(Power, new RoutedEventArgs());
                await Task.Delay(500);
                foreach (var menu in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
                {
                    foreach (var i in Descendants(menu.Child).OfType<ConsoleStrokeIcon>())
                        sb.AppendLine($"power menu {t}: {Paint(i)} stroke {Descendants(i).OfType<Microsoft.UI.Xaml.Shapes.Path>().FirstOrDefault()?.StrokeThickness}");
                    menu.IsOpen = false;
                }
                await Task.Delay(200);
            }
            (powerState, view) = (stateBefore, viewBefore);
            Render();
            Root.RequestedTheme = themeOverride ?? Appearance.Settings.Theme;
        }
        finally
        {
            Appearance.Set(savedAppearance);
            await Task.Delay(300);
            sb.AppendLine($"restored: Mic {Mic.Visibility}, strip opacity {TitleStrip.Opacity}");
        }
        File.WriteAllText(reportPath, sb.ToString());
    }

    // 窗口按钮放左侧 and FPS 显示在画面左上角: layout, hit testing, maximise and pictures in both window themes.
    private async Task CheckLeftCaptionAsync(System.Text.StringBuilder sb, string reportPath)
    {
        string At(FrameworkElement e) { var o = e.TransformToVisual(Root).TransformPoint(default); return $"{e.Name} {o.X:0.#},{o.Y:0.#} {e.ActualWidth:0.#}x{e.ActualHeight:0.#} r{((e as Control)?.CornerRadius.TopLeft ?? 0)}"; }
        double scale = Root.XamlRoot.RasterizationScale;
        nint Hit(double x)
        {
            var p = new PointStruct { X = (int)(x * scale), Y = (int)(16 * scale) };
            ClientToScreen(windowHwnd, ref p);
            return SendMessageW(windowHwnd, 0x0084, 0, (nint)((p.Y << 16) | (p.X & 0xFFFF)));
        }
        double Mid(FrameworkElement e) => e.TransformToVisual(Root).TransformPoint(default).X + e.ActualWidth / 2;
        async Task Shot(string name)
        {
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(Root);
            var pixels = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(await bitmap.GetPixelsAsync());
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync();
            using var file = File.Create(Path.Combine(Path.GetDirectoryName(reportPath)!, name + ".png"));
            stream.Seek(0);
            await stream.AsStreamForRead().CopyToAsync(file);
        }
        var before = Appearance.Settings;
        var themeBefore = themeOverride;
        sb.AppendLine($"window buttons right: inset {CaptionInset.Width.Value:0.#} system height {AppWindow.TitleBar.Height} px, strip {TitleStrip.ActualHeight * scale:0.#} px; trailing {At(ThemeToggle)}; {At(Fullscreen)}; hit theme {Hit(Mid(ThemeToggle))} drag {Hit(Mid(DragSpace))}");
        foreach (var t in new[] { ElementTheme.Dark, ElementTheme.Light })
        {
            themeOverride = t; // a settings change would put the app theme back
            Root.RequestedTheme = t;
            Appearance.Set(before with { ConsoleCaptionButtonsLeft = true, ConsoleFpsOverlay = true, ConsoleTitleBarMask = null });
            await Task.Delay(500);
            void FpsState(string label) => sb.AppendLine($"  {label}: button \"{FpsButtonLabel.Text}\" capsule \"{CapsuleFpsLabel.Text}\" card {FpsOverlay.Visibility}");
            fpsVisible = false;
            UpdateFpsOverlay(true);
            FpsState("FPS off, switch on");
            fpsVisible = true;
            Appearance.Set(Appearance.Settings with { ConsoleFpsOverlay = false });
            await Task.Delay(100);
            displayedFps = 60;
            UpdateFpsOverlay(true);
            FpsState("FPS on, switch off");
            Appearance.Set(Appearance.Settings with { ConsoleFpsOverlay = true });
            await Task.Delay(100);
            displayedFps = 60;
            UpdateFpsOverlay(true);
            FpsState("FPS on, switch on");
            var powerBefore = powerState;
            foreach (var state in new[] { VmState.PoweredOff, VmState.Suspended, VmState.Saved })
            {
                powerState = state;
                Render();
                sb.AppendLine($"  play icon {state}: title {PowerIcon.Tint} capsule {CapsulePowerIcon.Tint}");
            }
            powerState = powerBefore;
            Render();
            displayedFps = 60;
            UpdateFpsOverlay(true);
            await Task.Delay(100);
            sb.AppendLine($"window buttons left ({t}): {string.Join("; ", LeftCaption.Children.OfType<FrameworkElement>().Select(At))}; {At(Switcher)}; {At((FrameworkElement)Actions.Children.Last(c => c.Visibility == Visibility.Visible))}; {At(ThemeToggle)}; drag {At(DragSpace)}; inset {CaptionInset.Width.Value} system inset {AppWindow.TitleBar.RightInset} {AppWindow.TitleBar.PreferredHeightOption}; trailing fullscreen {Fullscreen.Visibility}");
            sb.AppendLine($"  hit tests (1 client, 2 caption, 9 maximise): close {Hit(Mid(CaptionClose))} max {Hit(Mid(CaptionMaximize))} min {Hit(Mid(CaptionMinimize))} drag {Hit(Mid(DragSpace))} old caption area {Hit(Root.ActualWidth - 60)}; region {maximizeRect.X},{maximizeRect.Y} {maximizeRect.Width}x{maximizeRect.Height}; passthrough {string.Join(" ", interactiveRects.Select(r => $"{r.X}+{r.Width}"))}");
            sb.AppendLine($"  FPS card: \"{FpsOverlayText.Text}\" {At(FpsOverlay)} picture at {ShownPicture().Left:0.#},{ShownPicture().Top:0.#} background {(FpsOverlay.Background as SolidColorBrush)?.Color} text {(FpsOverlayText.Foreground as SolidColorBrush)?.Color} size {FpsOverlayText.FontSize}, bar button \"{FpsButtonLabel.Text}\"");
            await Shot($"left-{t}");
            ConsoleGlowButton.ForceState(CaptionClose, true, false);
            sb.AppendLine($"  close hover: fill {(CaptionClose.Background as SolidColorBrush)?.Color} glyph {(CaptionClose.Foreground as SolidColorBrush)?.Color}");
            Appearance.Set(Appearance.Settings with { ConsoleTextOpacityOn = true, ConsoleTextOpacity = 40 });
            await Task.Delay(200);
            sb.AppendLine($"  text 40 %: glyph {((Panel)CaptionClose.Content).Children[0].Opacity} button {CaptionClose.Opacity} strip part {LeftCaption.Opacity}");
            await Shot($"left-{t}-hover-40");
            ConsoleGlowButton.ForceState(CaptionClose, false, false);
        }
        // Maximise button: a click as Windows delivers it on the maximise region, then through its automation click.
        var mid = new PointStruct { X = (int)(Mid(CaptionMaximize) * scale), Y = (int)(16 * scale) };
        ClientToScreen(windowHwnd, ref mid);
        nint where = (nint)((mid.Y << 16) | (mid.X & 0xFFFF));
        SendMessageW(windowHwnd, 0x00A1, 9, where);
        SendMessageW(windowHwnd, 0x00A2, 9, where);
        await Task.Delay(600);
        sb.AppendLine($"maximise click: {windowed.State} icon {CaptionMaximizeIcon.Kind}; hit max {Hit(Mid(CaptionMaximize))} drag {Hit(Mid(DragSpace))}");
        Appearance.Set(Appearance.Settings with { ConsoleTextOpacityOn = false });
        foreach (var t in new[] { ElementTheme.Dark, ElementTheme.Light })
        {
            themeOverride = t;
            Root.RequestedTheme = t;
            await Task.Delay(300);
            var line = Descendants(CaptionMaximizeIcon).OfType<Microsoft.UI.Xaml.Shapes.Path>().First();
            sb.AppendLine($"restore icon {t}: {(line.Stroke as SolidColorBrush)?.Color} {line.StrokeThickness}, close {(CaptionClose.Foreground as SolidColorBrush)?.Color}");
            await Shot($"left-maximized-{t}");
        }
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(CaptionMaximize).GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
        await Task.Delay(600);
        sb.AppendLine($"restore click: {windowed.State} icon {CaptionMaximizeIcon.Kind}");
        // Double click on the drag space.
        var drag = new PointStruct { X = (int)(Mid(DragSpace) * scale), Y = (int)(16 * scale) };
        ClientToScreen(windowHwnd, ref drag);
        SendMessageW(windowHwnd, 0x00A3, 2, (nint)((drag.Y << 16) | (drag.X & 0xFFFF)));
        await Task.Delay(600);
        sb.AppendLine($"double click on the drag space: {windowed.State}");
        if (windowed.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized) windowed.Restore();
        await Task.Delay(500);
        // Through fullscreen and back, then off: the system buttons return.
        OnFullscreen(LeftFullscreen, new RoutedEventArgs());
        await Task.Delay(1000);
        OnFullscreen(LeaveFullscreen, new RoutedEventArgs());
        await Task.Delay(1000);
        sb.AppendLine($"after fullscreen: {AppWindow.TitleBar.PreferredHeightOption} system inset {AppWindow.TitleBar.RightInset} hit max {Hit(Mid(CaptionMaximize))} drag {Hit(Mid(DragSpace))}");
        themeOverride = themeBefore;
        fpsVisible = false;
        // 个性化 in a saved place, with its drag handle.
        Appearance.Set(before with { ConsoleTitleBarOrder = "Personalize,Fps,VmName" });
        arrangeItems = true;
        ShowTitleBarMenu(new Windows.Foundation.Point(300, 40));
        await Task.Delay(700);
        var moved = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).SelectMany(p => Descendants(p.Child).OfType<StackPanel>()).First(sp => sp.Children.Count > 10).Children.OfType<Button>().ToList();
        sb.AppendLine($"menu order Personalize,Fps,VmName: {string.Join(" | ", moved.Select(r => Descendants(r).OfType<TextBlock>().First().Text + (Descendants(r).OfType<ConsoleStrokeIcon>().Any(i => i.Kind == ConsoleIconKind.Grip && i.Visibility == Visibility.Visible) ? " =" : "")))}");
        titleBarMenu?.Hide();
        await Task.Delay(300);
        Appearance.Set(before);
        await Task.Delay(500);
        sb.AppendLine($"switched off: {AppWindow.TitleBar.PreferredHeightOption} system inset {AppWindow.TitleBar.RightInset} left {LeftCaption.Visibility}; {At(ThemeToggle)}; {At(Fullscreen)}; region {maximizeRect.Width}; FPS card {FpsOverlay.Visibility}; hit theme {Hit(Mid(ThemeToggle))} drag {Hit(Mid(DragSpace))}");
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint hWnd, ref PointStruct point);

    [LibraryImport("user32.dll")]
    private static partial nint SendMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    private static Border? SwitchKnob(DependencyObject row) =>
        Descendants(row).OfType<Border>().FirstOrDefault(b => b.Width == 10 && b.Height == 10 && b.CornerRadius.TopLeft == 5);

    private static string? SwitchState(DependencyObject row) =>
        SwitchKnob(row) is { } knob ? (knob.HorizontalAlignment == HorizontalAlignment.Right ? "on" : "off") : null;

    // Switch geometry in device pixels (relative to its 16 x 16 icon) and colours.
    private static string SwitchDetails(DependencyObject row, UIElement root, double scale)
    {
        if (SwitchKnob(row) is not { } knob || VisualTreeHelper.GetParent(knob) is not Grid box ||
            VisualTreeHelper.GetParent(box) is not Grid icon) return "no switch";
        var track = box.Children.OfType<Border>().First(b => b != knob);
        string Px(FrameworkElement e)
        {
            var r = e.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight));
            var o = icon.TransformToVisual(root).TransformPoint(default);
            return $"{(r.X - o.X) * scale:0.##},{(r.Y - o.Y) * scale:0.##} {r.Width * scale:0.##}x{r.Height * scale:0.##} at screen {r.X * scale:0.##},{r.Y * scale:0.##}";
        }
        return $"icon {icon.ActualWidth}x{icon.ActualHeight}; track {Px(track)} {(track.Background as SolidColorBrush)?.Color}; knob {Px(knob)} fill {(knob.Background as SolidColorBrush)?.Color} stroke {(knob.BorderBrush as SolidColorBrush)?.Color} {knob.BorderThickness.Left}";
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    // Screen rectangles (physical px) of the title-bar dropdowns, for a test driver that clicks them.
    private void WritePlaygroundButtons()
    {
        try
        {
            var origin = ProbeClientOrigin();
            double scale = Root.XamlRoot.RasterizationScale;
            var sb = new System.Text.StringBuilder();
            foreach (var (key, button) in new (string, FrameworkElement)[] { ("console-power-menu", Power), ("console-resolution-menu", Resolution),
                         ("console-zoom-menu", Zoom), ("console-session-menu", SessionMode), ("console-switcher-menu", Switcher),
                         ("screenshot", Screenshot), ("notice", ToolNotice), ("root", Root) })
            {
                if (button.Visibility != Visibility.Visible) continue;
                var at = button.TransformToVisual(null).TransformPoint(default);
                sb.AppendLine($"{key} {origin.X + at.X * scale:0} {origin.Y + at.Y * scale:0} {origin.X + (at.X + button.ActualWidth) * scale:0} {origin.Y + (at.Y + button.ActualHeight) * scale:0}");
            }
            sb.AppendLine($"fixed {(fixedSize is { } f ? $"{f.Width}x{f.Height}" : "auto")}");
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "exhyperv-playground-buttons.txt"), sb.ToString());
        }
        catch { }
    }

    private static readonly string PlaygroundLog = Path.Combine(Path.GetTempPath(), "exhyperv-playground-align.log");

    // After a real click has opened a menu: write its placement data, as the snapshot probe does.
    private async void RecordPlaygroundMenu(string key)
    {
        await Task.Delay(400);
        DumpMenuMetrics(key);
        string dump = Path.Combine(Path.GetTempPath(), $"exhyperv-{key}-{Root.ActualTheme}.txt");
        if (File.Exists(dump))
            File.AppendAllText(PlaygroundLog, $"=== {key} {DateTime.Now:HH:mm:ss.fff}\n{File.ReadAllText(dump)}");
    }

    // Real-screen alignment probe: open the menu from a button still shrunk by a press, as a click does.
    private static void ProbePress(Button anchor)
    {
        if (Environment.GetEnvironmentVariable("EXHYPERV_PROBE_PRESS") == "1")
            ConsoleGlowButton.ForceState(anchor, hover: true, press: true);
    }

    // Shows the pointer-over look on the index-th item of the open menu (a screenshot has no pointer).
    private void HoverMenuItem(int index)
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
            if (popup.Child is FrameworkElement child && FindAll<Button>(child).Skip(index).FirstOrDefault() is { } item)
                VisualStateManager.GoToState(item, "PointerOver", false);
    }

    // Snapshot check against Figma: the open menu's panel, rows and text positions in DIPs.
    private void DumpMenuMetrics(string key)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
            {
                if (popup.Child is not FrameworkElement child) continue;
                var presenter = FindAll<Border>(child).FirstOrDefault(b => b.Name == ConsoleMenuSurface.SurfaceName);
                if (presenter == null) sb.AppendLine($"popup child {child.GetType().Name}");
                if (presenter == null) continue;
                var anchor = key switch { "console-power-menu" => (FrameworkElement)Power, "console-resolution-menu" => Resolution, "console-session-menu" => SessionMode, "console-zoom-menu" => Zoom, _ => Switcher };
                // The probe's press ends here, as the pointer release after a click does.
                if (Environment.GetEnvironmentVariable("EXHYPERV_PROBE_PRESS") == "1" && anchor is Button pressedButton)
                    ConsoleGlowButton.ForceState(pressedButton, hover: true, press: false);
                var p0 = presenter.TransformToVisual(anchor).TransformPoint(default);
                double? buttonLead = FirstContentLeft((anchor as ContentControl)?.Content as DependencyObject, anchor);
                double? menuLead = FindAll<Button>(presenter).Select(b => FirstContentLeft(b, anchor)).FirstOrDefault(x => x != null);
                double scale = Root.XamlRoot.RasterizationScale;
                var origin = ProbeClientOrigin();
                var anchorAt = anchor.TransformToVisual(null).TransformPoint(default);
                var cardAt = presenter.TransformToVisual(null).TransformPoint(default);
                double s2 = Root.XamlRoot.RasterizationScale;
                sb.AppendLine($"SCREEN client-origin={origin.X},{origin.Y} anchor-left={origin.X + anchorAt.X * s2:0.#} expected-card-left={origin.X + cardAt.X * s2:0.#} button-first={origin.X + (anchorAt.X + (buttonLead ?? 0)) * s2:0.#}");
                foreach (var w in ProbePopupWindows())
                    sb.AppendLine($"SCREEN popup '{w.Class}' rect={w.Left},{w.Top},{w.Right},{w.Bottom} w={w.Right - w.Left} card-left-if-margin16={w.Left + ConsoleMenuSurface.ShadowMargin.Left * s2:0.#}");
                sb.AppendLine($"ALIGN button-first={buttonLead:0.##} menu-first={menuLead:0.##} diff={(menuLead - buttonLead):0.##} DIP (x{scale}: {(menuLead - buttonLead) * scale:0.##} px)");
                sb.AppendLine($"panel width={presenter.ActualWidth:0.#} height={presenter.ActualHeight:0.#} left-from-button={p0.X:0.#} top-from-button-bottom={p0.Y - anchor.ActualHeight:0.#}");
                foreach (var text in FindAll<TextBlock>(anchor)) 
                    sb.AppendLine($"button text '{text.Text}' left={text.TransformToVisual(anchor).TransformPoint(default).X:0.#}");
                foreach (var button in FindAll<Button>(presenter))
                {
                    var bp = button.TransformToVisual(presenter).TransformPoint(default);
                    var line = $"item x={bp.X:0.#} w={button.ActualWidth:0.#} h={button.ActualHeight:0.#}";
                    foreach (var text in FindAll<TextBlock>(button))
                    {
                        var tp = text.TransformToVisual(button).TransformPoint(default);
                        line += $" | '{text.Text}' x={tp.X:0.#} right={tp.X + text.ActualWidth:0.#} size={text.FontSize}";
                    }
                    foreach (var icon in FindAll<ConsoleStrokeIcon>(button))
                        line += $" | icon x={icon.TransformToVisual(button).TransformPoint(default).X:0.#} w={icon.ActualWidth:0.#}";
                    foreach (var image in FindAll<Image>(button))
                        line += $" | image x={image.TransformToVisual(button).TransformPoint(default).X:0.#}";
                    sb.AppendLine(line);
                }
            }
            File.WriteAllText(Path.Combine(Path.GetTempPath(), $"exhyperv-{key}-{Root.ActualTheme}.txt"), sb.ToString());
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(Path.GetTempPath(), $"exhyperv-{key}-error.txt"), ex.ToString()); }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var inner in FindAll<T>(child)) yield return inner;
        }
    }

    internal void ShowDebugFeedbackForSnapshot(string text)
    {
        Notify(text, InfoBarSeverity.Informational);
    }

    private void VerifyAppModeNavigation()
    {
        // The snapshot window has no VM monitor. Exercise the real menu callbacks
        // up to the point where the monitor would start a desktop connection.
        if (!isDebugSnapshotInstance) throw new InvalidOperationException();
        var preference = sessionState.Preference;
        bool available = enhancedAvailable;
        try
        {
            enhancedAvailable = true;
            foreach (var mode in new[] { ConsoleSessionMode.RdpBasic, ConsoleSessionMode.RdpEnhanced })
            {
                view = View.AppSession;
                appHasSavedCredentials = mode == ConsoleSessionMode.RdpEnhanced;
                DisplayApps(new[] { new Backend.ConsoleGuestApp("test", "test", null) });
                if (mode == ConsoleSessionMode.RdpBasic)
                {
                    appCatalogBusy = true;
                    ShowSwitchFreeze(null);
                }
                Render();
                var choices = SessionModeOptions();
                int external = choices.FindIndex(item => item.Label == L10n.Get("Settings_SuperSession"));
                int apps = choices.FindIndex(item => item.Label == L10n.Get("Settings_AppSession"));
                if (apps != 2 || (external >= 0 && external != 3))
                    throw new InvalidOperationException("App session must be third, followed by the optional external session.");
                var key = mode == ConsoleSessionMode.RdpBasic ? "Settings_Basic" : "Settings_Enhanced";
                var choice = choices.Single(item => item.Label == L10n.Get(key));
                if (!choice.Enabled || !SessionMode.IsEnabled || TitleStrip.Visibility != Visibility.Visible ||
                    !choices.Single(item => item.Label == L10n.Get("Settings_AppSession")).Selected ||
                    choices.Any(item => item.Label == L10n.Get("Console_AppSessionChangeCreds")) ||
                    choices.Any(item => item.Label == L10n.Get("Console_AppSessionForgetCreds")))
                    throw new InvalidOperationException("Unexpected app session menu.");
                choice.OnClick();
                if (view != View.Connecting || sessionState.Target != mode ||
                    PageContent.Visibility == Visibility.Visible || switchFreezeActive || switchSpinnerTimer.IsEnabled || !reconnect)
                    throw new InvalidOperationException($"Cannot return to {mode} from the application launcher.");
            }
        }
        finally
        {
            manualHandshake.Stop();
            Preferences.Remove(vm.Id);
            sessionState.Preference = preference;
            enhancedAvailable = available;
            reconnect = appHasSavedCredentials = false;
            ClearLauncher();
        }
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        Notice.Hide();
    }

    internal async Task ShutdownDebugSnapshotWindowAsync()
    {
        if (!isDebugSnapshotInstance) return;
        closing = true;
        capsuleTimer.Stop();
        Notice.Hide();
        autoResizeTimer.Stop();
        fpsTimer.Stop();
        await StopMonitoringAsync();
        AppWindow.Closing -= OnClosing;
        Close();
    }

    private static WriteableBitmap CreateDebugConsoleFrameBitmap(int width, int height)
    {
        var dst = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            double ny = (double)y / height;
            for (int x = 0; x < width; x++)
            {
                double nx = (double)x / width;
                byte b = (byte)Math.Clamp(52 + (int)(nx * 44) + (int)(Math.Sin(ny * Math.PI) * 34), 0, 255);
                byte g = (byte)Math.Clamp(26 + (int)(nx * 26) + (int)(Math.Sin(ny * Math.PI) * 20), 0, 255);
                byte r = (byte)Math.Clamp(12 + (int)(nx * 14), 0, 255);

                if (x >= 120 && x < width - 120 && y >= 64 && y < height - 96)
                {
                    if (y < 98) { r = 32; g = 38; b = 52; }
                    else { r = 20; g = 24; b = 34; }
                    if (x == 120 || x == width - 121 || y == 64 || y == height - 97)
                    {
                        r = 76; g = 194; b = 255;
                    }
                    else if (y >= 124 && y < 132 && x >= 152 && x < 480)
                    {
                        r = 230; g = 234; b = 240;
                    }
                    else if ((y >= 156 && y < 162 || y >= 180 && y < 186 || y >= 204 && y < 210) && x >= 152 && x < 560)
                    {
                        r = 96; g = 165; b = 250;
                    }
                }
                else if (y >= height - 42)
                {
                    r = 18; g = 20; b = 26;
                }

                int off = (y * width + x) * 4;
                dst[off] = b;
                dst[off + 1] = g;
                dst[off + 2] = r;
                dst[off + 3] = 255;
            }
        }
        var wb = new WriteableBitmap(width, height);
        using (var stream = wb.PixelBuffer.AsStream())
            stream.Write(dst, 0, dst.Length);
        wb.Invalidate();
        return wb;
    }
}
#endif
