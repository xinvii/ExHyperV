using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.App.UI.Shell;
using ExHyperV.Services;
using Microsoft.UI.Input;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow : Window
{
    // All registry and selection changes occur on the shell dispatcher.
    private static readonly Dictionary<Guid, ConsoleWindow> WindowsByVm = [];
    internal static event Action? AllWindowsClosed;
    private static bool exiting;
    private VmListItem vm;
    private readonly nint windowHwnd;
    private string? appliedTaskbarIdentityKey;
    private bool autoStartWhenStopped;
    private long connectRequestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    private readonly ThemeSettings theme;
    private readonly OverlappedPresenter windowed;
    private readonly DispatcherTimer capsuleTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    // 全屏顶栏展现延迟 on: the pointer has to stay at the top edge this long before the capsule shows.
    private readonly DispatcherTimer capsuleRevealTimer = new();
    private const double CapsuleRevealEdge = 8;
    private double lastRootPointerY = double.MaxValue;
    private Task switchWork = Task.CompletedTask;
    private ConsoleFileDropHost? fileDropHost;
    private bool droppingFiles;
    private Task dropWork = Task.CompletedTask;
    private Task? closeWork;
    private readonly CancellationTokenSource closingCts = new();
    private readonly CancellationToken closingToken;
    private volatile bool closing;
    private bool closed;
    private bool active, fullscreen, updatingFullscreen, updatingWindowSize, pinned = true, manualWindowSize, verifyFit, viewportReady, compositorBoostHeld;
    private double layoutScale;
    private RectInt32[] interactiveRects = [];
    private readonly ConsoleWindowResizeTracker autoResizes = new();
    private SizeInt32 lastWindowSize;
    private AppWindowPresenterKind lastPresenterKind = AppWindowPresenterKind.Overlapped;
    private OverlappedPresenterState lastPresenterState = OverlappedPresenterState.Restored;
    private readonly DispatcherTimer autoResizeTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer fpsTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int autoResizeAttempts;
    private static AppAppearance Appearance => ((App)Application.Current).Appearance;
    // Title strip height in DIPs; matches the standard 32px caption buttons. Fallback before layout.
    private const double TitleBarHeight = 32;
    // Set once the user toggles this window's theme; from then on the global theme no longer overrides it.
    // Lives only as long as the window.
    private ElementTheme? themeOverride;

    private ConsoleWindow(VmListItem target)
    {
        closingToken = closingCts.Token;
        vm = target;
        InitializeComponent();
        ConsoleGlowButton.Attach(ConsoleBrush, toolButtons = [
            AspectLockButton, Audio, Mic, Sas, Fps, Screenshot, ThemeToggle, Fullscreen,
            Pin, CapsuleAudio, CapsuleMic, CapsuleSas, CapsuleFps, CapsuleScreenshot, LeaveFullscreen,
            CaptionClose, CaptionMaximize, CaptionMinimize, LeftFullscreen,
            Switcher, Power, Resolution, Zoom, SessionMode, Quality, CapsuleQuality,
            CapsuleSwitcher, CapsulePower, CapsuleResolution, CapsuleZoom, CapsuleMode, CapsuleAspect, CapsuleTheme]);
        ConsoleGlowButton.SetWindowButton(CaptionClose, close: true);
        ConsoleGlowButton.SetWindowButton(CaptionMaximize);
        ConsoleGlowButton.SetWindowButton(CaptionMinimize);
        windowHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        userResizeWatch = new ConsoleUserResizeWatch(windowHwnd, OnUserResizedWindow)
        {
            CaptionRightClick = OnCaptionRightClick,
            IsOverMaximizeButton = IsOverCaptionMaximize,
            MaximizeButtonPointer = OnCaptionMaximizePointer
        };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragSpace);
        ApplyTaskbarIdentity();
        windowed = (OverlappedPresenter)AppWindow.Presenter;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        theme = ThemeSettings.CreateForWindowId(AppWindow.Id);
        theme.Changed += OnSystemTheme;
        Root.ActualThemeChanged += OnActualTheme;
        Appearance.Changed += OnAppearance;
        L10n.LanguageChanged += OnLanguage;
        Root.RequestedTheme = Appearance.Settings.Theme;
        ApplySavedWindowTheme();
        pinned = !Appearance.Settings.ConsoleCapsuleUnpinned;
        SyncNativeTheme();
        SyncCaptionButtons();
        TitleStrip.PointerEntered += (_, _) => HandlePointerLeftSurface();
        Capsule.PointerEntered += (_, _) => HandlePointerLeftSurface();
        var topBarPressed = new PointerEventHandler((_, _) => HandleTopBarPointerPressed());
        TitleStrip.AddHandler(UIElement.PointerPressedEvent, topBarPressed, true);
        Capsule.AddHandler(UIElement.PointerPressedEvent, topBarPressed, true);
        Root.Loaded += OnLoaded;
        TitleStrip.LayoutUpdated += OnTitleLayout;
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
        Activated += OnActivated;
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnRootPointerMoved), true);
        Surface.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnWheel), true);
        GpuScreen.CompositionScaleChanged += OnGpuScreenScaleChanged;
        capsuleTimer.Tick += (_, _) => { capsuleTimer.Stop(); AnimateCapsule(false); };
        capsuleRevealTimer.Tick += (_, _) =>
        {
            capsuleRevealTimer.Stop();
            if (fullscreen && !pinned && lastRootPointerY <= CapsuleRevealEdge)
            {
                capsuleTimer.Stop();
                AnimateCapsule(true);
            }
        };
        autoResizeTimer.Tick += (_, _) => OnAutoResizeTick();
        resizeSettleTimer.Tick += (_, _) => FadeOutResizeFreeze();
        resizeMaxHoldTimer.Tick += (_, _) => FadeOutResizeFreeze();
        resizeSafetyTimer.Tick += (_, _) => FadeOutResizeFreeze();
        switchSpinnerTimer.Tick += (_, _) => OnSwitchSpinnerTick();
        blankFrameRevealTimer.Tick += (_, _) => OnBlankFrameRevealTick();
        fpsTimer.Tick += (_, _) => UpdateFpsReadout();
        touchHoldTimer.Tick += OnTouchHoldTick;
        relativeExitTimer.Tick += OnRelativeExitTick;
        manualHandshake.Tick += ManualHandshakeExpired;
        firstFrameTimer.Tick += FirstFrameExpired;
        InitializeLauncher();
        Localize();
        Render();
    }

    internal static void Open(VmListItem target, bool autoStartIfStopped = false)
    {
        if (OpenOrGetCloseWork(target, autoStartIfStopped) is not { } pendingClose) return;
        _ = UiEvent.RunAsync(async () =>
        {
            Task? waitFor = pendingClose;
            while (waitFor != null)
            {
                await waitFor;
                waitFor = OpenOrGetCloseWork(target, autoStartIfStopped);
            }
        });
    }

    internal static bool TryActivateOpenWindow(Guid vmId, bool autoStartIfStopped = false)
    {
        if (exiting || !WindowsByVm.TryGetValue(vmId, out var existing)) return false;
        if (existing.closed || existing.closing || existing.closeWork is { IsCompleted: true } || existing.vm.Id != vmId)
            return false;
        RestoreAndActivateWindow(existing, autoStartIfStopped);
        return true;
    }

    internal static void SyncVmIdentity(Guid vmId, string? name = null, string? osIconName = null)
    {
        if (!WindowsByVm.TryGetValue(vmId, out var window)) return;
        window.DispatcherQueue.TryEnqueue(() =>
        {
            if (window.closing || window.closed || window.vm.Id != vmId) return;
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(name) && !string.Equals(window.vm.Name, name, StringComparison.Ordinal))
            {
                window.vm.Name = name;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(osIconName))
            {
                string normalized = OsIconSource.GetResourceName(osIconName);
                if (!string.Equals(window.vm.OsIconName, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    window.vm.OsIconName = normalized;
                    changed = true;
                }
            }
            if (changed)
            {
                window.ApplyTaskbarIdentity();
                window.Render();
            }
        });
    }

    private void ApplyTaskbarIdentity()
    {
        string iconName = OsIconSource.GetResourceName(vm.OsIconName);
        string identityKey = $"{vm.Id:N}|{vm.Name}|{iconName}";
        if (string.Equals(appliedTaskbarIdentityKey, identityKey, StringComparison.Ordinal)) return;
        appliedTaskbarIdentityKey = identityKey;
        var identity = ConsoleAppShortcutService.BuildConsoleIdentity(vm.Id, vm.Name, iconName);
        ConsoleAppShortcutService.ApplyWindowTaskbarIdentity(windowHwnd, identity);
        if (!string.IsNullOrWhiteSpace(identity.IconPath) && File.Exists(identity.IconPath))
            AppWindow.SetIcon(identity.IconPath);
        else
            AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
    }

    private static void RestoreAndActivateWindow(ConsoleWindow existing, bool autoStartIfStopped)
    {
        if (existing.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p)
            p.Restore();
        existing.Activate();
        SingleInstanceCoordinator.BringWindowToFront(existing.windowHwnd);
        if (autoStartIfStopped)
            existing.RequestAutoStartFromShortcut();
    }

    private void RequestAutoStartFromShortcut()
    {
        if (closing || closed || view == View.Disabled) return;
        if (powerState is Models.VmState.PoweredOff or Models.VmState.Saved or Models.VmState.Suspended or Models.VmState.FastSaved or Models.VmState.Hibernated)
        {
            autoStartWhenStopped = false;
            if (!busyPower) RunPower(Models.VmPowerAction.Start);
        }
        else if (powerState == null)
        {
            autoStartWhenStopped = true;
            RefreshSoon();
        }
    }

    private static Task? OpenOrGetCloseWork(VmListItem target, bool autoStartIfStopped)
    {
        while (!exiting)
        {
            if (!WindowsByVm.TryGetValue(target.Id, out var existing))
            {
                long requestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                if (target.IsRunning && PreferredMode(target.Id) == ConsoleSessionMode.External)
                    _ = AppBackend.Current.Console.InspectExtension(target.Id);
                var window = new ConsoleWindow(target)
                {
                    connectRequestedAt = requestedAt,
                    autoStartWhenStopped = autoStartIfStopped
                };
                WindowsByVm.Add(target.Id, window);
                try
                {
                    window.RestoreSavedBounds();
                }
                catch (Exception error)
                {
                    // A failed placement must not leave a half-opened window registered for this VM.
                    ExHyperV.App.Diagnostics.AppDiagnostics.Failure("Console", "RestoreBoundsFailed", error);
                }
                window.Activate();
                if (autoStartIfStopped)
                    SingleInstanceCoordinator.BringWindowToFront(window.windowHwnd);
                window.BeginMonitoring();
                window.KeepRestoredBounds();
                return null;
            }
            if (existing.closed || existing.closeWork is { IsCompleted: true } || existing.vm.Id != target.Id)
            {
                WindowsByVm.Remove(target.Id);
                continue;
            }
            if (existing.closing)
            {
                // A reentrant activation can arrive before RequestClose publishes its task.
                return existing.closeWork;
            }

            RestoreAndActivateWindow(existing, autoStartIfStopped);
            return null;
        }
        return null;
    }

    private void RequestSwitch(VmListItem target)
    {
        if (switchWork.IsCompleted)
            switchWork = SwitchAsync(target);
    }

    private async Task SwitchAsync(VmListItem target)
    {
        if (closing || exiting) return;
        var previous = vm;
        if (WindowsByVm.ContainsKey(target.Id)) { Open(target); return; }
        long requestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ++powerGeneration;
        ++appSessionGeneration;
        appAccount = null;
        appHasSavedCredentials = false;
        appSignInRejected = false;
        busyPower = false;
        busyEnableConsole = false;
        consoleEnablePending = false;
        activePowerAction = null;
        confirmation?.Hide();
        Switcher.IsEnabled = false;
        SetView(View.Connecting);
        DetachAppSessionKeepRunning();
        await UiEvent.WaitBoundedAsync(appListWork, UiEvent.ShutdownDrainTimeout, "Console.AppList");
        await StopMonitoringAsync();
        if (closing || exiting) return;
        await externalMuteSave;
        if (closing || exiting) return;

        // Another window can claim the target while this window drains its previous session.
        bool switched = WindowsByVm.TryAdd(target.Id, this);
        if (switched)
        {
            SaveWindowBounds();
            autoStartWhenStopped = false;
            vm = target;
            ApplySavedWindowTheme();
            SyncNativeTheme();
            RemoveVmMapping(previous.Id);
            ApplyTaskbarIdentity();
            connectRequestedAt = requestedAt;
        }
        Switcher.IsEnabled = true;
        BeginMonitoring();
        if (!switched) Open(target);
    }

    private void RemoveVmMapping(Guid id)
    {
        if (WindowsByVm.TryGetValue(id, out var owner) && ReferenceEquals(owner, this))
            WindowsByVm.Remove(id);
    }

    internal static bool HasOpenWindows => WindowsByVm.Count > 0;

    internal static Task CloseAllAsync()
    {
        exiting = true;
        return Task.WhenAll(WindowsByVm.Values.Distinct().ToArray().Select(w => w.RequestClose()));
    }

    internal static Task PrepareForExternalAppLaunchAsync(Guid vmId, Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () =>
        {
            try
            {
                if (WindowsByVm.TryGetValue(vmId, out var win) && !win.closing && !win.IsAppSession)
                {
                    ++win.switchVersion;
                    win.opening?.Cancel();
                    win.manualHandshake.Stop();
                    win.reconnect = false;
                    win.retryPending = false;
                    win.fastModeSwitch = false;
                    await win.DropConnectionAsync();
                    if (!win.closing && win.vm.Id == vmId && !win.IsAppSession)
                        win.SetView(View.Disconnected);
                }
            }
            finally
            {
                tcs.TrySetResult();
            }
        }))
        {
            tcs.TrySetResult();
        }
        return tcs.Task;
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        _ = RequestClose();
    }

    private Task RequestClose() => closeWork ??= CloseConsoleAsync();

    private async Task CloseConsoleAsync()
    {
        SaveWindowBounds();
        closing = true;
        closingCts.Cancel();
        SyncCompositorBoost();
        Volatile.Write(ref fpsTracking, 0);
        fpsTimer.Stop();
        ++powerGeneration;
        ++appSessionGeneration;
        appAccount = null;
        busyPower = false;
        busyEnableConsole = false;
        consoleEnablePending = false;
        activePowerAction = null;
        confirmation?.Hide();
        Root.IsHitTestVisible = false;
        if (fullscreen) AppWindow.SetPresenter(windowed);
        AppWindow.Hide();
        pollLifetime?.Cancel();
        await UiEvent.WaitBoundedAsync(switchWork, UiEvent.ShutdownDrainTimeout, "Console.Switch");
        if (exiting) await StopAppSessionWatchAsync();
        else DetachAppSessionKeepRunning();
        await UiEvent.WaitBoundedAsync(appListWork, UiEvent.ShutdownDrainTimeout, "Console.AppList");
        await StopMonitoringAsync();
        await UiEvent.WaitBoundedAsync(externalMuteSave, UiEvent.ShutdownDrainTimeout, "Console.MuteSave");
        AppWindow.Closing -= OnClosing;
        await UiEvent.WaitBoundedAsync(dropWork, UiEvent.ShutdownDrainTimeout, "Console.Drop");
        ConsoleAppShortcutService.ClearWindowTaskbarIdentity(windowHwnd);
        Close();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closing = true;
        closed = true;
        RemoveVmMapping(vm.Id);
        fileDropHost?.Dispose();
        aspectLock?.Dispose();
        userResizeWatch?.Dispose();
        aspectLock = null;
        FlushLastDisplaySize();
        Appearance.Changed -= OnAppearance;
        L10n.LanguageChanged -= OnLanguage;
        theme.Changed -= OnSystemTheme;
        AppWindow.Changed -= OnAppWindowChanged;
        TitleStrip.LayoutUpdated -= OnTitleLayout;
        Root.ActualThemeChanged -= OnActualTheme;
        if (Root.XamlRoot is { } root) root.Changed -= OnRootChanged;
        GpuScreen.CompositionScaleChanged -= OnGpuScreenScaleChanged;
        ReleaseCompositorBoost();
        DisposeDisplay();
        closingCts.Dispose();
        capsuleTimer.Stop();
        Notice.Hide();
        autoResizeTimer.Stop();
        blankFrameRevealTimer.Stop();
        ClearResizeFreeze();
        ClearSwitchFreeze();
        fpsTimer.Stop();
        if (WindowsByVm.Count == 0)
        {
            GC.Collect(2, GCCollectionMode.Optimized, false);
            if (!exiting)
            {
                try { AllWindowsClosed?.Invoke(); }
                catch { }
            }
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= OnLoaded;
        EnsureCursorHost();
        fileDropHost = new(WinRT.Interop.WindowNative.GetWindowHandle(this), paths =>
        {
            if (!closing && dropWork.IsCompleted)
                dropWork = UiEvent.RunAsync(() => DropFilesAsync(paths), _ => Notify(L10n.Get("Console_ClipboardFailed")));
        });
        Root.XamlRoot.Changed += OnRootChanged;
        AppWindow.Changed += OnAppWindowChanged;
        lastWindowSize = AppWindow.Size;
        UpdateLayoutMetrics();
        verifyFit = true;
        if (Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0)
        {
            viewportReady = true;
            verifyFit = false;
            FitWindowToAspect();
        }
        OnActualTheme(Root, EventArgs.Empty);
    }

    private void OnRootChanged(XamlRoot root, XamlRootChangedEventArgs args) => UpdateLayoutMetrics();

    private async Task DropFilesAsync(string[] paths)
    {
        var session = connection;
        if (session?.BackendId == ConsoleBackendIds.RdpBasic)
        {
            Notify(L10n.Get("Console_DropEnhancedOnly"), InfoBarSeverity.Informational);
            return;
        }
        if (session is not IConsoleFileClipboard fileClip || clipboard is not { } bridge ||
            relativeMouseActive || !sessionState.Allows(ConsoleCapabilities.Clipboard) || !sessionState.Allows(ConsoleCapabilities.Input) ||
            confirmation != null) return;
        if (!Granted(ConsoleCapabilities.Input) && ConsoleBackend.GetDesktopControls(session) is not { CanTakeControl: true })
            return;
        droppingFiles = true;
        try
        {
            if (!active)
            {
                TaskCompletionSource activated = new(TaskCreationOptions.RunContinuationsAsynchronously);
                void Ready(object sender, WindowActivatedEventArgs e)
                {
                    if (e.WindowActivationState != WindowActivationState.Deactivated) activated.TrySetResult();
                }
                Activated += Ready;
                try
                {
                    Activate();
                    if (!active) await activated.Task.WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (TimeoutException) { return; }
                finally { Activated -= Ready; }
            }
            if (!Granted(ConsoleCapabilities.Input))
            {
                if (!await TryAcquireInputControlAsync()) return;
            }
            if (!fileClip.IsFileClipboardReady)
            {
                long waitUntil = Environment.TickCount64 + 1500;
                while (!fileClip.IsFileClipboardReady && Environment.TickCount64 < waitUntil)
                {
                    if (closing || !active || session != connection || bridge != clipboard) return;
                    await Task.Delay(25);
                }
            }
            if (!fileClip.IsFileClipboardReady || !Granted(ConsoleCapabilities.Clipboard) || !Granted(ConsoleCapabilities.Input))
                return;
            if (bridge != clipboard || relativeMouseActive || !FocusGuestSurface()) return;
            bool pasted = await bridge.DropAsync(paths, () => !closing && active && session == connection && bridge == clipboard &&
                !relativeMouseActive && Granted(ConsoleCapabilities.Clipboard) && FocusGuestSurface());
            if (closing || !active || session != connection || bridge != clipboard) return;
            if (!pasted) Notify(L10n.Get("Console_ClipboardFailed"));
        }
        finally { droppingFiles = false; }
    }
    private void OnTitleLayout(object? sender, object args) => UpdateLayoutMetrics();

    private void TrackAutoResize(SizeInt32 from, SizeInt32 to)
    {
        long grace = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(0.6 * System.Diagnostics.Stopwatch.Frequency);
        autoResizes.Track(from.Width, from.Height, to.Width, to.Height, grace);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        var kind = sender.Presenter.Kind;
        var state = windowed.State;
        var currentSize = sender.Size;
        var previousSize = lastWindowSize;
        TrackRestoredBounds();
        if (fullscreen && !updatingFullscreen && !closing && kind != AppWindowPresenterKind.FullScreen)
        {
            SetFullscreen(false);
            return;
        }
        lastWindowSize = currentSize;
        bool stateChanged = kind != lastPresenterKind || state != lastPresenterState;
        lastPresenterKind = kind;
        lastPresenterState = state;
        SyncCompositorBoost();
        if (stateChanged && !closing) SyncMaximizeButton();
        if (updatingFullscreen) return;
        if (args.DidSizeChange && !closing && viewportReady)
            StretchSwapChainForClientSize(sender.ClientSize.Width, sender.ClientSize.Height);
        if (updatingWindowSize) return;
        if (stateChanged && state == OverlappedPresenterState.Restored && !closing && !fullscreen && viewportReady)
        {
            autoResizes.Clear();
            if (previousSize.Width > 0 && previousSize.Height > 0)
                TrackAutoResize(previousSize, currentSize);
            immediateResizePending = !SupportsDynamicExternalDisplay;
            if (!manualWindowSize)
            {
                FitWindowToAspect();
                if (UsesGuestDesktopScale) RestoreGuestSizeIfNeeded();
            }
            else SchedulePresenterResize();
            return;
        }
        if (!args.DidSizeChange || closing || fullscreen || !viewportReady || state != OverlappedPresenterState.Restored || stateChanged)
        {
            if (stateChanged && !closing) immediateResizePending = !SupportsDynamicExternalDisplay;
            if (args.DidSizeChange && viewportReady)
            {
                autoResizes.Clear();
                if (!closing && stateChanged && SupportsDynamicExternalDisplay) ScheduleAutoGuestResize(delayMs: 200);
                else if (!closing && !fullscreen) ScheduleAutoGuestResize(immediate: stateChanged);
            }
            return;
        }
        if (previousSize.Width > 0 && currentSize == previousSize) return;
        if (autoResizes.TryConsume(currentSize.Width, currentSize.Height, System.Diagnostics.Stopwatch.GetTimestamp()))
            return;
        // A drag corrected by the aspect lock is settled once, on WM_EXITSIZEMOVE (OnAspectResizeEnded).
        if (aspectLock?.IsAdjustingResize == true) return;
        fixedSize = null;
        manualWindowSize = true;
        RememberDisplay();
        ScheduleAutoGuestResize();
    }

    private void FitWindowToAspect(int? frameWidth = null, int? frameHeight = null)
    {
        if (closing || fullscreen || keepRestoredBounds || (!UsesGuestDesktopScale && zoom != 0) || windowed.State != OverlappedPresenterState.Restored)
            return;
        if (!viewportReady || Root.XamlRoot is not { } root)
        {
            verifyFit = true;
            return;
        }

        bool enhancedDynamic = TargetEnhanced && DisplayModes == null && fixedSize == null && frameWidth is not > 0;
        (int w, int h) = frameWidth is > 0 && frameHeight is > 0
            ? (frameWidth.Value, frameHeight.Value)
            : fixedSize is { } preset && TargetEnhanced && DisplayModes == null
                ? preset
                : enhancedDynamic
                    ? requestedSize
                    : liveSize is { } live
                        ? live
                        : TargetEnhanced || sessionState.Target == ConsoleSessionMode.External ? requestedSize : (1024, 768);
        if (UsesLocalDesktopScale && fixedSize is { } physical) (w, h) = physical;
        if (w <= 0 || h <= 0) return;

        double scale = HostScaleFactor();
        double titleDip = TitleStrip.ActualHeight > 0 ? TitleStrip.ActualHeight : TitleBarHeight;

        // Auto: the guest follows the window, so a window that already has a size keeps it. Only a new one
        // without saved bounds takes the default size.
        if (enhancedDynamic && windowSized) return;
        windowSized = true;

        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var outer = AppWindow.Size;
        var client = AppWindow.ClientSize;
        int frameW = outer.Width > 0 && client.Width > 0 && outer.Width >= client.Width
            ? outer.Width - client.Width
            : Viewport.ActualWidth > 0 && outer.Width > 0
                ? Math.Max(0, outer.Width - (int)Math.Round(Viewport.ActualWidth * scale))
                : (int)Math.Round(16 * scale);
        int titlePx = (int)Math.Round(titleDip * scale);
        int frameAndTitleH = outer.Height > 0 && client.Height > 0 && outer.Height >= client.Height
            ? ConsoleDisplayPolicy.WindowChromeHeight(outer.Height, client.Height, titlePx, ViewportPixelHeight(scale))
            : Viewport.ActualHeight > 0 && outer.Height > 0
                ? Math.Max(0, outer.Height - (int)Math.Round(Viewport.ActualHeight * scale))
                : (int)Math.Round((titleDip + 8) * scale);
        normalChrome = (frameW, frameAndTitleH, scale);

        var (minViewW, maxViewW, minViewH, maxViewH) = ViewportLimits(work, frameW, frameAndTitleH, scale);

        bool matchFramePixels = ((TargetEnhanced && DisplayModes == null) || SupportsDynamicExternalDisplay) && fixedSize != null;
        (int viewW, int viewH) = ConsoleDisplayPolicy.ComputeRestoredViewportSize(
            w, h, scale, matchFramePixels, minViewW, maxViewW, minViewH, maxViewH);

        int targetOuterW = viewW + frameW;
        int targetOuterH = viewH + frameAndTitleH;
        if (outer.Width == targetOuterW && outer.Height == targetOuterH) return;

        var requested = new SizeInt32(targetOuterW, targetOuterH);
        TrackAutoResize(outer, requested);
        updatingWindowSize = true;
        try
        {
            AppWindow.Resize(requested);

            var updated = AppWindow.Size;
            lastWindowSize = updated;
            if (updated.Width != requested.Width || updated.Height != requested.Height)
                TrackAutoResize(outer, updated);
            var pos = AppWindow.Position;
            int nextX = Math.Clamp(pos.X, work.X, Math.Max(work.X, work.X + work.Width - updated.Width));
            int nextY = Math.Clamp(pos.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - updated.Height));
            if (nextX != pos.X || nextY != pos.Y) AppWindow.Move(new PointInt32(nextX, nextY));
        }
        finally
        {
            updatingWindowSize = false;
        }
    }

    // The window has been given a size (saved bounds or a first fit).
    private bool windowSized;
    // What a normal window needs around the guest picture, in pixels at that scale.
    private (int Width, int Height, double Scale)? normalChrome;

    private (int MinW, int MaxW, int MinH, int MaxH) ViewportLimits(RectInt32 work, int chromeW, int chromeH, double scale)
    {
        int minOuterW = windowed.PreferredMinimumWidth ?? (int)Math.Ceiling(760 * scale);
        int minOuterH = windowed.PreferredMinimumHeight ?? (int)Math.Ceiling(440 * scale);
        int minW = Math.Max(320, minOuterW - chromeW), minH = Math.Max(200, minOuterH - chromeH);
        return (minW, Math.Max(minW, work.Width - chromeW), minH, Math.Max(minH, work.Height - chromeH));
    }

    // The viewport sizes a normal window can have on the display it is on now. A maximised or fullscreen
    // window has other borders, so it goes by those of its normal size.
    private (int MinW, int MaxW, int MinH, int MaxH) NormalViewportLimits()
    {
        double scale = HostScaleFactor();
        var outer = AppWindow.Size;
        var client = AppWindow.ClientSize;
        if (!fullscreen && windowed.State == OverlappedPresenterState.Restored && outer.Width >= client.Width && client.Width > 0)
        {
            double titleDip = TitleStrip.ActualHeight > 0 ? TitleStrip.ActualHeight : TitleBarHeight;
            normalChrome = (outer.Width - client.Width, ConsoleDisplayPolicy.WindowChromeHeight(
                outer.Height, client.Height, (int)Math.Round(titleDip * scale), ViewportPixelHeight(scale)), scale);
        }
        var chrome = normalChrome is { } known && known.Scale == scale
            ? (known.Width, known.Height)
            : (Width: (int)Math.Ceiling(15 * scale), Height: (int)Math.Ceiling((TitleBarHeight + 8) * scale) + 1);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        return ViewportLimits(work, chrome.Width, chrome.Height, scale);
    }

    private int ViewportPixelHeight(double scale) => (int)Math.Round(Viewport.ActualHeight * scale);

    // A preset resolution keeps its picture 1:1: once the layout has settled, a normal window whose viewport is
    // a few pixels off the picture (also one reopened at its saved size) takes exactly those pixels.
    private bool presetFitQueued;
    private SizeInt32 presetFitResult;

    private void QueuePresetFit()
    {
        if (presetFitQueued || closing || fixedSize == null) return;
        presetFitQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            presetFitQueued = false;
            FitWindowToPresetPixels();
        });
    }

    private void FitWindowToPresetPixels()
    {
        if (closing || fullscreen || updatingFullscreen || updatingWindowSize || !viewportReady || Root.XamlRoot == null ||
            fixedSize == null || liveSize is not { } live || !UsesGuestDesktopScale || UsesLocalDesktopScale ||
            IsWindowExpandedOrArranged() || aspectLock?.IsAdjustingResize == true)
            return;

        double scale = HostScaleFactor();
        var outer = AppWindow.Size;
        var client = AppWindow.ClientSize;
        int viewW = (int)Math.Round(Viewport.ActualWidth * scale), viewH = ViewportPixelHeight(scale);
        double titleDip = TitleStrip.ActualHeight > 0 ? TitleStrip.ActualHeight : TitleBarHeight;
        // The layout still belongs to an earlier window size: its next size change asks again.
        if (Math.Abs(client.Width - viewW) > ConsoleDisplayPolicy.LayoutTolerance ||
            Math.Abs(client.Height - (int)Math.Round(titleDip * scale) - viewH) > ConsoleDisplayPolicy.LayoutTolerance)
            return;
        if (!ConsoleDisplayPolicy.TryComputePresetCorrection(viewW, viewH, live.Width, live.Height, out int growW, out int growH))
        {
            presetFitResult = default;
            return;
        }
        // Already corrected to this size and still off: leave it, never resize back and forth.
        if (outer == presetFitResult) return;
        var requested = new SizeInt32(outer.Width + growW, outer.Height + growH);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        if (requested.Width > work.Width || requested.Height > work.Height) return;

        Diagnostics.AppDiagnostics.Write("Resize", "PresetFit", $"frame={live.Width}x{live.Height} viewport={viewW}x{viewH} grow={growW}x{growH}");
        TrackAutoResize(outer, requested);
        updatingWindowSize = true;
        try
        {
            AppWindow.Resize(requested);
            var updated = AppWindow.Size;
            lastWindowSize = presetFitResult = updated;
            if (updated.Width != requested.Width || updated.Height != requested.Height)
                TrackAutoResize(outer, updated);
        }
        finally
        {
            updatingWindowSize = false;
        }
    }

    // After the user's own edge drag, once the guest has taken its new resolution, a normal window gives up
    // the last few pixels it has over the guest picture so the picture shows 1:1 with no strip around it.
    // Only within a few seconds of the drag; maximised, snapped and fullscreen windows keep their size.
    private long pixelFitUntil;

    private void ArmPixelFit()
    {
        pixelFitUntil = System.Diagnostics.Stopwatch.GetTimestamp() + 5 * System.Diagnostics.Stopwatch.Frequency;
        // The guest may already fit (a drag under the resize threshold): fit once the drag has settled.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, TryFitWindowToGuestPixels);
    }

    private bool IsWindowExpandedOrArranged() =>
        windowed.State != OverlappedPresenterState.Restored || ConsoleUserResizeWatch.IsArranged(windowHwnd);

    private void TryFitWindowToGuestPixels()
    {
        if (pixelFitUntil == 0) return;
        if (System.Diagnostics.Stopwatch.GetTimestamp() > pixelFitUntil || closing || fullscreen || updatingFullscreen ||
            IsWindowExpandedOrArranged() || view != View.Connected)
        {
            pixelFitUntil = 0;
            return;
        }
        // Only a guest that follows the window, at its own pixels (a local desktop scale stretches on purpose).
        if (fixedSize != null || UsesLocalDesktopScale || !ShouldAutoResizeGuest() || liveSize is not { } live ||
            Root.XamlRoot == null || !viewportReady)
            return;
        // Still waiting for the guest to take the resolution for this window size.
        if (ViewportNeedsGuestResize(live.Width, live.Height) || resizeTargetSize != null) return;

        double scale = HostScaleFactor();
        int viewW = (int)Math.Round(Viewport.ActualWidth * scale);
        int viewH = (int)Math.Round(Viewport.ActualHeight * scale);
        pixelFitUntil = 0;
        if (!ConsoleDisplayPolicy.TryComputePixelFitShrink(viewW, viewH, live.Width, live.Height, out int shrinkW, out int shrinkH))
            return;

        var outer = AppWindow.Size;
        var requested = new SizeInt32(outer.Width - shrinkW, outer.Height - shrinkH);
        if (requested.Width <= 0 || requested.Height <= 0) return;
        Diagnostics.AppDiagnostics.Write("Resize", "PixelFit", $"frame={live.Width}x{live.Height} viewport={viewW}x{viewH} shrink={shrinkW}x{shrinkH}");
        TrackAutoResize(outer, requested);
        updatingWindowSize = true;
        try
        {
            AppWindow.Resize(requested);
            var updated = AppWindow.Size;
            lastWindowSize = updated;
            if (updated.Width != requested.Width || updated.Height != requested.Height)
                TrackAutoResize(outer, updated);
        }
        finally
        {
            updatingWindowSize = false;
        }
    }

    private void SetPreferredMinimumSize(int? minWidth, int? minHeight = null)
    {
        bool widthChanged = minWidth.HasValue && windowed.PreferredMinimumWidth != minWidth.Value;
        bool heightChanged = minHeight.HasValue && windowed.PreferredMinimumHeight != minHeight.Value;
        if (!widthChanged && !heightChanged) return;
        var before = AppWindow.Size;
        updatingWindowSize = true;
        try
        {
            if (widthChanged) windowed.PreferredMinimumWidth = minWidth!.Value;
            if (heightChanged) windowed.PreferredMinimumHeight = minHeight!.Value;
        }
        finally
        {
            updatingWindowSize = false;
        }
        var after = AppWindow.Size;
        lastWindowSize = after;
        if (after.Width != before.Width || after.Height != before.Height)
            TrackAutoResize(before, after);
    }

    private void UpdateLayoutMetrics()
    {
        if (Root.XamlRoot is not { } root || closing) return;
        double scale = root.RasterizationScale;
        if (scale != layoutScale)
        {
            layoutScale = scale;
            SetPreferredMinimumSize((int)Math.Ceiling(760 * scale), (int)Math.Ceiling(440 * scale));
            SizeSurface();
            hasNativeShape = false;
            UpdateCursorShape();
            if (view == View.Connected && SupportsDynamicExternalDisplay && CanChangeDisplay &&
                ConsoleBackend.GetDesktopControls(connection) is { HasControl: true } controls)
            {
                if (fixedSize is { } size && desktopScale == 0)
                {
                    uint nextScale = EffectiveDesktopScale(size.Width);
                    if (nextScale != appliedGuestScale)
                        EnqueueExternalDisplayResize(controls.Connection, 0, 0, nextScale, dynamic: false, userInitiated: false);
                }
                else ScheduleAutoGuestResize();
            }
            else if (view == View.Connected && IsEnhanced && CanChangeDisplay && DisplayModes == null)
            {
                if (fixedSize is { } preset && desktopScale == 0 && connection?.Video?.SupportsResize == true)
                {
                    uint nextScale = EffectiveDesktopScale(preset.Width);
                    if (nextScale != appliedGuestScale && connection.Video.Resize(preset.Width, preset.Height, nextScale))
                        appliedGuestScale = nextScale;
                }
                else
                {
                    ScheduleAutoGuestResize();
                }
            }
        }
        double inset = captionLeft ? 0 : Math.Max(0, AppWindow.TitleBar.RightInset / scale);
        if (CaptionInset.Width.Value != inset) CaptionInset.Width = new GridLength(inset);
        const double MinDragDip = 56;
        double trailing = TrailingActions.ActualWidth;
        // The switcher sits in Actions (so 位置调节 can move it): leave it out of the tools' width, or its
        // own MaxWidth below would depend on itself.
        double tools = Math.Max(0, Actions.ActualWidth - (Switcher.Visibility == Visibility.Visible ? Switcher.ActualWidth + Switcher.Margin.Right + Actions.Spacing : 0));
        if (captionLeft) tools += LeftCaption.ActualWidth + LeftCaption.Margin.Right + TrailingActions.Margin.Left;
        if (Actions.ActualWidth > 0)
        {
            // The switcher hugs its content; reserve its current width, at most 96 DIP.
            double switcherDip = Math.Min(96, Switcher.ActualWidth > 0 ? Switcher.ActualWidth : 96);
            double minClientDip = Math.Max(760, Math.Ceiling(switcherDip + tools + trailing + inset + MinDragDip + 16));
            int frameW = AppWindow.Size.Width >= AppWindow.ClientSize.Width ? AppWindow.Size.Width - AppWindow.ClientSize.Width : 0;
            int minOuterPx = (int)Math.Ceiling(minClientDip * scale) + frameW;
            SetPreferredMinimumSize(minOuterPx);
        }
        double limit = Math.Clamp(Root.ActualWidth - inset - tools - trailing - MinDragDip - 16, 96, 248);
        if (Switcher.MaxWidth != limit) Switcher.MaxWidth = limit;
        var end = Actions.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(Actions.ActualWidth, 0));
        // The own window buttons reach the very top (and corner) of a maximised window, like the system's.
        int topPx = captionLeft && windowed.State == OverlappedPresenterState.Maximized ? 0 : (int)Math.Round(1 * scale);
        int bottomPx = (int)Math.Ceiling(Math.Max(0, TitleStrip.ActualHeight - 1) * scale);
        var rectList = new List<RectInt32>(3);
        maximizeRect = default;
        if (!fullscreen && end.X > 0 && bottomPx > topPx)
        {
            int endPx = (int)Math.Ceiling(end.X * scale);
            if (captionLeft && CaptionMaximize.ActualWidth > 0)
            {
                // The maximise button is left out: it is the system's maximise region (snap layouts).
                int close = (int)Math.Floor(CaptionClose.TransformToVisual(Root).TransformPoint(default).X * scale);
                double maxLeft = CaptionMaximize.TransformToVisual(Root).TransformPoint(default).X;
                int from = (int)Math.Floor(maxLeft * scale), to = (int)Math.Ceiling((maxLeft + CaptionMaximize.ActualWidth) * scale);
                maximizeRect = new RectInt32(from, topPx, to - from, bottomPx - topPx);
                rectList.Add(new RectInt32(close, topPx, from - close, bottomPx - topPx));
                rectList.Add(new RectInt32(to, topPx, endPx - to, bottomPx - topPx));
            }
            else rectList.Add(new RectInt32(0, topPx, endPx, bottomPx - topPx));
        }
        if (!fullscreen && trailing > 0 && bottomPx > topPx)
        {
            // The right-hand button column sits outside the left block, so it needs its own passthrough rect.
            var start = TrailingActions.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
            int leftPx = (int)Math.Floor(start.X * scale);
            int widthPx = (int)Math.Ceiling((start.X + trailing) * scale) - leftPx;
            rectList.Add(new RectInt32(leftPx, topPx, widthPx, bottomPx - topPx));
        }
        RectInt32[] rects = [.. rectList];
        if (!interactiveRects.SequenceEqual(rects))
        {
            interactiveRects = rects;
            var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            nonClient.SetRegionRects(NonClientRegionKind.Passthrough, rects);
        }
        SyncMaximizeRegion();
        if (fullscreen)
        {
            var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            nonClient.SetRegionRects(NonClientRegionKind.Caption, []);
        }
    }

    private void OnAppearance(object? sender, EventArgs e)
    {
        if (themeOverride == null) Root.RequestedTheme = Appearance.Settings.Theme;
        SyncNativeTheme();
        Render();
    }

    // Title strip theme button: switches only this console window (the app theme is left alone) and is
    // remembered for this VM, so its console reopens in the same theme.
    private void OnThemeToggle(object sender, RoutedEventArgs args)
    {
        themeOverride = Root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        Root.RequestedTheme = themeOverride.Value;
        string saved = themeOverride == ElementTheme.Light ? "Light" : "Dark";
        PersistSetting(Appearance.Settings.WithVmConsole(vm.Id, p => p with { WindowTheme = saved }));
    }

    private void ApplySavedWindowTheme()
    {
        themeOverride = Appearance.Settings.GetVmConsolePreference(vm.Id).WindowTheme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => null
        };
        Root.RequestedTheme = themeOverride ?? Appearance.Settings.Theme;
    }

    // The system caption buttons take the same theme colours as the tool buttons beside them.
    private Button[] toolButtons = [];
    private ConsoleUserResizeWatch? userResizeWatch;

    // Set while the user has the window maximised or fullscreen: the preset resolution chosen before,
    // which runs as Auto (following the window) until the window is back to normal size.
    private (int Width, int Height)? expandedPreset;
    private bool expanded;

    // The user's own window sizing (the app's resizes for a preset, the aspect lock's fit, DPI changes
    // and restored bounds never come here):
    //   edge drag              a preset gives way to Auto for good, and Auto is remembered for this VM
    //   maximise / fullscreen  a preset runs as Auto for the time being; the saved choice stays the preset
    //   back to normal size    the preset chosen before comes back, unless a resolution was chosen meanwhile
    private void OnUserResizedWindow(ConsoleUserResize kind)
    {
        if (closing) return;
        switch (kind)
        {
            case ConsoleUserResize.EdgeDrag:
                // Dragging a maximised window off its place ends the maximised spell as well.
                expanded = false;
                expandedPreset = null;
                ArmPixelFit();
                if (fullscreen || fixedSize == null) return;
                fixedSize = null;
                manualWindowSize = true;
                RememberDisplay();
                ScheduleAutoGuestResize();
                Render();
                break;
            case ConsoleUserResize.Maximize:
                EnterExpanded();
                break;
            case ConsoleUserResize.RestoreFromMaximized:
                // After the system has restored the window, so the preset fits the restored size.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, LeaveExpanded);
                break;
        }
    }

    private void EnterExpanded()
    {
        if (expanded) return;
        expanded = true;
        expandedPreset = fixedSize;
        if (fixedSize == null) return;
        fixedSize = null;
        ScheduleAutoGuestResize();
        Render();
    }

    private void LeaveExpanded()
    {
        if (!expanded || closing || fullscreen || windowed.State == OverlappedPresenterState.Maximized) return;
        expanded = false;
        var preset = expandedPreset;
        expandedPreset = null;
        if (preset is { } size && fixedSize == null) RestorePreset(size);
    }

    // A resolution chosen in the menu while maximised or fullscreen is the user's new choice: the preset
    // from before is not brought back.
    private void ForgetExpandedPreset() => expandedPreset = null;

    // Applies a preset again as its menu item does (without the menu's control and capability prompts).
    private void RestorePreset((int Width, int Height) size)
    {
        if (!CanChangeDisplay)
        {
            fixedSize = requestedSize = size;
            RememberDisplay();
            Render();
            return;
        }
        ResetWindowFit();
        if (DisplayModes is { } modes && ConsoleBackend.GetDesktopControls(modes as IConsoleConnection) is { CanDynamicDisplay: true } controls)
        {
            EnqueueExternalDisplayResize(controls.Connection, size.Width, size.Height, EffectiveDesktopScale(size.Width), dynamic: false, userInitiated: true);
            return;
        }
        fixedSize = requestedSize = size;
        var (guestW, guestH, scale) = GuestTarget(size.Width, size.Height);
        userResizePending = true;
        if (connection?.Video?.Resize(guestW, guestH, scale) == true) appliedGuestScale = scale;
        FitWindowToAspect(size.Width, size.Height);
        RememberDisplay();
        Render();
    }

    private void SyncCaptionButtons()
    {
        var theme = Root.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        Windows.UI.Color Key(string key) => ((SolidColorBrush)ConsoleBrush(key, theme)).Color;
        var bar = AppWindow.TitleBar;
        var foreground = Key("ConsoleChromeForeground");
        // Caption colours ignore alpha (measured: a 38% colour drew at full strength), so the dimmed
        // colour is the disabled colour flattened over the title-bar background, as the tools show it.
        var background = Key("ConsoleTitleBackground");
        var dimmed = Key("ConsoleChromeForegroundDisabled");
        byte Mix(byte over, byte under) => (byte)Math.Round((over * dimmed.A + under * (255 - dimmed.A)) / 255.0);
        var inactive = Windows.UI.Color.FromArgb(255, Mix(dimmed.R, background.R), Mix(dimmed.G, background.G), Mix(dimmed.B, background.B));
        double text = Appearance.Settings.ConsoleTextOpacityFactor;
        if (text < 1)
        {
            // 文字图标透明度: the caption glyphs at that opacity too, flattened over the strip like the rest.
            Windows.UI.Color Fade(Windows.UI.Color c) => Windows.UI.Color.FromArgb(255,
                (byte)Math.Round(c.R * text + background.R * (1 - text)),
                (byte)Math.Round(c.G * text + background.G * (1 - text)),
                (byte)Math.Round(c.B * text + background.B * (1 - text)));
            foreground = Fade(foreground);
            inactive = Fade(inactive);
        }
        bar.ButtonForegroundColor = active ? foreground : inactive;
        bar.ButtonHoverForegroundColor = foreground;
        bar.ButtonPressedForegroundColor = foreground;
        bar.ButtonInactiveForegroundColor = inactive;
        bar.ButtonHoverBackgroundColor = Key("ConsoleToolHover");
        bar.ButtonPressedBackgroundColor = Key("ConsoleToolPressed");
    }

    // An inactive window shows its title-bar content at the disabled colour (38%), as Windows dims the
    // caption buttons; disabled tools keep that colour either way.
    private void SyncChromeActivation()
    {
        foreach (var button in toolButtons) ConsoleGlowButton.SetWindowActive(button, active);
        SyncPlayIconColors();
        SyncCaptionButtons();
    }

    private void OnSystemTheme(ThemeSettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (!closing) OnActualTheme(Root, args); });

    private void OnActualTheme(FrameworkElement sender, object args)
    {
        // The palette is app-wide: only a window that follows the global theme may update it.
        if (themeOverride == null) Appearance.UpdatePalette(Root.ActualTheme, theme.HighContrast);
        SyncNativeTheme();
        SyncCaptionButtons();
        if (!closing) Render();
    }

    private void SyncNativeTheme()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (themeOverride is { } own)
            NativeTheme.SyncWindow(hwnd, own == ElementTheme.Dark, theme.HighContrast);
        else
            NativeTheme.Sync(hwnd, Appearance.Settings.Theme, theme.HighContrast);
    }

    private void OnLanguage(object? sender, EventArgs e) { Localize(); Render(); }

    private void SyncCompositorBoost()
    {
        bool shouldBoost = !closing &&
            view is View.Connected or View.WaitingForFrame &&
            connection != null &&
            (fullscreen || windowed.State != OverlappedPresenterState.Minimized);
        if (shouldBoost == compositorBoostHeld) return;
        if (shouldBoost)
        {
            compositorBoostHeld = ConsoleCompositorBoost.Acquire(
                (name, detail) => Diagnostics.AppDiagnostics.Write("Console", name, detail));
        }
        else
        {
            ReleaseCompositorBoost();
        }
    }

    private void ReleaseCompositorBoost()
    {
        if (!compositorBoostHeld) return;
        compositorBoostHeld = false;
        ConsoleCompositorBoost.Release(
            (name, detail) => Diagnostics.AppDiagnostics.Write("Console", name, detail));
    }

    // 窗口按钮放左侧: the system caption buttons cannot be moved, so while it is on they are hidden (collapsed
    // title bar) and the window's own ones show at the left. DragSpace stays the caption, so dragging and
    // double-click maximise are the system's either way.
    private bool captionLeft;
    private RectInt32 maximizeRect, appliedMaximizeRect;
    private bool nonClientWatched;

    private void ApplyCaptionSide()
    {
        bool left = Appearance.Settings.ConsoleCaptionButtonsLeft;
        if (captionLeft == left) return;
        captionLeft = left;
        LeftCaption.Visibility = ShowWhen(left);
        Fullscreen.Visibility = ShowWhen(!left);
        // The theme button follows the tools: the drag space and the trailing buttons swap columns.
        Grid.SetColumn(DragSpace, left ? 3 : 2);
        Grid.SetColumn(TrailingActions, left ? 2 : 3);
        DragColumn.Width = left ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        TrailingColumn.Width = left ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        TrailingActions.Margin = new Thickness(left ? Actions.Spacing : 0, 0, 0, 0);
        // In fullscreen there is no title bar; SetFullscreen applies this on the way back.
        if (!fullscreen) AppWindow.TitleBar.PreferredHeightOption = left ? TitleBarHeightOption.Collapsed : TitleBarHeightOption.Standard;
        SyncMaximizeButton();
    }

    private void SyncMaximizeButton()
    {
        bool maximized = windowed.State == OverlappedPresenterState.Maximized;
        CaptionMaximizeIcon.Kind = maximized ? ConsoleIconKind.WindowRestore : ConsoleIconKind.WindowMaximize;
        // Name only, no tooltip: the snap layouts show there.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CaptionMaximize, L10n.Get(maximized ? "Console_WindowRestore" : "Console_WindowMaximize"));
        Tip(CaptionClose, L10n.Get("Common_Close"));
        Tip(CaptionMinimize, L10n.Get("Console_WindowMinimize"));
    }

    private void SyncMaximizeRegion()
    {
        if (maximizeRect == appliedMaximizeRect) return;
        appliedMaximizeRect = maximizeRect;
        var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        nonClient.SetRegionRects(NonClientRegionKind.Maximize, maximizeRect.Width > 0 ? [maximizeRect] : []);
        if (nonClientWatched) return;
        nonClientWatched = true;
        // Non-client input: the button gets no XAML pointer events, so its hover look comes from here.
        void Hover(NonClientPointerEventArgs e, bool over)
        {
            if (closing || e.RegionKind != NonClientRegionKind.Maximize) return;
            if (!over) maximizePressed = false;
            ConsoleGlowButton.SetPointerState(CaptionMaximize, over, false);
        }
        nonClient.PointerEntered += (_, e) => Hover(e, true);
        nonClient.PointerExited += (_, e) => Hover(e, false);
    }

    private bool IsOverCaptionMaximize(int screenX, int screenY)
    {
        if (!captionLeft || fullscreen || closing || maximizeRect.Width <= 0) return false;
        var point = new PointStruct { X = screenX, Y = screenY };
        return ScreenToClient(windowHwnd, ref point) &&
            point.X >= maximizeRect.X && point.X < maximizeRect.X + maximizeRect.Width &&
            point.Y >= maximizeRect.Y && point.Y < maximizeRect.Y + maximizeRect.Height;
    }

    private bool maximizePressed;

    // Left button on the maximise region (from the window subclass): acts on release over the button.
    private void OnCaptionMaximizePointer(bool down)
    {
        bool click = !down && maximizePressed;
        maximizePressed = down;
        ConsoleGlowButton.SetPointerState(CaptionMaximize, true, down);
        if (click) ToggleMaximize();
    }

    private void OnCaptionClose(object sender, RoutedEventArgs args) => _ = RequestClose();
    private void OnCaptionMinimize(object sender, RoutedEventArgs args) => windowed.Minimize();
    private void OnCaptionMaximize(object sender, RoutedEventArgs args) => ToggleMaximize();

    // The system command, as the system button sends it, so a preset resolution is held the same way.
    private void ToggleMaximize()
    {
        ConsoleGlowButton.SetPointerState(CaptionMaximize, false, false);
        ConsoleUserResizeWatch.SendMaximizeCommand(windowHwnd, windowed.State != OverlappedPresenterState.Maximized);
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        active = args.WindowActivationState != WindowActivationState.Deactivated;
        SyncChromeActivation();
        pointerOverSurface = active && IsCursorPhysicallyInsideSurface();
        if (!active)
        {
            relativeTrigger.ForgetClick();
            ReleaseInput();
        }
        UpdateCursor();
        if (active)
        {
            if (!droppingFiles) clipboard?.Activated();
            bool activatedOnChrome = args.WindowActivationState == WindowActivationState.PointerActivated && !pointerOverSurface;
            if (!activatedOnChrome && Surface.FocusState != FocusState.Unfocused && Input != null && confirmation == null)
            {
                keyboardCaptured = true;
                SyncLocks();
            }
            SyncKeyboardHook();
        }
    }

    private void OnFullscreen(object sender, RoutedEventArgs args)
    {
        // Fullscreen runs a preset as Auto until the window is back to normal size (LeaveExpanded).
        bool entering = !fullscreen;
        if (entering) EnterExpanded();
        SetFullscreen(entering);
    }

    private void SchedulePresenterResize()
    {
        immediateResizePending = !SupportsDynamicExternalDisplay;
        ScheduleAutoGuestResize(immediate: immediateResizePending, delayMs: 200);
    }

    private void SetFullscreen(bool value)
    {
        ReleaseInput();
        var sizeBefore = lastWindowSize.Width > 0 && lastWindowSize.Height > 0 ? lastWindowSize : AppWindow.Size;
        fullscreen = value;
        updatingFullscreen = true;
        try
        {
            var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            if (value)
            {
                TitleStrip.Visibility = Visibility.Collapsed;
                ResetCapsuleAnimation();
                Capsule.Visibility = Visibility.Visible;
                SetTitleBar(null);
                ExtendsContentIntoTitleBar = false;
                if (AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen)
                    AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                interactiveRects = [];
                nonClient.SetRegionRects(NonClientRegionKind.Passthrough, []);
                nonClient.SetRegionRects(NonClientRegionKind.Caption, []);
            }
            else
            {
                ExtendsContentIntoTitleBar = true;
                SetTitleBar(DragSpace);
                AppWindow.TitleBar.PreferredHeightOption = captionLeft ? TitleBarHeightOption.Collapsed : TitleBarHeightOption.Standard;
                TitleStrip.Visibility = Visibility.Visible;
                ResetCapsuleAnimation();
                Capsule.Visibility = Visibility.Collapsed;
                if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                    AppWindow.SetPresenter(windowed);
                interactiveRects = [];
                UpdateLayoutMetrics();
                // However fullscreen ends (button, Esc, app session), a preset held as Auto comes back.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, LeaveExpanded);
            }
        }
        finally
        {
            updatingFullscreen = false;
        }
        lastPresenterKind = AppWindow.Presenter.Kind;
        lastPresenterState = windowed.State;
        lastWindowSize = AppWindow.Size;
        SyncCompositorBoost();
        if (!value)
        {
            autoResizes.Clear();
            TrackAutoResize(sizeBefore, AppWindow.Size);
            immediateResizePending = !SupportsDynamicExternalDisplay;
        }
        if (!value && (UsesGuestDesktopScale || zoom == 0) && !manualWindowSize)
        {
            FitWindowToAspect();
            if (UsesGuestDesktopScale) RestoreGuestSizeIfNeeded();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!closing && !fullscreen && windowed.State == OverlappedPresenterState.Restored &&
                    (UsesGuestDesktopScale || zoom == 0) && !manualWindowSize)
                {
                    FitWindowToAspect();
                    SizeSurface();
                }
            });
        }
        else SchedulePresenterResize();
        double scale = HostScaleFactor();
        string fixedLabel = fixedSize is { } preset ? $"{preset.Width}x{preset.Height}" : "auto";
        Diagnostics.AppDiagnostics.Write("Console", "FullscreenChanged", $"value={value} fixed={fixedLabel} manual={manualWindowSize} client={AppWindow.ClientSize.Width}x{AppWindow.ClientSize.Height} viewport={Math.Round(Viewport.ActualWidth * scale)}x{Math.Round(Viewport.ActualHeight * scale)}");
        if (value) Pin.Focus(FocusState.Programmatic);
        else (captionLeft ? LeftFullscreen : Fullscreen).Focus(FocusState.Programmatic);
        capsuleTimer.Stop();
        capsuleRevealTimer.Stop();
        if (value && !pinned) capsuleTimer.Start();
        Render();
    }

    private void OnPin(object sender, RoutedEventArgs args)
    {
        pinned = !pinned;
        if (Appearance.Settings.ConsoleCapsuleUnpinned == pinned)
            PersistSetting(Appearance.Settings with { ConsoleCapsuleUnpinned = !pinned });
        capsuleTimer.Stop();
        if (!pinned) capsuleTimer.Start();
        Render();
    }

    // Auto show / hide of the capsule, animated like the console menus (system Flyout): it slides in from
    // the top edge, decelerating over 250 ms while fading in over the first 83 ms; it leaves by sliding
    // back up, accelerating over 167 ms, fading out over the last 83 ms.
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? capsuleAnimation;
    private bool capsuleHiding;

    private void AnimateCapsule(bool show)
    {
        if (show ? Capsule.Visibility == Visibility.Visible && !capsuleHiding
                 : Capsule.Visibility != Visibility.Visible || capsuleHiding) return;
        capsuleAnimation?.Stop();
        const double opacity = 1; // 个性化 opacities sit on the capsule's fill and content
        if (Capsule.RenderTransform is not TranslateTransform move)
            Capsule.RenderTransform = move = new TranslateTransform();
        double rise = Capsule.ActualHeight > 0 ? Capsule.ActualHeight : 32;
        if (show && Capsule.Visibility != Visibility.Visible)
        {
            move.Y = -rise;
            Capsule.Opacity = 0;
            Capsule.Visibility = Visibility.Visible;
        }
        capsuleHiding = !show;
        static Microsoft.UI.Xaml.Media.Animation.DoubleAnimation Animation(DependencyObject target, string property, double to,
            double ms, double beginMs, Microsoft.UI.Xaml.Media.Animation.EasingMode mode)
        {
            var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(ms),
                BeginTime = TimeSpan.FromMilliseconds(beginMs),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.ExponentialEase { Exponent = 7, EasingMode = mode }
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, target);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, property);
            return animation;
        }
        var board = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        if (show)
        {
            board.Children.Add(Animation(move, "Y", 0, 250, 0, Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut));
            board.Children.Add(Animation(Capsule, "Opacity", opacity, 83, 0, Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut));
        }
        else
        {
            board.Children.Add(Animation(move, "Y", -rise, 167, 0, Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn));
            board.Children.Add(Animation(Capsule, "Opacity", 0, 83, 84, Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn));
        }
        board.Completed += (_, _) =>
        {
            if (capsuleAnimation != board) return;
            ResetCapsuleAnimation();
            if (!show) Capsule.Visibility = Visibility.Collapsed;
        };
        capsuleAnimation = board;
        board.Begin();
    }

    // Ends any capsule animation and leaves plain local values (so 低对比度 UI keeps applying).
    private void ResetCapsuleAnimation()
    {
        capsuleAnimation?.Stop();
        capsuleAnimation = null;
        capsuleHiding = false;
        if (Capsule.RenderTransform is TranslateTransform move) move.Y = 0;
        Capsule.Opacity = 1;
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!fullscreen || pinned) { capsuleRevealTimer.Stop(); return; }
        double y = e.GetCurrentPoint(Root).Position.Y;
        lastRootPointerY = y;
        bool shown = Capsule.Visibility == Visibility.Visible;
        if (!shown && y <= CapsuleRevealEdge && Appearance.Settings.ConsoleRevealDelay > TimeSpan.Zero)
        {
            // Wait for the pointer to rest at the edge; moving away cancels.
            if (!capsuleRevealTimer.IsEnabled)
            {
                capsuleRevealTimer.Interval = Appearance.Settings.ConsoleRevealDelay;
                capsuleRevealTimer.Start();
            }
            return;
        }
        if (y > CapsuleRevealEdge) capsuleRevealTimer.Stop();
        if (y <= (shown ? 44 : CapsuleRevealEdge))
        {
            capsuleTimer.Stop();
            AnimateCapsule(true);
        }
        else if (Capsule.Visibility == Visibility.Visible && !capsuleTimer.IsEnabled) capsuleTimer.Start();
    }

    private void Notify(string text) => Notify(text, InfoBarSeverity.Error);

    private void Notify(string text, InfoBarSeverity severity)
    {
        if (!closing) Notice.Show(text, severity);
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? toolNoticeTimer;

    private bool toolNoticeTracking;

    // Figma 2.0/Notice: a short confirmation centred on the guest picture (letterbox excluded), 3 below
    // its top edge, or below the title strip / fullscreen capsule when those cover it; kept 8 inside
    // the window. Placed again whenever the picture or the window changes size while it shows.
    private void ShowToolNotice(string text)
    {
        if (closing) return;
        if (Viewport.XamlRoot == null || Viewport.ActualWidth <= 0)
        {
            Notify(text, InfoBarSeverity.Success);
            return;
        }
        ToolNoticeText.Text = text;
        ToolNotice.Visibility = Visibility.Visible;
        if (!toolNoticeTracking)
        {
            toolNoticeTracking = true;
            void Replace(object sender, SizeChangedEventArgs args) { if (ToolNotice.Visibility == Visibility.Visible) PlaceToolNotice(); }
            Viewport.SizeChanged += Replace;
            Screen.SizeChanged += Replace;
            GpuScreen.SizeChanged += Replace;
            ToolNotice.SizeChanged += Replace;
        }
        PlaceToolNotice();
        if (toolNoticeTimer == null)
        {
            toolNoticeTimer = DispatcherQueue.CreateTimer();
            toolNoticeTimer.Interval = TimeSpan.FromSeconds(3);
            toolNoticeTimer.IsRepeating = false;
            toolNoticeTimer.Tick += (_, _) => ToolNotice.Visibility = Visibility.Collapsed;
        }
        toolNoticeTimer.Stop();
        toolNoticeTimer.Start();
    }

    // The visible part of the picture in Root coordinates; the whole viewport while there is none.
    private Windows.Foundation.Rect ShownPicture()
    {
        var area = Viewport.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, Viewport.ActualWidth, Viewport.ActualHeight));
        FrameworkElement? picture = GpuScreen.Visibility == Visibility.Visible && GpuScreen.ActualWidth > 0 ? GpuScreen
            : Screen.Visibility == Visibility.Visible && Screen.ActualWidth > 0 ? Screen : null;
        var shown = area;
        if (picture != null)
        {
            var rect = picture.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, picture.ActualWidth, picture.ActualHeight));
            double l = Math.Max(rect.Left, area.Left), t = Math.Max(rect.Top, area.Top);
            double r = Math.Min(rect.Right, area.Right), b = Math.Min(rect.Bottom, area.Bottom);
            if (r > l && b > t) shown = new Windows.Foundation.Rect(l, t, r - l, b - t);
        }
        return shown;
    }

    private void PlaceToolNotice()
    {
        if (Root.ActualWidth <= 0 || Viewport.ActualWidth <= 0) return;
        // Measured without the previous offset, which would count in its desired size.
        ToolNotice.Margin = default;
        ToolNotice.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = ToolNotice.DesiredSize.Width;
        var shown = ShownPicture();
        double top = shown.Top + 3;
        if (Capsule.Visibility == Visibility.Visible && Capsule.ActualHeight > 0)
            top = Math.Max(top, Capsule.TransformToVisual(Root).TransformPoint(default).Y + Capsule.ActualHeight + 3);
        double left = Math.Clamp(shown.Left + (shown.Width - width) / 2, 8, Math.Max(8, Root.ActualWidth - width - 8));
        double scale = Root.XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        ToolNotice.Margin = new Thickness(Math.Round(left * scale) / scale, Math.Round(top * scale) / scale, 0, 0);
    }

    private static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
