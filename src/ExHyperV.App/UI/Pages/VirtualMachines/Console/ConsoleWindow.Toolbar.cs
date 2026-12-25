using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow
{
    private ContentDialog? confirmation;
    // Figma: aspect column is #6E6E6E in both themes.
    private static readonly SolidColorBrush AspectTextBrush = new(Color.FromArgb(255, 0x6E, 0x6E, 0x6E));
    // Figma: "已缩放" in that column is meant to be noticed, so it is stronger than a ratio.
    private static readonly SolidColorBrush NoteTextBrushDark = new(Color.FromArgb(255, 0xA8, 0xA8, 0xA8));
    private static readonly SolidColorBrush NoteTextBrushLight = new(Color.FromArgb(255, 0x5D, 0x5D, 0x5D));
    private static readonly SolidColorBrush SelectedFill = new(Color.FromArgb(38, 150, 150, 150));
    private static readonly SolidColorBrush DangerRedBrush = new(Color.FromArgb(255, 232, 17, 35));
    private static readonly SolidColorBrush VideoBackdrop = new(Color.FromArgb(255, 13, 13, 13));
    private static readonly SolidColorBrush TransparentBackdrop = new(Color.FromArgb(0, 0, 0, 0));
    // Background of a dropdown tool button while its menu is open (Figma 2.0/Tool button, expanded).
    private static readonly SolidColorBrush ExpandedFill = new(Color.FromArgb(38, 150, 150, 150));
    private const string DropdownTag = "ConsoleDropdown";
    private static ResourceDictionary? consoleTheme;
    private static ResourceDictionary ConsoleTheme => consoleTheme ??= new ResourceDictionary
    {
        Source = new Uri("ms-appx:///UI/Pages/VirtualMachines/Console/ConsoleTheme.xaml")
    };

    internal static Brush ConsoleBrush(string key, ElementTheme theme) =>
        (Brush)((ResourceDictionary)ConsoleTheme.ThemeDictionaries[theme == ElementTheme.Light ? "Light" : "Dark"])[key];

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> LastMenuClose = new();

    // The bar holding a tool button: TitleStrip or the fullscreen Capsule (or the button itself).
    private static FrameworkElement ToolBarOf(FrameworkElement anchor)
    {
        for (DependencyObject? node = anchor; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement { Name: "TitleStrip" or "Capsule" } bar) return bar;
        return anchor;
    }

    // True right after this button's menu closed: the click that closed it must not reopen it.
    private static bool ReopenBlocked(FrameworkElement anchor) =>
        LastMenuClose.TryGetValue(anchor, out var closed) && Environment.TickCount64 - (long)closed < 400;

    // Keeps a dropdown tool button in its "expanded" look while its flyout is open.
    private static void TrackExpanded(FrameworkElement anchor, FlyoutBase flyout)
    {
        if (anchor is not Control { Tag: DropdownTag } control) return;
        // While a menu is open, clicks on its tool bar (title strip or fullscreen bar) pass through: the
        // menu closes and the clicked button still acts, so another dropdown opens in the same click and
        // switches toggle at once. Clicking the same dropdown again only closes it (ReopenBlocked).
        flyout.OverlayInputPassThroughElement = ToolBarOf(anchor);
        flyout.Closed += (_, _) => LastMenuClose.AddOrUpdate(anchor, Environment.TickCount64);
        object previous = DependencyProperty.UnsetValue;
        // Power menu: the power icon turns into a down caret while its menu is open.
        ConsoleStrokeIcon? caretSwapped = null;
        // Dropdowns use the glow button states: open counts as "active" (lit + glow), no fill.
        flyout.Opened += (_, _) =>
        {
            if (control is Button glowButton && ConsoleGlowButton.IsAttached(glowButton))
                ConsoleGlowButton.SetActive(glowButton, true);
            else
            {
                previous = control.ReadLocalValue(Control.BackgroundProperty);
                control.Background = ExpandedFill;
            }
            RotateCaret(control, open: true);
            if (control is ContentControl { Content: ConsoleStrokeIcon { Kind: ConsoleIconKind.Power } powerIcon })
            {
                powerIcon.Kind = ConsoleIconKind.Caret;
                caretSwapped = powerIcon;
            }
        };
        flyout.Closed += (_, _) =>
        {
            if (control is Button glowButton && ConsoleGlowButton.IsAttached(glowButton))
                ConsoleGlowButton.SetActive(glowButton, false);
            else if (previous == DependencyProperty.UnsetValue) control.ClearValue(Control.BackgroundProperty);
            else control.SetValue(Control.BackgroundProperty, previous);
            RotateCaret(control, open: false);
            if (caretSwapped is { Kind: ConsoleIconKind.Caret }) caretSwapped.Kind = ConsoleIconKind.Power;
            caretSwapped = null;
        };
    }

    // Resolution buttons: the caret points right when closed and turns 90° to point down while open.
    private static void RotateCaret(Control control, bool open)
    {
        if (control is not ContentControl { Content: Panel panel }) return;
        foreach (var child in panel.Children)
        {
            if (child is not ConsoleStrokeIcon { Kind: ConsoleIconKind.CaretRight, RenderTransform: RotateTransform rotate }) continue;
            var animation = new DoubleAnimation
            {
                To = open ? 90 : 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(120)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, rotate);
            Storyboard.SetTargetProperty(animation, "Angle");
            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Begin();
        }
    }

    private (int Width, int Height)? RememberedDisplaySize() =>
        Preferences.TryGetValue(vm.Id, out var remembered) ? remembered.FixedSize ?? remembered.Size : null;

    private static void Tip(FrameworkElement control, string text)
    {
        ToolTipService.SetToolTip(control, text);
        AutomationProperties.SetName(control, text);
    }

    private void Localize()
    {
        Root.Language = L10n.UiCulture.Name;
        Tip(Resolution, L10n.Get("Console_Resolution"));
        Tip(CapsuleResolution, L10n.Get("Console_Resolution"));
        Tip(Zoom, L10n.Get("Console_Zoom"));
        Tip(CapsuleZoom, L10n.Get("Console_Zoom"));
        Tip(SessionMode, L10n.Get("Console_SessionMode"));
        Tip(CapsuleMode, L10n.Get("Console_SessionMode"));
        Tip(CapsulePower, L10n.Get("Console_FsItem_Power"));
        SyncSasTip();
        Tip(Screenshot, L10n.Get("Console_Capture"));
        Tip(CapsuleScreenshot, L10n.Get("Console_Capture"));
        Tip(LeaveFullscreen, L10n.Get("Console_ExitFullscreen"));
        Tip(Fps, L10n.Get("Console_FpsTip"));
        Tip(CapsuleFps, L10n.Get("Console_FpsTip"));
        Tip(Pin, L10n.Get("Console_Pin"));
        ConnectingText.Text = L10n.Get("Console_Connecting");
        SwitchConnectingText.Text = ConnectingText.Text;
    }

    private void Render()
    {
        if (closing) return;
        bool running = powerState == VmState.Running;
        bool disabled = view == View.Disabled;
        bool connected = view == View.Connected && connection != null;
        bool connecting = view is View.Connecting or View.WaitingForFrame;
        Title = L10n.Format("Console_Title", vm.Name);
        SwitchName.Text = CapsuleName.Text = vm.Name;
        OsIconSource.Show(SwitchIcon, vm.OsIconName);
        OsIconSource.Show(StateIcon, vm.OsIconName);
        Tip(Switcher, vm.Name);
        Tip(CapsuleSwitcher, vm.Name);
        // \u8FD0\u884C\u4E2D\u7535\u6E90\u6309\u94AE\u53EA\u5F39\u51FA\u7535\u6E90\u83DC\u5355\uFF0C\u4E0D\u76F4\u63A5\u6267\u884C\u5173\u673A / \u4FDD\u5B58\uFF0C\u907F\u514D\u8BEF\u89E6\uFF1B\u672A\u8FD0\u884C\u65F6\u4ECD\u4E3A\u4E00\u952E\u542F\u52A8\u3002
        // While a power menu is open its icon shows the down caret; Render must not undo that.
        foreach (var icon in (ConsoleStrokeIcon[])[PowerIcon, CapsulePowerIcon])
            if (!running || icon.Kind != ConsoleIconKind.Caret)
                icon.Kind = !running ? ConsoleIconKind.Play : ConsoleIconKind.Power;
        bool turnOffPending = busyPower && activePowerAction == VmPowerAction.TurnOff;
        Power.IsEnabled = running
            ? !turnOffPending
            : !busyPower && powerState is VmState.PoweredOff or VmState.Saved or VmState.Suspended;
        CapsulePower.IsEnabled = Power.IsEnabled;
        SyncPlayIconColors();
        string powerTip = L10n.Get(!running ? "Dash_Power_Start" : "Console_FsItem_Power");
        Tip(Power, powerTip);
        Tip(CapsulePower, powerTip);
        string displayedBackend = connecting ? sessionState.Target.ToString() : (sessionState.ActiveBackend ?? sessionState.Target.ToString());
        bool showingEnhanced = connecting ? TargetEnhanced : IsEnhanced;
        var displayedSize = liveSize ?? (showingEnhanced ? ResolvePreferredEnhancedSize() : (connecting ? switchPreservedSize : null));
        // Not running or not connected: keep showing the last resolution, greyed like a disabled button,
        // instead of leaving a bare arrow. Prefer what this window last showed, then the remembered per-VM display.
        bool lastSizeOnly = displayedSize == null && !connecting && (!running || !connected);
        if (lastSizeOnly)
            displayedSize = lastLiveSize ?? Appearance.Settings.GetConsoleLastDisplaySize(vm.Id) ?? RememberedDisplaySize() ?? (1920, 1080);
        shownSize = displayedSize;
        if (displayedSize is { } size)
        {
            ResolutionLabel.Text = CapsuleResolutionLabel.Text = L10n.Format("Console_Size", size.Width, size.Height);
            ResolutionLabel.Visibility = CapsuleResolutionLabel.Visibility = Visibility.Visible;
        }
        else
        {
            ResolutionLabel.Text = CapsuleResolutionLabel.Text = "";
            ResolutionLabel.Visibility = CapsuleResolutionLabel.Visibility = Visibility.Collapsed;
        }
        bool canResize = running && connected && CanChangeDisplay && (DisplayModes != null || connection?.Video?.SupportsResize == true);
        Resolution.IsEnabled = CapsuleResolution.IsEnabled = canResize;
        string resolutionTip = L10n.Get(displayedBackend != "RdpBasic" || displayedSize == null ? "Console_Resolution" : "Console_BasicResolution");
        Tip(Resolution, resolutionTip);
        Tip(CapsuleResolution, resolutionTip);
        bool usesGuestScale = connecting ? (TargetEnhanced || sessionState.Target == ConsoleSessionMode.External) : UsesGuestDesktopScale;
        Zoom.IsEnabled = CapsuleZoom.IsEnabled = connected && !disabled;
        zoomLabelUsesGuestScale = usesGuestScale;
        RefreshZoomLabel();
        string zoomTip = L10n.Get(usesGuestScale ? "Console_EnhancedScale" : "Console_Zoom");
        Tip(Zoom, zoomTip);
        Tip(CapsuleZoom, zoomTip);
        string modeText = L10n.Get(displayedBackend switch
        {
            ConsoleBackendIds.External => "Settings_SuperSession", "RdpEnhanced" => "Settings_Enhanced", _ => "Settings_Basic"
        });
        SessionMode.IsEnabled = CapsuleMode.IsEnabled = running && !disabled;
        SessionModeLabel.Text = CapsuleModeLabel.Text = modeText;
        Tip(SessionMode, L10n.Get("Console_SessionMode"));
        Tip(CapsuleMode, L10n.Get("Console_SessionMode"));
        // 画质偏好: this VM's current choice; only an enhanced session has one to change.
        Quality.IsEnabled = CapsuleQuality.IsEnabled = CanChooseEnhancedQuality;
        QualityLabel.Text = CapsuleQualityLabel.Text = L10n.Get(EnhancedQualityKey(Appearance.Settings.GetEnhancedQuality(vm.Id)));
        Tip(Quality, L10n.Get("Advanced_EnhancedQuality"));
        Tip(CapsuleQuality, L10n.Get("Advanced_EnhancedQuality"));
        bool external = sessionState.ActiveBackend == ConsoleBackendIds.External;
        bool basic = sessionState.ActiveBackend == ConsoleBackendIds.RdpBasic;
        Audio.IsEnabled = CapsuleAudio.IsEnabled = connected && playback != null;
        AudioIcon.Kind = CapsuleAudioIcon.Kind = PlaybackMuted ? ConsoleIconKind.SpeakerMute : ConsoleIconKind.Speaker;
        // Readout (72%): buttons that only show a state here and cannot be used. Figma: audio in a basic session.
        bool audioReadout = connected && basic && !Audio.IsEnabled;
        ConsoleGlowButton.SetReadout(Audio, audioReadout);
        ConsoleGlowButton.SetReadout(CapsuleAudio, audioReadout);
        string audioTip = L10n.Get(!connected || basic || (external && playback == null) ? "Console_AudioSessionUnavailable"
            : playback == null ? "Console_AudioDisabledInSettings" : PlaybackMuted ? "Console_Unmute" : "Console_Mute");
        Tip(Audio, audioTip);
        Tip(CapsuleAudio, audioTip);
        bool micReady = connected && CanSendMicrophone && capture != null;
        bool micLive = micReady && capture!.IsEnabled;
        Mic.IsEnabled = CapsuleMic.IsEnabled = micReady;
        MicIcon.Kind = CapsuleMicIcon.Kind = micLive ? ConsoleIconKind.Mic : ConsoleIconKind.MicOff;
        // Mic on is a switch state like aspect lock / FPS: it keeps the glow.
        ConsoleGlowButton.SetActive(Mic, micReady && micLive);
        ConsoleGlowButton.SetActive(CapsuleMic, micReady && micLive);
        string micTip = L10n.Get(!connected || basic || (external && !micReady) ? "Console_MicSessionUnavailable"
            : capture == null ? "Console_MicDisabledInSettings" : micLive ? "Console_MicMute" : "Console_MicUnmute");
        Tip(Mic, micTip);
        Tip(CapsuleMic, micTip);
        Fps.IsEnabled = CapsuleFps.IsEnabled = connected && !disabled;
        ConsoleGlowButton.SetActive(CapsuleFps, fpsVisible && connected);
        ApplyFullscreenBarVisibility();
        ApplyTitleBarItems();
        Sas.IsEnabled = CapsuleSas.IsEnabled = connected && CanOperateInput;
        Screenshot.IsEnabled = CapsuleScreenshot.IsEnabled = connected && sessionState.Allows(ConsoleCapabilities.Video);
        Surface.IsTabStop = Sas.IsEnabled;
        Fullscreen.IsEnabled = fullscreen || (connected && !disabled);
        FullscreenIcon.Kind = fullscreen ? ConsoleIconKind.FullScreenExit : ConsoleIconKind.FullScreen;
        Tip(Fullscreen, L10n.Get(fullscreen ? "Console_ExitFullscreen" : "Console_Fullscreen"));
        LeftFullscreen.IsEnabled = Fullscreen.IsEnabled;
        Tip(LeftFullscreen, L10n.Get("Console_Fullscreen"));
        SyncMaximizeButton();
        SyncFpsTracking();
        UpdateFpsOverlay(connected);
        // Figma capsule: pinned = upright pin; unpinned = the pin turned 90° at the readout 72%.
        PinIcon.RenderTransform = pinned ? null : new RotateTransform { Angle = 90 };
        PinIcon.Opacity = pinned ? 1 : 0.72;
        Scroll.Visibility = ShowWhen(connected || view == View.WaitingForFrame);
        bool freezeCoversConnecting = switchFreezeActive && connecting;
        Overlay.Visibility = ShowWhen(!connected && !freezeCoversConnecting);
        Connecting.Visibility = ShowWhen(connecting && !freezeCoversConnecting);
        Spinner.IsActive = connecting && !freezeCoversConnecting;
        bool showingState = !connecting && !connected;
        Viewport.Background = showingState ? TransparentBackdrop : VideoBackdrop;
        Overlay.Background = showingState ? TransparentBackdrop : VideoBackdrop;
        // Dark: translucent strip when connected, transparent over Mica otherwise. Light: solid #F3F3F3 always.
        var windowTheme = Root.ActualTheme;
        // 背景透明度 (个性化): the strip's fill at that opacity (own brush: the theme's is shared).
        if (showingState && windowTheme == ElementTheme.Dark) TitleStrip.Background = TransparentBackdrop;
        else
        {
            titleBackground.Color = ((SolidColorBrush)ConsoleBrush("ConsoleTitleBackground", windowTheme)).Color;
            titleBackground.Opacity = Appearance.Settings.ConsoleBackgroundOpacityFactor;
            TitleStrip.Background = titleBackground;
        }
        ThemeToggleIcon.Kind = CapsuleThemeIcon.Kind = windowTheme == ElementTheme.Light ? ConsoleIconKind.Sun : ConsoleIconKind.Moon;
        // Only a live picture has a ratio to keep: greyed out otherwise, still showing the saved switch.
        AspectLockButton.IsEnabled = CapsuleAspect.IsEnabled = connected || view == View.WaitingForFrame;
        ConsoleGlowButton.SetActive(AspectLockButton, aspectLocked);
        ConsoleGlowButton.SetActive(CapsuleAspect, aspectLocked);
        AspectLockIcon.Kind = CapsuleAspectIcon.Kind = aspectLocked ? ConsoleIconKind.LockRatioOn : ConsoleIconKind.LockRatio;
        Tip(AspectLockButton, L10n.Get(aspectLocked ? "Console_AspectUnlock" : "Console_AspectLock"));
        Tip(CapsuleAspect, L10n.Get(aspectLocked ? "Console_AspectUnlock" : "Console_AspectLock"));
        Tip(ThemeToggle, L10n.Get(windowTheme == ElementTheme.Light ? "Console_ThemeToDark" : "Console_ThemeToLight"));
        Tip(CapsuleTheme, L10n.Get(windowTheme == ElementTheme.Light ? "Console_ThemeToDark" : "Console_ThemeToLight"));
        StateCard.Visibility = ShowWhen(showingState);
        bool isResumeState = view == View.Stopped && powerState is VmState.Saved or VmState.Suspended;
        StateIcon.Opacity = view == View.Disabled ? 0.45 : 1.0;
        StateTitle.Text = L10n.Get(view switch
        {
            View.Disconnected => "Console_Disconnected",
            View.Disabled => "Console_Disabled",
            _ => powerState switch
            {
                VmState.PoweredOff => "Console_PoweredOff",
                VmState.Saved => "Console_Saved",
                VmState.Suspended => "Console_Paused",
                _ => "Console_Stopped"
            }
        });
        StateActionWrap.Visibility = ShowWhen(view is View.Disconnected or View.Stopped or View.Disabled);
        bool showGuestToolsBtn = view == View.Disconnected && extensionStatus && extensionGuestNotReady &&
            CanUseConsoleGuestTools();
        StateGuestToolsAction.Visibility = ShowWhen(showGuestToolsBtn);
        if (showGuestToolsBtn)
        {
            string guestToolsLabel = L10n.Get(guestToolsMountedHint ? "Console_EjectGuestTools" : "Console_MountGuestTools");
            StateGuestToolsText.Text = guestToolsLabel;
            StateGuestToolsAction.IsEnabled = !guestToolsBusy;
            Tip(StateGuestToolsAction, guestToolsLabel);
            AutomationProperties.SetName(StateGuestToolsAction, guestToolsLabel);
        }
        if (view == View.Disabled)
        {
            var enableCondition = firstGenKnown != null && powerState is { } ps && shieldedKnown is { } sh
                ? backend.Settings.GetConsoleSupportModificationCondition(firstGenKnown == true ? 1 : 2, ps, sh)
                : VmModificationCondition.Denied("");
            StateActionIcon.Kind = ConsoleIconKind.Power;
            StateActionIcon.Tint = null;
            StateActionText.Text = L10n.Get("Console_Enable");
            StateAction.IsEnabled = !busyEnableConsole && !consoleEnablePending && !busyPower && enableCondition.CanModify;
            string enableTip = enableCondition.CanModify
                ? L10n.Get("Console_Enable")
                : CoreMessageResolver.ResolveConditionReason(enableCondition) is { Length: > 0 } reason
                    ? reason
                    : L10n.Get("Console_Enable");
            Tip(StateActionWrap, enableTip);
            AutomationProperties.SetName(StateAction, enableTip);
        }
        else if (view == View.Stopped)
        {
            string actionLabel = L10n.Get(isResumeState ? "Dash_Power_Resume" : "Dash_Power_Start");
            StateActionIcon.Kind = ConsoleIconKind.Play;
            StateActionText.Text = actionLabel;
            StateAction.IsEnabled = Power.IsEnabled;
            PaintPlayIcon(StateActionIcon, isResumeState ? ResumeIconColor : StartIconColor, StateAction.IsEnabled);
            Tip(StateActionWrap, actionLabel);
            AutomationProperties.SetName(StateAction, actionLabel);
        }
        else
        {
            string reconnectLabel = L10n.Get("Console_Reconnect");
            string disconnectTip = extensionFailureReason ?? (disconnectHint == null ? reconnectLabel : L10n.Get(disconnectHint));
            StateActionIcon.Kind = ConsoleIconKind.Restart;
            StateActionIcon.Tint = null;
            StateActionText.Text = reconnectLabel;
            StateAction.IsEnabled = true;
            Tip(StateActionWrap, disconnectTip);
            AutomationProperties.SetName(StateAction, reconnectLabel);
        }
    }

    private int fpsTracking;
    private int presentedFrameCounter;
    private int prevFpsCount;
    private double prevFpsDt;
    private long fpsSampleTimestamp;
    private bool fpsVisible;
    private int? displayedFps;

    internal void RecordPresentedFrame()
    {
        if (Volatile.Read(ref fpsTracking) != 0)
            Interlocked.Increment(ref presentedFrameCounter);
    }

    private void OnFpsToggle(object sender, RoutedEventArgs e)
    {
        fpsVisible = !fpsVisible;
        SyncFpsTracking();
        UpdateFpsOverlay(view == View.Connected && connection != null);
        if (view == View.Connected) FocusGuestSurface();
    }

    private void SyncFpsTracking()
    {
        bool shouldTrack = !closing && fpsVisible && view == View.Connected && connection != null;
        if (shouldTrack)
        {
            Volatile.Write(ref fpsTracking, 1);
            if (!fpsTimer.IsEnabled)
            {
                Interlocked.Exchange(ref presentedFrameCounter, 0);
                fpsSampleTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                prevFpsCount = 0;
                prevFpsDt = 0;
                displayedFps = null;
                fpsTimer.Start();
            }
        }
        else
        {
            Volatile.Write(ref fpsTracking, 0);
            if (fpsTimer.IsEnabled) fpsTimer.Stop();
            prevFpsCount = 0;
            prevFpsDt = 0;
            displayedFps = null;
        }
    }

    private void UpdateFpsReadout()
    {
        if (closing || !fpsVisible || view != View.Connected || connection == null)
        {
            SyncFpsTracking();
            UpdateFpsOverlay(false);
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        int count = Interlocked.Exchange(ref presentedFrameCounter, 0);
        double dt = System.Diagnostics.Stopwatch.GetElapsedTime(fpsSampleTimestamp, now).TotalSeconds;
        fpsSampleTimestamp = now;
        if (dt > 0.05)
        {
            double totalDt = prevFpsDt + dt;
            int totalFrames = prevFpsCount + count;
            displayedFps = totalDt > 0 ? Math.Max(0, (int)Math.Round(totalFrames / totalDt)) : 0;
            prevFpsCount = count;
            prevFpsDt = dt;
        }
        UpdateFpsOverlay(true);
    }

    private void UpdateFpsOverlay(bool connected)
    {
        ConsoleGlowButton.SetActive(Fps, fpsVisible && connected);
        bool showing = !closing && fpsVisible && connected;
        // FPS 显示在画面左上角 (个性化) picks the place: over the picture, the button then staying "FPS".
        bool overlay = showing && Appearance.Settings.ConsoleFpsOverlay;
        // Figma: the readout lives in the button itself, "FPS" when off and "FPS 60" when on.
        FpsButtonLabel.Text = CapsuleFpsLabel.Text = showing && !overlay && displayedFps is { } fps
            ? L10n.Format("Console_FpsButtonReadout", fps)
            : L10n.Get("Console_Fps");
        FpsOverlay.Visibility = ShowWhen(overlay);
        if (!overlay) return;
        FpsOverlayText.Text = displayedFps is { } value ? L10n.Format("Console_FpsReadout", value) : L10n.Get("Console_FpsIdle");
        PlaceFpsOverlay();
    }

    private bool fpsOverlayTracking;

    // 8 in from the top left corner of the shown picture (not of the bars around it).
    private void PlaceFpsOverlay()
    {
        if (!fpsOverlayTracking)
        {
            fpsOverlayTracking = true;
            void Replace(object sender, SizeChangedEventArgs args) { if (FpsOverlay.Visibility == Visibility.Visible) PlaceFpsOverlay(); }
            Viewport.SizeChanged += Replace;
            Screen.SizeChanged += Replace;
            GpuScreen.SizeChanged += Replace;
        }
        if (Root.ActualWidth <= 0 || Viewport.ActualWidth <= 0) return;
        var shown = ShownPicture();
        double scale = Root.XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        var margin = new Thickness(Math.Round((shown.Left + 8) * scale) / scale, Math.Round((shown.Top + 8) * scale) / scale, 0, 0);
        if (FpsOverlay.Margin != margin) FpsOverlay.Margin = margin;
    }

    private bool zoomLabelUsesGuestScale;

    // On Auto the zoom button shows the value Auto came to ("150%"); plain "自动" while there is no value
    // yet. Kept current as the picture, the guest scale or the DPI changes.
    private void RefreshZoomLabel()
    {
        int chosen = zoomLabelUsesGuestScale ? desktopScale : zoom;
        string text = chosen != 0 ? ZoomText(chosen)
            : (zoomLabelUsesGuestScale ? L10n.Format("Console_Percent", ShownGuestScale()) : AutoZoomValue()) ?? ZoomText(0);
        if (ZoomLabel.Text != text) ZoomLabel.Text = CapsuleZoomLabel.Text = text;
    }

    private static string ZoomText(int value) => value == 0 ? L10n.Get("Common_Auto") : L10n.Format("Console_Percent", value);

    private sealed record CompactMenuOption(
        string Label,
        bool Selected,
        bool Enabled,
        Action OnClick,
        string? Tooltip = null,
        bool SeparatorAfter = false,
        string? IconGlyph = null,
        FontFamily? IconFontFamily = null,
        bool IsDanger = false,
        ConsoleIconKind Icon = ConsoleIconKind.None,
        string? Trailing = null,
        Func<string?>? Value = null,
        bool TrailingIsNote = false);

    // Figma: the selected Auto item shows what Auto came to ("自动  2880 × 1620", "自动  150%"),
    // 8 after the label in the text colour; it spans the label and aspect columns.
    private CompactMenuOption WithAutoValue(CompactMenuOption option, Func<string?> value) =>
        option.Selected ? option with { Value = value } : option;

    private (int Width, int Height)? shownSize;

    private string? AutoResolutionValue() =>
        (liveSize ?? shownSize ?? ResolvePreferredEnhancedSize()) is { Width: > 0, Height: > 0 } size
            ? L10n.Format("Console_SizeChoice", size.Width, size.Height)
            : null;

    // The guest's scale as last applied; before one is (0), the scale Auto resolves to.
    private uint ShownGuestScale() => appliedGuestScale >= 100 ? appliedGuestScale : EffectiveDesktopScale(liveSize?.Width);

    private string? AutoZoomValue()
    {
        if (closing) return null;
        if (UsesGuestDesktopScale) return L10n.Format("Console_Percent", ShownGuestScale());
        if (liveSize is not { Width: > 0 } size) return null;
        double width = double.IsNaN(Surface.Width) ? Surface.ActualWidth : Surface.Width;
        if (width <= 0) return null;
        return L10n.Format("Console_Percent", (int)Math.Round(width * HostScaleFactor() / size.Width * 100));
    }

    // Figma resolution menu: each size carries its aspect ratio on the right ("16 : 9").
    private static CompactMenuOption WithAspect(CompactMenuOption option, int width, int height) =>
        option with { Trailing = AspectText(width, height) };

    internal static string AspectText(int width, int height)
    {
        if (width <= 0 || height <= 0) return "";
        double ratio = (double)width / height;
        foreach (var (w, h) in ((int, int)[])[(16, 9), (16, 10), (4, 3), (5, 4), (3, 2), (21, 9), (32, 9)])
            if (Math.Abs(ratio / ((double)w / h) - 1) < 0.02) return $"{w} : {h}";  // 2560 × 1080 is sold as 21 : 9
        int a = width, b = height;
        while (b != 0) (a, b) = (b, a % b);
        return $"{width / a} : {height / a}";
    }

    private CompactMenuOption AsyncMenuOption(string label, bool selected, bool enabled, Func<Task> onClick, string? tooltip = null, bool separatorAfter = false) =>
        new(label, selected, enabled, () => _ = UiEvent.RunAsync(onClick, Notify), tooltip, separatorAfter);

    // The presenter is a bare transparent host: the card, its border and the Figma shadow come from
    // ConsoleMenuSurface, so the system flyout shadow is switched off.
    private static Style CreateCompactFlyoutPresenterStyle(ElementTheme theme)
    {
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
        presenterStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, double.PositiveInfinity));
        presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(0)));
        presenterStyle.Setters.Add(new Setter(FlyoutPresenter.IsDefaultShadowEnabledProperty, false));
        return presenterStyle;
    }

    // Laid-out width of a menu text, for sizing the shared table columns before the menu opens.
    private static double TextWidth(string? text, double fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var probe = new TextBlock { Text = text, FontSize = fontSize };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(probe.DesiredSize.Width);
    }

    // Figma 2.0 menu rows hover with the title-bar tool hover (dark #FFF 6%, light #000 6%) instead of the
    // shared VmSelectorButtonStyle's #16888888: its template's "Hover" layer takes the console colour.
    private static void UseToolHover(Button button, ElementTheme theme)
    {
        var hover = ConsoleBrush("ConsoleToolHover", theme);
        void Apply()
        {
            if (FindNamed(button, "Hover") is Border layer) layer.Background = hover;
        }
        button.Loaded += (_, _) => Apply();
        if (button.IsLoaded) Apply();
    }

    private static DependencyObject? FindNamed(DependencyObject root, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement { Name: var n } && n == name) return child;
            if (FindNamed(child, name) is { } found) return found;
        }
        return null;
    }

    private static StackPanel BuildCompactMenuPanel(IEnumerable<CompactMenuOption> options, Action? dismiss = null,
        List<ToolTip>? ownedTips = null, ElementTheme theme = ElementTheme.Dark)
    {
        var panel = new StackPanel { Spacing = MenuRowSpacing, RequestedTheme = theme };
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var optionList = options as IReadOnlyCollection<CompactMenuOption> ?? options.ToList();
        options = optionList;
        // Figma: the selected item is marked with a check on the right (no fill); every row of such a
        // menu keeps the check column so the other columns stay lined up.
        bool hasChecks = optionList.Any(o => o.Selected);
        // Table layout: every row shares the column widths, measured over the whole menu, and every
        // column is left-aligned. Columns: [icon 16 + 12] label | 16 | trailing | free | 8 + check 16.
        bool hasLeading = optionList.Any(o => o.Icon != ConsoleIconKind.None || !string.IsNullOrEmpty(o.IconGlyph));
        double leadingWidth = hasLeading ? MenuIconSize + MenuIconGap : 0;
        // Figma: the selected Auto row reads value first, "自动" in the second column in the body colour
        // ("2880 × 1620   自动 ✓"); the value takes part in the label column like any other label.
        string LabelOf(CompactMenuOption o) => o.Value?.Invoke() ?? o.Label;
        string? TrailingOf(CompactMenuOption o) => o.Value != null ? o.Label : o.Trailing;
        double labelColumn = leadingWidth
            + optionList.Select(o => TextWidth(LabelOf(o), MenuFontSize)).DefaultIfEmpty(0).Max();
        double trailingColumn = optionList.Select(o => TextWidth(TrailingOf(o), MenuSecondaryFontSize)).DefaultIfEmpty(0).Max();
        var dividerBrush = ConsoleBrush("ConsoleMenuSeparator", theme);
        var textBrush = ConsoleBrush("ConsoleMenuText", theme);
        foreach (var option in options)
        {
            var labelText = new TextBlock
            {
                Text = LabelOf(option),
                FontSize = MenuFontSize,
                VerticalAlignment = VerticalAlignment.Center
            };
            object buttonContent;
            if (option.Value is { } valueSource)
            {
                // The value follows Auto while the menu is open.
                var live = labelText;
                Microsoft.UI.Dispatching.DispatcherQueueTimer? refresh = null;
                live.Loaded += (_, _) =>
                {
                    refresh ??= live.DispatcherQueue.CreateTimer();
                    refresh.Interval = TimeSpan.FromMilliseconds(500);
                    refresh.Tick += (_, _) => live.Text = valueSource() ?? option.Label;
                    refresh.Start();
                };
                live.Unloaded += (_, _) => refresh?.Stop();
            }
            if (option.Icon != ConsoleIconKind.None || !string.IsNullOrEmpty(option.IconGlyph))
            {
                FrameworkElement leadingIcon;
                if (option.Icon != ConsoleIconKind.None)
                {
                    leadingIcon = new ConsoleStrokeIcon
                    {
                        Kind = option.Icon,
                        IconSize = MenuIconSize,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                else
                {
                    leadingIcon = new FontIcon
                    {
                        Glyph = option.IconGlyph,
                        FontFamily = option.IconFontFamily ?? AppFonts.FluentSystem,
                        FontSize = MenuIconSize,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                var contentPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = MenuIconGap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                contentPanel.Children.Add(leadingIcon);
                contentPanel.Children.Add(labelText);
                buttonContent = contentPanel;
            }
            else
            {
                buttonContent = labelText;
            }
            {
                var table = new Grid();
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelColumn) });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(trailingColumn > 0 ? 16 + trailingColumn : 0) });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(hasChecks ? 8 + MenuIconSize : 0) });
                if (hasLeading && buttonContent is TextBlock bare) bare.Margin = new Thickness(MenuIconSize + MenuIconGap, 0, 0, 0);
                table.Children.Add((UIElement)buttonContent);
                if (TrailingOf(option) is { Length: > 0 } trailingTextValue)
                {
                    var trailing = new TextBlock
                    {
                        Text = trailingTextValue,
                        FontSize = MenuSecondaryFontSize,
                        Foreground = option.Value != null ? textBrush
                            : !option.TrailingIsNote ? AspectTextBrush
                            : theme == ElementTheme.Light ? NoteTextBrushLight : NoteTextBrushDark,
                        Margin = new Thickness(16, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(trailing, 1);
                    table.Children.Add(trailing);
                }
                if (option.Selected)
                {
                    var check = new ConsoleStrokeIcon { Kind = ConsoleIconKind.Check, IconSize = MenuIconSize,
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(check, 3);
                    table.Children.Add(check);
                }
                buttonContent = table;
            }
            var button = new Button
            {
                Content = buttonContent,
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                // Figma 2.0/Menu item: 10 side padding, icon 16, 8 between icon and text (text at +34).
                Padding = new Thickness(MenuItemPadding, 0, MenuItemPadding, 0),
                Foreground = textBrush,
                IsEnabled = option.Enabled,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            UseToolHover(button, theme);
            if (option.IsDanger)
            {
                // Danger items: red text only; the icon keeps the normal foreground.
                labelText.Foreground = DangerRedBrush;
            }
            bool showInfoBadge = !option.Enabled && !string.IsNullOrWhiteSpace(option.Tooltip);
            if (!showInfoBadge && !string.IsNullOrWhiteSpace(option.Tooltip)) Tip(button, option.Tooltip);
            button.Click += (_, _) => { dismiss?.Invoke(); option.OnClick(); };
            if (showInfoBadge)
            {
                var row = new Grid { ColumnSpacing = 0 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                button.Padding = new Thickness(button.Padding.Left, 0, 2, 0);
                row.Children.Add(button);

                var infoIcon = new ConsoleStrokeIcon
                {
                    Kind = ConsoleIconKind.Info,
                    IconSize = 12
                };
                var infoBadge = new Border
                {
                    Width = 18,
                    Height = 18,
                    Margin = new Thickness(0, 0, 2, 0),
                    CornerRadius = new CornerRadius(9),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = infoIcon
                };
                void SyncInfoBrush(bool hovered) => infoIcon.Foreground = ThemeHelper.ThemeBrush(
                    infoBadge, hovered ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                bool infoHovered = false;
                infoBadge.Loaded += (_, _) => SyncInfoBrush(infoHovered);
                infoBadge.ActualThemeChanged += (_, _) => SyncInfoBrush(infoHovered);
                SyncInfoBrush(false);

                var tip = new ToolTip
                {
                    Content = new TextBlock
                    {
                        Text = option.Tooltip!,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 280,
                        FontSize = 12
                    },
                    Placement = PlacementMode.Right
                };
                ownedTips?.Add(tip);
                ToolTipService.SetToolTip(infoBadge, tip);
                AutomationProperties.SetName(infoBadge, option.Tooltip!);
                infoBadge.PointerEntered += (_, _) =>
                {
                    infoHovered = true;
                    infoBadge.Background = SelectedFill;
                    SyncInfoBrush(true);
                };
                infoBadge.PointerExited += (_, _) =>
                {
                    infoHovered = false;
                    infoBadge.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    SyncInfoBrush(false);
                    tip.IsOpen = false;
                };
                infoBadge.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    tip.IsOpen = !tip.IsOpen;
                };
                infoBadge.Unloaded += (_, _) => tip.IsOpen = false;
                Grid.SetColumn(infoBadge, 1);
                row.Children.Add(infoBadge);
                panel.Children.Add(row);
            }
            else
            {
                panel.Children.Add(button);
            }
            if (option.SeparatorAfter)
                panel.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 2, 4, 2), Background = dividerBrush });
        }
        return panel;
    }

    private static void ShowCompactFlyout(FrameworkElement anchor, IEnumerable<CompactMenuOption> options, Action? onClosed = null)
    {
        if (ReopenBlocked(anchor)) return;
        var theme = anchor.ActualTheme;
        var presenterStyle = CreateCompactFlyoutPresenterStyle(theme);
        var ownedTips = new List<ToolTip>();
        void CloseTips()
        {
            foreach (var tip in ownedTips) tip.IsOpen = false;
        }
        Flyout? flyout = null;
        void Dismiss() { CloseTips(); flyout?.Hide(); }
        var list = options as IReadOnlyCollection<CompactMenuOption> ?? options.ToList();
        options = list;
        var panel = BuildCompactMenuPanel(list, Dismiss, ownedTips, theme);
        // The panel takes its width from the table columns, at least 110 (border 1 + padding 4 a side).
        panel.MinWidth = 110 - 2 * MenuContentInset;
        flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = presenterStyle,
            Content = ConsoleMenuSurface.Wrap(panel, theme)
        };
        flyout.Closing += (_, _) => CloseTips();
        flyout.Closed += (_, _) => { CloseTips(); onClosed?.Invoke(); };
        TrackExpanded(anchor, flyout);
        bool menuHasIcons = options.Any(o => o.Icon != ConsoleIconKind.None || !string.IsNullOrEmpty(o.IconGlyph));
        ShowAligned(flyout, anchor, AlignedMenuLeft(anchor, menuHasIcons));
    }

    // Figma 2.0/Flyout: presenter border 1 + padding 4 before the items; menu items 10 side padding,
    // 16 icon, 12 icon-to-text gap. The menu opens 3 px below the button.
    // Figma 2.0 menus: body text 13, secondary text (aspect ratios, VM states) 12.
    private const double MenuFontSize = 13, MenuSecondaryFontSize = 12;
    private const double MenuContentInset = 5, MenuItemPadding = 10, MenuIconSize = 16, MenuIconGap = 8, MenuGapBelow = 3,
        MenuRowSpacing = 4;
    // VM switcher rows (Figma): 8 side padding, OS icon 16, 8 to the name.
    private const double SwitcherRowPadding = 8;

    // Opens a title-strip dropdown menu so its content lines up with the button's content; other
    // anchors keep the default placement.
    // The card sits inside ConsoleMenuSurface.ShadowMargin, so the popup opens that much up and left.
    // The menu is placed against the button's parent, not the button: a click opens it while the
    // button is still shrinking from its press (scale 0.9 about its centre), and a windowed popup takes
    // a position given against the button through the button's rendered scale, which moved the menu
    // right by up to 5% of the button's width. The parent is never scaled, and the button's layout
    // offset in it is unaffected by the press.
    internal const string SubmenuTag = "ConsoleSubmenu";
    // The submenu open from the title-bar menu, its row, and the last one closed (row, time).
    private static FlyoutBase? OpenSubmenu;
    private static FrameworkElement? OpenSubmenuAnchor;
    private static (FrameworkElement? Row, long At) SubmenuClosedAt;

    private static void ShowAligned(FlyoutBase flyout, FrameworkElement anchor, double? menuLeft)
    {
        var margin = ConsoleMenuSurface.ShadowMargin;
        if (anchor.Tag is SubmenuTag)
        {
            // Clicks on the parent menu reach its rows while this submenu is open, so another row
            // switches submenus in one click (the row closes this one first, see OpenSubmenu).
            flyout.OverlayInputPassThroughElement = VisualTreeHelper.GetParent(anchor) as UIElement;
            OpenSubmenu = flyout;
            OpenSubmenuAnchor = anchor;
            flyout.Closed += (_, _) =>
            {
                if (OpenSubmenu != flyout) return;
                OpenSubmenu = null;
                OpenSubmenuAnchor = null;
                SubmenuClosedAt = (anchor, Environment.TickCount64);
            };
            // A title-bar dropdown opened from a row of the title-bar menu: to the right of the row, its
            // first item level with the row (card padding 4 + border 1 above it).
            flyout.ShowAt(anchor, new FlyoutShowOptions
            {
                Position = new Windows.Foundation.Point(anchor.ActualWidth + MenuContentInset + 4 - margin.Left, -MenuContentInset - margin.Top),
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Standard
            });
            return;
        }
        var target = VisualTreeHelper.GetParent(anchor) as FrameworkElement ?? anchor;
        // Layout offset (ActualOffset): a transform query would include the press's scale.
        var at = target == anchor ? default : anchor.ActualOffset;
        // Snapped to a whole device pixel, as the popup itself is placed.
        double scale = anchor.XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        double x = Math.Round(((double)at.X + (menuLeft ?? 0) - margin.Left) * scale, MidpointRounding.AwayFromZero) / scale;
        flyout.ShowAt(target, new FlyoutShowOptions
        {
            Position = new Windows.Foundation.Point(x, (double)at.Y + anchor.ActualHeight + MenuGapBelow - margin.Top),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShowMode = FlyoutShowMode.Standard
        });
    }

    // Menu left edge relative to the anchor: the menu's first column (icon, or text when the menu has
    // no icons) starts where the button's first content starts, icon or text (power: its icon; VM:
    // its OS icon). The resolution caret and the zoom magnifier are not counted: their text leads.
    private static double? AlignedMenuLeft(FrameworkElement anchor, bool menuHasIcons)
    {
        if (anchor is not ContentControl { Tag: DropdownTag } control) return null;
        try
        {
            double? lead = FirstContentLeft(control.Content as DependencyObject, anchor);
            return lead is { } left ? left - (LaidOutContentInset(anchor) + MenuItemPadding) : null;
        }
        catch (ArgumentException) { }
        return null;
    }

    // The card's 1 DIP border is laid out as whole device pixels (2 px at 150%), so the items start a
    // little further in than MenuContentInset at some scales.
    private static double LaidOutContentInset(FrameworkElement anchor)
    {
        double scale = anchor.XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        return Math.Round(scale, MidpointRounding.AwayFromZero) / scale + (MenuContentInset - 1);
    }

    private static double? FirstContentLeft(DependencyObject? node, FrameworkElement anchor)
    {
        switch (node)
        {
            case null:
                return null;
            case UIElement { Visibility: Visibility.Collapsed }:
                return null;
            case TextBlock text:
                return TextLeft(text, anchor);
            case Image image:
                return image.TransformToVisual(anchor).TransformPoint(default).X;
            case ConsoleStrokeIcon { Kind: ConsoleIconKind.CaretRight }:
                return null;
            case ConsoleStrokeIcon icon:
                // The 16 x 16 icon box, also when the icon element is laid out wider.
                return icon.TransformToVisual(anchor).TransformPoint(
                    new Windows.Foundation.Point((icon.ActualWidth - icon.IconSize) / 2, 0)).X;
        }
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
            if (FirstContentLeft(VisualTreeHelper.GetChild(node, i), anchor) is { } left) return left;
        return null;
    }

    // Left edge of the rendered glyphs, also for centred text in a wider box.
    private static double TextLeft(TextBlock text, FrameworkElement anchor)
    {
        double left = text.TransformToVisual(anchor).TransformPoint(default).X;
        if (text.TextAlignment == TextAlignment.Center)
        {
            var probe = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontWeight = text.FontWeight, FontFamily = text.FontFamily };
            probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            left += Math.Max(0, (text.ActualWidth - probe.DesiredSize.Width) / 2);
        }
        return left;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : class
    {
        if (root == null) return null;
        if (root is T match) return match;
        if (root is Panel panel)
            foreach (var child in panel.Children)
                if (FindDescendant<T>(child) is { } found) return found;
        if (root is ContentControl { Content: DependencyObject inner }) return FindDescendant<T>(inner);
        return null;
    }

    private IConsoleDisplayModes? DisplayModes => connection as IConsoleDisplayModes ?? connection?.Video as IConsoleDisplayModes;
    private bool CanOperateInput => sessionState.CanInput ||
        (sessionState.Allows(ConsoleCapabilities.Input) && ConsoleBackend.GetDesktopControls(connection) is { CanTakeControl: true });
    private bool CanChangeDisplay => sessionState.Allows(ConsoleCapabilities.DisplayResize) &&
        (ConsoleBackend.GetDesktopControls(connection) is { } controls
            ? (sessionState.CanInput && controls.CanSetResolution) || controls.CanTakeControl
            : sessionState.CanInput && Granted(ConsoleCapabilities.Input) && Granted(ConsoleCapabilities.DisplayResize));

    private void OnResolutionMenu(object sender, RoutedEventArgs args)
    {
        if (!CanChangeDisplay) return;
        var current = liveSize ?? requestedSize;
        var source = connection;
        if (DisplayModes is { } modes)
        {
            IReadOnlyList<ConsoleDisplayMode> choices;
            try { choices = modes.GetModes(); }
            catch (Exception) { ResizeRejected(); return; }
            var anchor = sender as FrameworkElement ?? Resolution;
            var controls = ConsoleBackend.GetDesktopControls(modes as IConsoleConnection);
            if (controls is { CanDynamicDisplay: true })
            {
                ShowExternalResolutionMenu(controls, choices, anchor);
                return;
            }
            ShowCompactFlyout(anchor, choices.DistinctBy(mode => (mode.Width, mode.Height)).Select(mode => WithAspect(AsyncMenuOption(
                L10n.Format("Console_SizeChoice", mode.Width, mode.Height),
                (mode.Width, mode.Height) == current, true, async () =>
                {
                    if (!CanChangeDisplay || source != connection) return;
                    ForgetExpandedPreset();
                    if (controls is { HasControl: false } && !await TryAcquireInputControlAsync())
                    {
                        ResizeRejected();
                        return;
                    }
                    ConsoleDisplayModeResult result;
                    try { result = await Task.Run(() => controls?.SetResolution(mode.Id) ?? modes.SetMode(mode.Id)); }
                    catch (Exception) { ResizeRejected(); return; }
                    if (source != connection) return;
                    if (!result.Accepted || result.ActiveMode is not { } applied) { ResizeRejected(); return; }
                    requestedSize = (applied.Width, applied.Height);
                    ResetWindowFit();
                    SetFrameSize(applied.Width, applied.Height);
                    RememberDisplay();
                    Render();
                    FocusGuestSurface();
                }), mode.Width, mode.Height)));
            return;
        }
        ShowFixedResolutionMenu(sender as FrameworkElement ?? Resolution);
    }

    // Auto takes over the window as it is; the guest is asked for a new resolution only when its picture
    // does not already fit (a preset shown 1:1 stays untouched).
    private void ChooseAutoResolution()
    {
        ForgetExpandedPreset();
        fixedSize = null;
        ResetWindowFit();
        var target = ResolvePreferredEnhancedSize();
        requestedSize = target;
        RememberDisplay();
        var (guestW, guestH, scale) = GuestTarget(target.Width, target.Height);
        bool fits = liveSize is { } live && appliedGuestScale == scale &&
            ConsoleDisplayPolicy.GuestFrameFits(live.Width, live.Height, guestW, guestH);
        if (!fits)
        {
            if (connection?.Video?.Resize(guestW, guestH, scale) == true)
                ApplyGuestScale(scale);
            else
                ScheduleAutoGuestResize();
        }
        SizeSurface();
        Render();
        FocusGuestSurface();
    }

    // Enhanced session: the guest exposes no mode list, so the menu offers the presets this display can
    // show 1:1, worked out anew every time it opens (Figma "分辨率菜单（按显示器生成预设）").
    private void ShowFixedResolutionMenu(FrameworkElement anchor)
    {
        var source = connection;
        var limits = NormalViewportLimits();
        var presets = ConsoleDisplayPolicy.PresetSizes(limits.MinW, limits.MaxW, limits.MinH, limits.MaxH, fixedSize);
        var menuOptions = new List<CompactMenuOption>(presets.Count + 1)
        {
            WithAutoValue(new(L10n.Get("Common_Auto"), fixedSize == null, true, () =>
            {
                if (!CanChangeDisplay || source != connection) return;
                ChooseAutoResolution();
            }, SeparatorAfter: presets.Count > 0), AutoResolutionValue)
        };
        foreach (var (width, height, scaled) in presets)
        {
            var chosen = (Width: width, Height: height);
            bool tooLarge = width > limits.MaxW || height > limits.MaxH;
            var option = new CompactMenuOption(
                L10n.Format("Console_SizeChoice", chosen.Width, chosen.Height),
                fixedSize == chosen,
                true,
                () =>
                {
                    if (!CanChangeDisplay || source != connection) return;
                    ForgetExpandedPreset();
                    fixedSize = chosen;
                    requestedSize = chosen;
                    ResetWindowFit();
                    var (guestW, guestH, scale) = GuestTarget(chosen.Width, chosen.Height);
                    userResizePending = true;
                    if (connection?.Video?.Resize(guestW, guestH, scale) != true) { ResizeRejected(); return; }
                    bool scaleChanged = appliedGuestScale != scale;
                    appliedGuestScale = scale;
                    if (scaleChanged) UpdateCursor();
                    FitWindowToAspect(chosen.Width, chosen.Height);
                    RememberDisplay();
                    Render();
                    FocusGuestSurface();
                });
            menuOptions.Add(scaled
                ? option with
                {
                    Trailing = L10n.Get("Console_SizeScaled"),
                    TrailingIsNote = true,
                    Tooltip = L10n.Get(tooLarge ? "Console_SizeTooLargeTip" : "Console_SizeTooSmallTip")
                }
                : WithAspect(option, width, height));
        }
        ShowCompactFlyout(anchor, menuOptions);
    }

    private async Task<bool> AcquireDisplayControlOnClickAsync(IConsoleDesktopControls controls)
    {
        var source = controls.Connection;
        if (closing || !CanChangeDisplay || source != connection) return false;
        if (controls.HasControl || await TryAcquireInputControlAsync())
            return !closing && source == connection && controls.HasControl && CanChangeDisplay;
        if (source == connection && !closing)
        {
            userResizePending = true;
            ResizeRejected();
        }
        return false;
    }

    private void ShowExternalResolutionMenu(IConsoleDesktopControls controls, IReadOnlyList<ConsoleDisplayMode> choices, FrameworkElement anchor)
    {
        var options = new List<CompactMenuOption>
        {
            WithAutoValue(AsyncMenuOption(L10n.Get("Common_Auto"), fixedSize == null, true, async () =>
            {
                if (!await AcquireDisplayControlOnClickAsync(controls)) return;
                ForgetExpandedPreset();
                externalResizeGeneration++;
                externalPendingResize = null;
                fixedSize = null;
                RememberDisplay();
                if (TryGetTargetGuestPixelSize(out int w, out int h))
                {
                    bool matches = !externalResizeInFlight && LiveSizeMatches(w, h);
                    uint scale = EffectiveDesktopScale(w);
                    if (!matches || scale != appliedGuestScale)
                        EnqueueExternalDisplayResize(controls.Connection, matches ? 0 : w, matches ? 0 : h, scale, dynamic: true, userInitiated: true);
                    else SizeSurface();
                }
                else ScheduleAutoGuestResize(immediate: true);
                Render();
                FocusGuestSurface();
            }, separatorAfter: true), AutoResolutionValue)
        };
        foreach (var mode in choices.DistinctBy(mode => (mode.Width, mode.Height)))
        {
            var size = (mode.Width, mode.Height);
            options.Add(WithAspect(AsyncMenuOption(L10n.Format("Console_SizeChoice", size.Width, size.Height), fixedSize == size, true, async () =>
            {
                if (!await AcquireDisplayControlOnClickAsync(controls)) return;
                ForgetExpandedPreset();
                ResetWindowFit();
                uint scale = EffectiveDesktopScale(size.Width);
                if (!externalResizeInFlight && liveSize == size && appliedGuestScale == scale)
                {
                    fixedSize = requestedSize = size;
                    FitWindowToAspect(size.Width, size.Height);
                    RememberDisplay();
                    Render();
                }
                else EnqueueExternalDisplayResize(controls.Connection, size.Width, size.Height, scale, dynamic: false, userInitiated: true);
                FocusGuestSurface();
            }), size.Width, size.Height));
        }
        ShowCompactFlyout(anchor, options);
    }

    private void OnZoomMenu(object sender, RoutedEventArgs args)
    {
        if (UsesGuestDesktopScale)
        {
            var source = connection;
            ShowCompactFlyout(sender as FrameworkElement ?? Zoom, ((int[])[0, 300, 250, 200, 175, 150, 125, 100]).Select(value => AsyncMenuOption(
                ZoomText(value),
                value == desktopScale,
                true,
                async () =>
                {
                    if (ConsoleBackend.GetDesktopControls(source) is { } controls)
                    {
                        if (!await AcquireDisplayControlOnClickAsync(controls)) return;
                        desktopScale = value;
                        if (zoom != 0) { zoom = 0; SizeSurface(); }
                        RememberDisplay();
                        int refWidth = liveSize?.Width ?? (TryGetTargetGuestPixelSize(out int w, out _) ? w : requestedSize.Width);
                        EnqueueExternalDisplayResize(controls.Connection, 0, 0, EffectiveDesktopScale(refWidth), dynamic: fixedSize == null, userInitiated: true);
                        if (value == 0) ScheduleAutoGuestResize();
                        UpdateCursor();
                        Render();
                        FocusGuestSurface();
                        return;
                    }
                    if (!CanChangeDisplay || source != connection) return;
                    desktopScale = value;
                    RememberDisplay();
                    if (zoom != 0) { zoom = 0; SizeSurface(); }
                    var current = UsesLocalDesktopScale ? ResolvePreferredEnhancedSize() : liveSize ?? ResolvePreferredEnhancedSize();
                    userResizePending = true;
                    var (guestW, guestH, scale) = GuestTarget(current.Width, current.Height);
                    if (connection?.Video?.SupportsResize == true
                        && !connection.Video.Resize(guestW, guestH, scale))
                    {
                        ResizeRejected();
                    }
                    else
                    {
                        appliedGuestScale = scale;
                    }
                    if (value == 0) ScheduleAutoGuestResize();
                    UpdateCursor();
                    Render();
                    FocusGuestSurface();
                },
                separatorAfter: value == 0)).Select(option => option.Label == ZoomText(0) ? WithAutoValue(option, AutoZoomValue) : option));
            return;
        }
        ShowCompactFlyout(sender as FrameworkElement ?? Zoom, ((int[])[0, 200, 150, 125, 100, 75, 50]).Select(value => new CompactMenuOption(
            ZoomText(value),
            value == zoom,
            true,
            () => { zoom = value; RememberDisplay(); if (value == 0) { ResetWindowFit(); FitWindowToAspect(); } SizeSurface(); Render(); FocusGuestSurface(); },
            SeparatorAfter: value == 0)).Select(option => option.Label == ZoomText(0) ? WithAutoValue(option, AutoZoomValue) : option));
    }

    private bool CanSelectExternalSession(out string? disabledReason)
    {
        var snapshot = ConsoleBackend.InspectExtension(vm.Id);
        if (ConsoleBackendIds.CanSelectExtension(ConsoleBackend.ExtensionRegistered && AppBackend.Current.Extensions.Current?.Console?.Allows(Extensions.ExtensionFeatures.Session) == true, snapshot, out string? reasonKey))
        {
            disabledReason = null;
            return true;
        }
        disabledReason = L10n.Get(reasonKey!);
        return false;
    }

    private void OnSessionModeMenu(object sender, RoutedEventArgs args) =>
        ShowCompactFlyout((FrameworkElement)sender, SessionModeOptions());

    private bool CanUseConsoleGuestTools()
    {
        if (!Appearance.Settings.ShowsConsole) return false;
        if (!AppBackend.Current.Extensions.HasConsoleGuestToolsIso) return false;
        if (!ConsoleBackend.ExtensionRegistered) return false;
        if (AppBackend.Current.Extensions.Current?.Console?.Allows(Extensions.ExtensionFeatures.Session) != true) return false;
        var snapshot = ConsoleBackend.InspectExtension(vm.Id);
        return snapshot.Host.Code == ConsoleExtensionStateCode.Ready &&
               snapshot.Authorization.Code == ConsoleExtensionStateCode.Ready;
    }

    private bool guestToolsMountedHint;
    private bool guestToolsBusy;

    private async Task RefreshGuestToolsHintAsync(Guid targetVmId, CancellationToken token)
    {
        try
        {
            var status = await AppBackend.Current.Extensions.GetConsoleGuestToolsStatusAsync(targetVmId, token).ConfigureAwait(false);
            if (token.IsCancellationRequested || closing || !status.Success || status.Data is null) return;
            bool mounted = status.Data.Available && status.Data.Mounted;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (closing || vm.Id != targetVmId) return;
                if (guestToolsMountedHint != mounted)
                {
                    guestToolsMountedHint = mounted;
                    Render();
                }
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { }
    }

    private void OnStateGuestToolsAction(object sender, RoutedEventArgs e)
    {
        if (closing || guestToolsBusy) return;
        _ = UiEvent.RunAsync(ToggleConsoleGuestToolsIsoAsync, Notify);
    }

    private async Task ToggleConsoleGuestToolsIsoAsync()
    {
        if (guestToolsBusy) return;
        guestToolsBusy = true;
        Render();
        try
        {
            var ext = AppBackend.Current.Extensions;
            var status = await ext.GetConsoleGuestToolsStatusAsync(vm.Id, CancellationToken.None);
            if (!status.Success || status.Data is null || !status.Data.Available)
            {
                Notify(status.Error ?? L10n.Get("Extension_Missing"), InfoBarSeverity.Warning);
                return;
            }
            if (status.Data.Mounted)
            {
                var eject = await ext.EjectConsoleGuestToolsIsoAsync(vm.Id, CancellationToken.None);
                if (eject.Success)
                {
                    guestToolsMountedHint = false;
                    Notify(L10n.Get("Console_GuestToolsEjected"), InfoBarSeverity.Success);
                }
                else
                {
                    Notify(eject.Error ?? L10n.Get("Extension_Error"), InfoBarSeverity.Error);
                }
                return;
            }
            var mount = await ext.MountConsoleGuestToolsIsoAsync(vm.Id, CancellationToken.None);
            if (mount.Success)
            {
                guestToolsMountedHint = true;
                Notify(L10n.Get("Console_GuestToolsMounted"), InfoBarSeverity.Success);
            }
            else
            {
                Notify(mount.Error ?? L10n.Get("Extension_Error"), InfoBarSeverity.Error);
            }
        }
        finally
        {
            guestToolsBusy = false;
            if (!closing) Render();
        }
    }

    private List<CompactMenuOption> SessionModeOptions()
    {
        bool canEnhanced = powerState == VmState.Running && view != View.Disabled && enhancedAvailable;
        string enhancedUnavailableReason = hostEnhancedEnabled switch
        {
            false => L10n.Get("Console_EnhancedHostDisabled"),
            true => L10n.Get("Console_EnhancedGuestUnavailable"),
            null => L10n.Get("Console_EnhancedUnavailable")
        };
        var options = new List<CompactMenuOption>(4)
        {
            new(L10n.Get("Settings_Basic"), sessionState.ActiveBackend == "RdpBasic", true, () => ChooseSessionMode(ConsoleSessionMode.RdpBasic)),
            new(L10n.Get("Settings_Enhanced"), IsEnhanced, canEnhanced, () => ChooseSessionMode(ConsoleSessionMode.RdpEnhanced),
                canEnhanced ? null : enhancedUnavailableReason),
        };
        if (AppBackend.Current.Extensions.Current?.Console == null || Appearance.Settings.ShowsConsole || sessionState.ActiveBackend == ConsoleBackendIds.External || sessionState.Target == ConsoleSessionMode.External)
        {
            bool activeExternal = sessionState.ActiveBackend == ConsoleBackendIds.External;
            string? externalReason = null;
            bool canExternal = activeExternal || CanSelectExternalSession(out externalReason);
            bool hasGuestIso = CanUseConsoleGuestTools();
            options.Add(new(L10n.Get("Settings_SuperSession"), activeExternal, canExternal,
                () => ChooseSessionMode(ConsoleSessionMode.External), canExternal ? null : externalReason, SeparatorAfter: hasGuestIso));
            if (hasGuestIso)
            {
                options.Add(AsyncMenuOption(
                    L10n.Get(guestToolsMountedHint ? "Console_EjectGuestTools" : "Console_MountGuestTools"),
                    guestToolsMountedHint,
                    !guestToolsBusy,
                    ToggleConsoleGuestToolsIsoAsync));
            }
        }
        return options;
    }


    // A session mode picked in the title bar is remembered for this VM across app restarts; the
    // default session setting itself is left alone.
    private void ChooseSessionMode(ConsoleSessionMode mode)
    {
        RememberSessionChoice(mode);
        SwitchSessionMode(mode);
    }

    private void RememberSessionChoice(ConsoleSessionMode mode) =>
        PersistSetting(Appearance.Settings.WithVmConsole(vm.Id, p => p with { LastConsoleSession = mode }));

    // Figma State card / Title strip: the play icon is green to start and blue to resume, in both themes.
    private static readonly Windows.UI.Color StartIconColor = Windows.UI.Color.FromArgb(0xFF, 0x2C, 0xDE, 0x2C);
    private static readonly Windows.UI.Color ResumeIconColor = Windows.UI.Color.FromArgb(0xFF, 0x40, 0xC4, 0xF6);

    // Dimmed to 38% like the other disabled content.
    private static void PaintPlayIcon(ConsoleStrokeIcon icon, Windows.UI.Color color, bool enabled)
    {
        if (!enabled) color.A = 0x61;
        icon.Tint = color;
    }

    private bool ResumesFromPower => powerState is VmState.Saved or VmState.Suspended;

    // Title strip and capsule: only the play icon has its own colour (as the state card's); the power icon follows the button.
    // An inactive window dims it with the other tools.
    private void SyncPlayIconColors()
    {
        foreach (var icon in (ConsoleStrokeIcon[])[PowerIcon, CapsulePowerIcon])
            if (icon.Kind == ConsoleIconKind.Play) PaintPlayIcon(icon, ResumesFromPower ? ResumeIconColor : StartIconColor, Power.IsEnabled && active);
            else icon.Tint = null;
    }

    private bool CanRunPower(VmPowerAction action) =>
        !busyPower || (activePowerAction != VmPowerAction.TurnOff
            && action != activePowerAction
            && action is VmPowerAction.TurnOff or VmPowerAction.Restart);

    private void OnPowerMenu(object sender, RoutedEventArgs args)
    {
        if (powerState != VmState.Running)
        {
            RunPower(VmPowerAction.Start);
            return;
        }
        var options = new List<CompactMenuOption>(6);
        void Add(VmPowerAction action, string key, ConsoleIconKind icon, bool separatorAfter = false)
        {
            options.Add(new CompactMenuOption(
                Label: L10n.Get(key),
                Selected: false,
                Enabled: CanRunPower(action),
                OnClick: () => RunPower(action),
                SeparatorAfter: separatorAfter,
                IsDanger: action == VmPowerAction.TurnOff,
                Icon: icon));
        }
        // \u4E3B\u6309\u94AE\u4E0D\u518D\u76F4\u63A5\u6267\u884C\u9ED8\u8BA4\u7535\u6E90\u52A8\u4F5C\uFF0C\u56E0\u6B64\u83DC\u5355\u59CB\u7EC8\u5217\u51FA\u5168\u90E8\u64CD\u4F5C\u3002
        // Figma order: shut down, restart, pause, save, | force turn off.
        Add(VmPowerAction.Stop, "Dash_Power_ShutDown", ConsoleIconKind.Power);
        Add(VmPowerAction.Restart, "Dash_Power_Restart", ConsoleIconKind.Restart);
        Add(VmPowerAction.Suspend, "Dash_Power_Pause", ConsoleIconKind.Pause);
        Add(VmPowerAction.Save, "Dash_Power_SaveState", ConsoleIconKind.Save, separatorAfter: true);
        Add(VmPowerAction.TurnOff, "Dash_Power_ForceTurnOff", ConsoleIconKind.Power);
        ShowCompactFlyout(sender as FrameworkElement ?? Power, options);
    }

    private void ApplyFullscreenBarVisibility()
    {
        var items = Appearance.Settings.FullscreenBarItems;
        CapsuleSwitcher.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.VmName));
        CapsuleAspect.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.AspectLock));
        CapsuleTheme.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Theme));
        CapsulePower.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Power));
        CapsuleResolution.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Resolution));
        CapsuleZoom.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Zoom));
        CapsuleMode.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.SessionMode));
        CapsuleQuality.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.EnhancedQuality));
        CapsuleAudio.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Audio));
        CapsuleMic.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Mic));
        CapsuleSas.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Sas));
        CapsuleFps.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Fps));
        CapsuleScreenshot.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Screenshot));
        ApplyBarOrder(CapsuleTools, CapsuleOrder(), CapsuleElement);
        // 个性化: the capsule's fill and edge at the background opacity, its content at the text opacity.
        var capsuleTheme = Root.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        capsuleBackground.Color = ((SolidColorBrush)ConsoleBrush("ConsoleCapsuleBackground", capsuleTheme)).Color;
        capsuleBorder.Color = ((SolidColorBrush)ConsoleBrush("ConsoleCapsuleBorder", capsuleTheme)).Color;
        capsuleBackground.Opacity = capsuleBorder.Opacity = Appearance.Settings.ConsoleBackgroundOpacityFactor;
        Capsule.Background = capsuleBackground;
        Capsule.BorderBrush = capsuleBorder;
        Capsule.Child.Opacity = Appearance.Settings.ConsoleTextOpacityFactor;
    }

    private readonly SolidColorBrush titleBackground = new(), capsuleBackground = new(), capsuleBorder = new();

    // Right-click on the capsule: the same display menu as the title bar, for the capsule's items.
    private void OnCapsuleContextRequested(object sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        args.Handled = true;
        if (!args.TryGetPosition(Root, out var at))
        {
            var corner = Capsule.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, Capsule.ActualHeight));
            at = corner;
        }
        ShowTitleBarMenu(at);
    }

    private void OnStateAction(object sender, RoutedEventArgs e)
    {
        if (view == View.Stopped) RunPower(VmPowerAction.Start);
        else if (view == View.Disabled) RunEnableConsole();
        else
        {
            BeginManualSwitch(sessionState.Preference);
            reconnect = true;
            retryPending = false;
            retryBudget = StartupRetryLimit;
            sessionState.ResetFallback();
            ResetWindowFit();
            SetView(View.Connecting);
            RefreshSoon();
        }
    }

    private void RunEnableConsole()
    {
        if (closing || !switchWork.IsCompleted || busyEnableConsole || consoleEnablePending || busyPower) return;
        _ = UiEvent.RunAsync(() => EnableConsoleAsync(vm.Id, ++powerGeneration), Notify);
    }

    private async Task EnableConsoleAsync(Guid id, long generation)
    {
        busyEnableConsole = true;
        Render();
        bool CurrentOperation() => generation == powerGeneration && !closing && vm.Id == id;
        try
        {
            var result = await Task.Run(() => backend.Settings.SetConsoleSupportAsync(id, true));
            if (!CurrentOperation()) return;
            if (!result.Success)
            {
                Notify(CoreMessageResolver.ResolveError(result));
                RefreshSoon();
                return;
            }
            cachedSettingsRow = null;
            fastModeSwitch = false;
            reconnect = true;
            retryPending = false;
            retryBudget = StartupRetryLimit;
            sessionState.ResetFallback();
            consoleEnablePending = true;
            RefreshSoon();
        }
        finally
        {
            if (generation == powerGeneration)
            {
                busyEnableConsole = false;
                if (!closing) Render();
            }
        }
    }

    private void OnPrimaryPower(object sender, RoutedEventArgs e) => OnPowerMenu(sender, e);

    private void RunPower(VmPowerAction action)
    {
        if (closing || !switchWork.IsCompleted || !CanRunPower(action)) return;
        _ = UiEvent.RunAsync(() => ChangePowerAsync(vm.Id, action, ++powerGeneration), Notify);
    }

    private async Task ChangePowerAsync(Guid id, VmPowerAction action, long generation)
    {
        busyPower = true;
        activePowerAction = action;
        Render();
        bool CurrentOperation() => generation == powerGeneration && !closing && vm.Id == id;
        try
        {
            if (action == VmPowerAction.TurnOff)
            {
                if (Root.XamlRoot is not { } xamlRoot
                    || !await VmPowerFallback.ConfirmTurnOffAsync(xamlRoot, Root.ActualTheme, vm.Name, dialog => confirmation = dialog)
                    || !CurrentOperation()) return;
            }
            var result = await Task.Run(() => backend.Lifecycle.ExecuteControlActionAsync(id, action));
            if (!CurrentOperation()) return;
            bool escalatedRestart = false;
            if (!result.Success)
            {
                if (action == VmPowerAction.Restart)
                {
                    var (escalated, resetResult) = await VmPowerFallback.TryForceResetAsync(backend.Lifecycle, id, result);
                    if (!CurrentOperation()) return;
                    escalatedRestart = escalated;
                    if (!escalated) { Notify(CoreMessageResolver.ResolveError(resetResult)); RefreshSoon(); return; }
                }
                else if (action == VmPowerAction.Stop && VmPowerFallback.CanEscalate(result))
                {
                    string reason = CoreMessageResolver.ResolveError(result);
                    if (!await VmPowerFallback.ConfirmForceTurnOffAsync(Root.XamlRoot, Root.ActualTheme, vm.Name, reason, d => confirmation = d)
                        || !CurrentOperation())
                    {
                        if (CurrentOperation()) RefreshSoon();
                        return;
                    }
                    var turnOff = await Task.Run(() => backend.Lifecycle.ExecuteControlActionAsync(id, VmPowerAction.TurnOff));
                    if (!CurrentOperation()) return;
                    if (!turnOff.Success) Notify(CoreMessageResolver.ResolveError(turnOff));
                    RefreshSoon();
                    return;
                }
                else
                {
                    Notify(CoreMessageResolver.ResolveError(result));
                    RefreshSoon();
                    return;
                }
            }
            if (action is VmPowerAction.Start or VmPowerAction.Restart)
            {
                await DropConnectionAsync();
                if (!CurrentOperation()) return;
                reconnect = true;
                retryPending = false;
                retryBudget = StartupRetryLimit;
                sessionState.ResetFallback();
                ResetWindowFit();
                SetView(View.Connecting);
                if (escalatedRestart) Notify(L10n.Get("Dash_Power_RestartEscalated"), InfoBarSeverity.Warning);
            }
            RefreshSoon();
        }
        finally
        {
            if (generation == powerGeneration)
            {
                confirmation = null;
                busyPower = false;
                activePowerAction = null;
                if (!closing) Render();
            }
        }
    }

    private void OnMute(object sender, RoutedEventArgs args)
    {
        if (!Audio.IsEnabled || playback == null) return;
        bool external = sessionState.ActiveBackend == ConsoleBackendIds.External;
        bool nextMuted = !PlaybackMuted;
        if (external)
        {
            externalMuted = nextMuted;
            pendingExternalMute = (vm.Id, nextMuted);
        }
        else
        {
            muted = nextMuted;
            RememberDisplay();
            _ = Appearance.Set(Appearance.Settings.WithVmConsoleAudioMuted(vm.Id, nextMuted));
        }
        playback.SetMuted(nextMuted);
        Render();
        FocusGuestSurface();
        if (external && externalMuteSave.IsCompleted)
            externalMuteSave = SaveExternalMuteAsync();
    }

    private async Task SaveExternalMuteAsync()
    {
        while (pendingExternalMute is { } requested)
        {
            string? error = null;
            try
            {
                var result = await backend.Lifecycle.SetMetadataAsync(requested.Vm, VmMetadataKeys.ExternalPlayback, requested.Muted ? "Off" : "On");
                if (!result.Success) error = CoreMessageResolver.ResolveError(result);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = L10n.Get("Console_PlaybackSaveFailed");
            }
            if (pendingExternalMute != requested) continue;
            pendingExternalMute = null;
            if (error != null && !closing && vm.Id == requested.Vm) Notify(error);
        }
    }

    private bool CanSendMicrophone => sessionState.CanInput && Granted(ConsoleCapabilities.AudioInput) && Granted(ConsoleCapabilities.Input);

    private void OnMicToggle(object sender, RoutedEventArgs args)
    {
        if (!CanSendMicrophone || capture == null) return;
        capture.SetEnabled(!capture.IsEnabled);
        microphoneEnabled = capture.IsEnabled;
        RememberDisplay();
        _ = Appearance.Set(Appearance.Settings.WithVmConsoleMicrophoneEnabled(vm.Id, microphoneEnabled));
        Render();
        FocusGuestSurface();
    }

    private bool switcherLoading;

    private async void OnSwitcher(object sender, RoutedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (switcherLoading || !switchWork.IsCompleted || pollLifetime == null) return;
        if (ReopenBlocked(sender as FrameworkElement ?? Switcher)) return;
        switcherLoading = true;
        var token = pollLifetime.Token;
        var request = new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name, VmIdentityFields.State, VmMetadataFields.Key, VmMetadataFields.Value]);
        var anchor = sender as FrameworkElement ?? Switcher;
        IReadOnlyList<VmQueryRow> rows;
        try { rows = await ReadRowsAsync(request, token); }
        finally { switcherLoading = false; }
        token.ThrowIfCancellationRequested();
        var targets = rows
            .OrderBy(r => r.Get(VmIdentityFields.Name).Value, StringComparer.CurrentCultureIgnoreCase)
            .Select(row => (Row: row, Valid: Guid.TryParse(row.Key, out var id), Id: id))
            .Where(x => x.Valid)
            .Select(x =>
            {
                var state = x.Row.Get(VmIdentityFields.State);
                return new VmListItem(x.Id, x.Row.Get(VmIdentityFields.Name).Value ?? x.Row.Key, state.HasValue ? state.Value : null, "")
                    { OsIconName = OsIconSource.ReadName(x.Row) };
            })
            .ToList();
        ShowSwitcherMenu(anchor, targets);
    }, Notify);

    // VM switcher menu rows for the given machines (already sorted).
    private void ShowSwitcherMenu(FrameworkElement anchor, IReadOnlyList<VmListItem> targets)
    {
        var theme = anchor.ActualTheme;
        // Figma 2.0/Flyout/VM switcher: panel 198, one 188 x 30 item per machine; MaxWidth lets long names grow.
        var list = new StackPanel { MinWidth = 110 - 2 * MenuContentInset, Spacing = MenuRowSpacing, RequestedTheme = theme };
        string StatusOf(VmListItem t) => t.Id == vm.Id ? L10n.Get("Console_Current")
            : WindowsByVm.ContainsKey(t.Id) ? L10n.Get("Console_Open") : t.State;
        // Table layout as in the other menus: shared, left-aligned name and status columns (16 apart),
        // 8 before the 24-wide open-new column. Very long names are capped and trimmed.
        double nameColumn = Math.Min(260, targets.Select(t => TextWidth(t.Name, MenuFontSize)).DefaultIfEmpty(0).Max());
        double statusColumn = targets.Select(t => TextWidth(StatusOf(t), MenuSecondaryFontSize)).DefaultIfEmpty(0).Max();
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = CreateCompactFlyoutPresenterStyle(theme),
            // Scroll bar only when the list is taller than 400 (a code-made ScrollViewer shows it on hover otherwise).
            Content = ConsoleMenuSurface.Wrap(new ScrollViewer { MaxHeight = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list }, theme)
        };
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        foreach (var target in targets)
        {
            var id = target.Id;
            bool current = id == vm.Id, open = WindowsByVm.ContainsKey(id);
            // Row (from the item's left): OS icon +8, name +32, status 16 after the name column, open-new
            // icon in a 24 x 24 click area 8 after the status column, 4 to the item's right edge.
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(MenuIconSize) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8 + nameColumn) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16 + statusColumn) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8 + 24) });
            var icon = new Image { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            OsIconSource.Show(icon, target.OsIconName);
            content.Children.Add(icon);
            var name = new TextBlock { Text = target.Name, FontSize = MenuFontSize, Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(name, 1);
            content.Children.Add(name);
            var status = new TextBlock { FontSize = MenuSecondaryFontSize, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = .68,
                Text = StatusOf(target) };
            Grid.SetColumn(status, 2);
            content.Children.Add(status);
            var select = new Button
            {
                Content = content,
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(SwitcherRowPadding, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            // Accessible name always; the name tooltip only while the name is cut short by the column.
            AutomationProperties.SetName(select, target.Name);
            void SyncNameTip() => ToolTipService.SetToolTip(select, name.IsTextTrimmed ? target.Name : null);
            name.IsTextTrimmedChanged += (_, _) => SyncNameTip();
            SyncNameTip();
            UseToolHover(select, theme);
            select.Click += (_, _) => { flyout.Hide(); RequestSwitch(target); };
            if (!open)
            {
                // Inside the row, so hovering it keeps the whole row's hover; its own click does not
                // reach the row.
                var pop = new Button
                {
                    Content = new ConsoleStrokeIcon { Kind = ConsoleIconKind.OpenNew, IconSize = 14 },
                    Style = itemStyle,
                    Width = 24,
                    Height = 24,
                    MinWidth = 0,
                    MinHeight = 0,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Tip(pop, L10n.Get("Console_NewWindow"));
                UseToolHover(pop, theme);
                pop.Click += (_, _) => { flyout.Hide(); Open(target); };
                Grid.SetColumn(pop, 4);
                content.Children.Add(pop);
            }
            list.Children.Add(select);
        }
        list.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 2, 4, 2), Background = ConsoleBrush("ConsoleMenuSeparator", theme) });
        // Figma: the ExHyperV logo and text line up with the VM rows (icon +8, text +32).
        // Figma: "ExHyperV" with the app icon in the VM rows' columns, the open-in-new-window icon on the right.
        var openMainContent = new Grid();
        openMainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(MenuIconSize) });
        openMainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        openMainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8 + 24) });
        openMainContent.Children.Add(new Image
        {
            Width = MenuIconSize,
            Height = MenuIconSize,
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/AppIcon.png")) { DecodePixelWidth = 48 },
            VerticalAlignment = VerticalAlignment.Center
        });
        var openMainText = new TextBlock { Text = "ExHyperV", FontSize = MenuFontSize, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(openMainText, 1);
        openMainContent.Children.Add(openMainText);
        var openMain = new Button
        {
            Content = openMainContent,
            Style = itemStyle,
            Height = 30,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(SwitcherRowPadding, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        Tip(openMain, L10n.Get("Console_OpenMainWindow"));
        UseToolHover(openMain, theme);
        openMain.Click += (_, _) =>
        {
            flyout.Hide();
            ((App)Application.Current).ShowMainWindow();
        };
        list.Children.Add(openMain);
        TrackExpanded(anchor, flyout);
        // Rows: the OS icon sits under the button's OS icon, or under its name while that icon is hidden
        // (显示虚拟机图标); on the fullscreen bar the names line up.
        double? menuLeft = null;
        try
        {
            menuLeft = anchor == Switcher
                ? (SwitchIcon.Visibility == Visibility.Visible
                    ? SwitchIcon.TransformToVisual(anchor).TransformPoint(default).X
                    : TextLeft(SwitchName, anchor)) - (LaidOutContentInset(anchor) + SwitcherRowPadding)
                : FindDescendant<TextBlock>((anchor as ContentControl)?.Content as DependencyObject) is { } nameText
                    ? TextLeft(nameText, anchor) - (LaidOutContentInset(anchor) + SwitcherRowPadding + MenuIconSize + 8)
                    : null;
        }
        catch (ArgumentException) { }
        ShowAligned(flyout, anchor, menuLeft);
    }
}
