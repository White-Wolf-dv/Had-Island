using System.Diagnostics;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HadIsland.Engine;
using HadIsland.Models;
using HadIsland.Native;
using HadIsland.Services;

namespace HadIsland;

public partial class MainWindow : Window
{
    private const string PlayIconData = "M8,5.14V19.14L19,12.14L8,5.14Z";
    private const string PauseIconData = "M14,19H18V5H14M6,19H10V5H6V19Z";
    private const string VolumeIconData = "M14,3.23V5.29C16.89,6.15 19,8.83 19,12C19,15.17 16.89,17.84 14,18.7V20.77C18,19.86 21,16.28 21,12C21,7.72 18,4.14 14,3.23M16.5,12C16.5,10.23 15.5,8.71 14,7.97V16C15.5,15.29 16.5,13.76 16.5,12M3,9V15H7L12,20V4L7,9H3Z";
    private const string MuteIconData = "M12,4L9.91,6.09L12,8.18M4.27,3L3,4.27L7.73,9H3V15H7L12,20V13.27L16.25,17.53C15.58,18.04 14.83,18.46 14,18.7V20.77C15.38,20.45 16.63,19.82 17.68,18.96L19.73,21L21,19.73L12,10.73M19,12C19,12.94 18.8,13.82 18.46,14.64L19.97,16.15C20.62,14.91 21,13.5 21,12C21,7.72 18,4.14 14,3.23V5.29C16.89,6.15 19,8.83 19,12M16.5,12C16.5,10.23 15.5,8.71 14,7.97V10.18L16.45,12.63C16.5,12.43 16.5,12.21 16.5,12Z";
    private const string BrightnessIconData = "M12,18A6,6 0 0,1 6,12A6,6 0 0,1 12,6A6,6 0 0,1 18,12A6,6 0 0,1 12,18M20,15.31L23.31,12L20,8.69V4H15.31L12,0.69L8.69,4H4V8.69L0.69,12L4,15.31V20H8.69L12,23.31L15.31,20H20V15.31Z";
    private const string BoltIconData = "M11,21H10L11,14H7.5C6.92,14 6.93,13.68 7.12,13.34L12.92,3H14L13,10H16.5C17,10 17.06,10.33 16.85,10.66L11,21Z";
    private const string GamepadIconData = "M7.97,16L5,19C4.67,19.3 4.23,19.5 3.75,19.5A1.75,1.75 0 0,1 2,17.75V17.5L3,10.12C3.21,7.81 5.14,6 7.5,6H16.5C18.86,6 20.79,7.81 21,10.12L22,17.5V17.75A1.75,1.75 0 0,1 20.25,19.5C19.77,19.5 19.33,19.3 19,19L16.03,16H7.97Z";

    // Services
    private readonly SettingsService _settingsService = new();
    private readonly MediaService _mediaService = new();
    private readonly LocalPlayerService _localPlayer = new();
    private readonly AudioVisualizerService _visualizerService = new();
    private readonly VolumeService _volumeService = new();
    private readonly BrightnessService _brightnessService = new();
    private readonly QuickSettingsService _quickSettingsService;
    private readonly NotificationService _notificationService = new();
    private readonly PowerService _powerService = new();
    private readonly FileShelfService _shelfService = new();
    private readonly AppLauncherService _appLauncherService = new();
    private readonly BackdropBlurService _backdropService = new();
    private readonly TrayIconService _trayService;

    // Spring Animators (Apple-tuned stiffness & damping)
    private readonly SpringValue _springW = new(196, stiffness: 320, damping: 25.5);
    private readonly SpringValue _springH = new(32, stiffness: 320, damping: 25.5);
    private readonly SpringValue _springTopR = new(9, stiffness: 300, damping: 25);
    private readonly SpringValue _springBotR = new(13, stiffness: 300, damping: 25);
    private readonly SpringValue _springCompactAlpha = new(0, stiffness: 260, damping: 26);
    private readonly SpringValue _springExpandedAlpha = new(0, stiffness: 250, damping: 24);
    private readonly SpringValue _springHudAlpha = new(0, stiffness: 280, damping: 25);
    private readonly SpringValue _springBannerAlpha = new(0, stiffness: 260, damping: 24);
    private readonly SpringValue _springGlassAlpha = new(0, stiffness: 210, damping: 24);

    // State
    private NotchState _state = NotchState.Closed;
    private ExpandedTab _activeTab = ExpandedTab.Media;
    private ControlSubPanel _activeControlSubPanel = ControlSubPanel.None;
    private WifiNetworkItem? _pendingPasswordNetwork;
    private bool _isInlineInputActive;
    private bool _isAppPickerOpen;
    private List<AppShortcutItem> _allInstalledApps = [];
    private bool _hotspotPasswordVisible;
    private string _hotspotRealPassword = string.Empty;
    private bool _useLocalPlayer;
    private bool _isDialogOpen;
    private bool _gamingModeEnabled;
    private double _cursorNormX = 0.5;
    private double _cursorNormY = 0.25;
    private double _lastGlassRenderTime;
    private bool _renderHooked;
    private bool _isUpdatingSliders;
    private IntPtr _hwnd;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastFrameTime;

    // Timers
    private readonly DispatcherTimer _hoverOpenTimer;
    private readonly DispatcherTimer _hoverCloseTimer;
    private readonly DispatcherTimer _hudDismissTimer;
    private readonly DispatcherTimer _bannerDismissTimer;
    private readonly DispatcherTimer _systemTickTimer;
    private readonly DispatcherTimer _mediaTimelineTimer;
    private readonly DispatcherTimer _focusTimer;
    private readonly DispatcherTimer _backdropTimer;

    // Accent Theme Palette State
    private Color _accentPrimary = Color.FromRgb(124, 134, 255);
    private Color _accentSecondary = Color.FromRgb(167, 139, 250);
    private Color _accentGradStart = Color.FromRgb(99, 102, 241);
    private Color _accentGradEnd = Color.FromRgb(139, 92, 246);
    private Button[] _accentSwatches = [];

    // High-Precision Focus Timer State + Smooth Color Animation (Green -> Yellow -> Red)
    private TimeSpan _focusRemaining = TimeSpan.FromMinutes(25);
    private TimeSpan _focusPreset = TimeSpan.FromMinutes(25);
    private DateTime _focusEndUtc;
    private bool _focusRunning;
    private double _timerCurR1 = 16, _timerCurG1 = 185, _timerCurB1 = 129;   // Gradient start (Green)
    private double _timerCurR2 = 74, _timerCurG2 = 222, _timerCurB2 = 128;   // Gradient end / text (Bright Green)
    private double _timerPulsePhase;

    // File Shelf Drag-Out
    private Point _dragStartPoint;
    private ShelfItem? _dragCandidate;

    // App Launcher Drag-to-Reorder
    private const string AppReorderDragFormat = "HadIsland.AppReorder";
    private Point _appDragStartPoint;
    private AppShortcutItem? _appDragCandidate;
    private bool _isReorderingApp;
    private double _lastAppReorderSwapTime;
    private double _lastAppDragEndTime;

    private Border[] _vizBars = [];

    public MainWindow()
    {
        InitializeComponent();

        _quickSettingsService = new QuickSettingsService(_brightnessService);
        _trayService = new TrayIconService(_settingsService);

        _hoverOpenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_settingsService.Current.HoverOpenDelayMs) };
        _hoverOpenTimer.Tick += (_, _) =>
        {
            _hoverOpenTimer.Stop();
            if (NotchRoot.IsMouseOver && _state != NotchState.Expanded)
                TransitionTo(NotchState.Expanded);
        };

        _hoverCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _hoverCloseTimer.Tick += (_, _) =>
        {
            _hoverCloseTimer.Stop();
            if (!_isDialogOpen && !_isInlineInputActive && !_isReorderingApp && !NotchRoot.IsMouseOver && _state == NotchState.Expanded)
                TransitionToIdleState();
        };

        _hudDismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.1) };
        _hudDismissTimer.Tick += (_, _) =>
        {
            _hudDismissTimer.Stop();
            if (_state == NotchState.TransientHud)
                TransitionToIdleState();
        };

        _bannerDismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.6) };
        _bannerDismissTimer.Tick += (_, _) =>
        {
            _bannerDismissTimer.Stop();
            if (_state == NotchState.NotificationBanner && !NotchRoot.IsMouseOver)
                TransitionToIdleState();
        };

        _systemTickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _systemTickTimer.Tick += OnSystemTick;

        _mediaTimelineTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(150) };
        _mediaTimelineTimer.Tick += (_, _) => UpdateLiveMediaTimeline();

        _focusTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
        _focusTimer.Tick += OnFocusTimerTick;

        _backdropTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(420) };
        _backdropTimer.Tick += async (_, _) => await RefreshDesktopSnapshotAsync();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _vizBars = [VizBar0, VizBar1, VizBar2, VizBar3, VizBar4];
        _accentSwatches = [SwatchViolet, SwatchBlue, SwatchCyan, SwatchEmerald, SwatchAmber, SwatchOrange, SwatchRose, SwatchCrimson, SwatchSilver];

        CenterAtTopOfPrimaryMonitor();
        ApplyWin32NoActivateFlags();
        ApplyAccentColor(_settingsService.Current.AccentColorName, save: false);
        SyncSettingsToUi();
        ApplyTheme(_settingsService.Current.UseLiquidGlass, instant: true);
        SelectTab(ExpandedTab.Media);

        // Shelf binding
        ShelfItemsControl.ItemsSource = _shelfService.Items;
        _shelfService.Items.CollectionChanged += (_, _) => RefreshShelfUi();
        RefreshShelfUi();

        // App Launcher binding
        PinnedAppsItemsControl.ItemsSource = _appLauncherService.PinnedApps;
        _appLauncherService.PinnedApps.CollectionChanged += (_, _) => RefreshAppsUi();
        RefreshAppsUi();

        // Notifications binding
        NotificationsItemsControl.ItemsSource = _notificationService.Items;
        _notificationService.Items.CollectionChanged += (_, _) => RefreshNotificationUi();
        _notificationService.NewNotificationReceived += item => Dispatcher.InvokeAsync(() => OnIncomingNotification(item));

        // Tray icon & Global Hotkey
        _trayService.ToggleGamingModeRequested += () => SetGamingMode(!_gamingModeEnabled);
        _trayService.ToggleExpandRequested += () =>
        {
            if (_gamingModeEnabled) return;
            if (_state == NotchState.Expanded) TransitionToIdleState();
            else TransitionTo(NotchState.Expanded);
        };
        _trayService.OpenControlCenterRequested += () =>
        {
            if (_gamingModeEnabled) SetGamingMode(false);
            SelectTab(ExpandedTab.ControlCenter);
            TransitionTo(NotchState.Expanded);
        };
        _trayService.OpenAppsRequested += () =>
        {
            if (_gamingModeEnabled) SetGamingMode(false);
            SelectTab(ExpandedTab.Apps);
            TransitionTo(NotchState.Expanded);
        };
        _trayService.OpenNotificationsRequested += () =>
        {
            if (_gamingModeEnabled) SetGamingMode(false);
            SelectTab(ExpandedTab.Notifications);
            TransitionTo(NotchState.Expanded);
        };
        _trayService.SettingsChanged += () => { SyncSettingsToUi(); ApplyTheme(_settingsService.Current.UseLiquidGlass, instant: false); };
        _trayService.ExitRequested += ExitApplication;
        _trayService.Initialize(this);

        // Volume & Brightness
        _volumeService.VolumeChanged += (vol, muted) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                SyncVolumeSlider(vol, muted);
                if (_settingsService.Current.ShowVolumeHud)
                    ShowVolumeHud(vol, muted);
            });
        };
        _volumeService.Initialize();
        SyncVolumeSlider(_volumeService.CurrentVolume, _volumeService.IsMuted);

        _brightnessService.Initialize(_hwnd);
        SyncBrightnessSlider(_brightnessService.CurrentBrightness);

        // Power
        _powerService.PowerStateChanged += (pct, charging, pluggedToggle) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                UpdatePowerBadge();
                if (pluggedToggle) ShowPowerHud(pct, charging);
            });
        };
        _powerService.Start();
        UpdatePowerBadge();

        // Quick Settings
        _quickSettingsService.StateChanged += snap => Dispatcher.InvokeAsync(() => ApplyQuickSettingsUi(snap));
        await _quickSettingsService.RefreshAsync();

        // Windows Notifications Listener
        await _notificationService.InitializeAsync();
        RefreshNotificationUi();

        // Standalone Local Player + System GSMTC Media
        _localPlayer.MediaChanged += info => Dispatcher.InvokeAsync(() =>
        {
            if (_useLocalPlayer)
                ApplyMediaInfo(info);
        });

        _mediaService.MediaChanged += info => Dispatcher.InvokeAsync(() =>
        {
            if (!_useLocalPlayer)
                ApplyMediaInfo(info);
            else if (!_localPlayer.IsPlaying && info.IsPlaying)
            {
                _useLocalPlayer = false;
                UpdateMediaModeButtons();
                ApplyMediaInfo(info);
            }
        });

        await _mediaService.InitializeAsync();

        // Start in Local Player mode if local playlist exists and no system player is playing
        _useLocalPlayer = !_mediaService.Current.IsPlaying && (_localPlayer.HasTracks || !_mediaService.Current.HasSession);
        UpdateMediaModeButtons();
        ApplyMediaInfo(ActiveMediaInfo);

        _mediaTimelineTimer.Start();
        UpdateTimerTexts();

        // Initial geometry
        _springW.Snap(_settingsService.Current.ClosedWidth);
        _springH.Snap(_settingsService.Current.ClosedHeight);
        UpdateNotchVisuals();

        _systemTickTimer.Start();
        UpdateClock();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UnhookRenderLoop();
        _systemTickTimer.Stop();
        _mediaTimelineTimer.Stop();
        _focusTimer.Stop();
        _backdropTimer.Stop();
        _backdropService.Dispose();
        _visualizerService.Dispose();
        _localPlayer.Dispose();
        _mediaService.Dispose();
        _volumeService.Dispose();
        _notificationService.Dispose();
        _powerService.Dispose();
        _trayService.Dispose();
    }

    private void CenterAtTopOfPrimaryMonitor()
    {
        Left = Math.Round((SystemParameters.PrimaryScreenWidth - Width) / 2.0);
        Top = 0;
    }

    private void ApplyWin32NoActivateFlags()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = Win32Interop.GetWindowLong(_hwnd, Win32Interop.GWL_EXSTYLE);
        int updated = exStyle | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_TOPMOST;
        Win32Interop.SetWindowLong(_hwnd, Win32Interop.GWL_EXSTYLE, updated);
    }

    // =========================================================================
    // State Machine & Dynamic Spring Physics Morphing
    // =========================================================================

    private MediaInfo ActiveMediaInfo =>
        _useLocalPlayer ? _localPlayer.Current : _mediaService.Current;

    private bool IsAnyMediaPlaying =>
        _localPlayer.IsPlaying || _mediaService.Current.IsPlaying;

    private bool ShouldShowCompact =>
        IsAnyMediaPlaying || _focusRunning || _notificationService.Items.Count > 0;

    private double GetExpandedTargetHeight() => _activeTab switch
    {
        ExpandedTab.ControlCenter => _activeControlSubPanel == ControlSubPanel.None ? 358 : 388,
        ExpandedTab.Apps => _isAppPickerOpen ? 346 : 268,
        ExpandedTab.Notifications => 318,
        ExpandedTab.Settings => 306,
        _ => 226
    };

    private void TransitionToIdleState()
    {
        TransitionTo(ShouldShowCompact ? NotchState.Compact : NotchState.Closed);
    }

    private void TransitionTo(NotchState next)
    {
        if (_gamingModeEnabled && next != NotchState.Closed)
            return;

        _state = next;

        switch (next)
        {
            case NotchState.Closed:
                HideWifiPasswordPrompt();
                CloseAppPicker(updateHeight: false);
                _springW.Target = _settingsService.Current.ClosedWidth;
                _springH.Target = _settingsService.Current.ClosedHeight;
                _springTopR.Target = 9;
                _springBotR.Target = 13;
                _springCompactAlpha.Target = 0;
                _springExpandedAlpha.Target = 0;
                _springHudAlpha.Target = 0;
                _springBannerAlpha.Target = 0;
                ExpandedLayer.IsHitTestVisible = false;
                NotificationBannerLayer.IsHitTestVisible = false;
                break;

            case NotchState.Compact:
                HideWifiPasswordPrompt();
                CloseAppPicker(updateHeight: false);
                _springW.Target = _focusRunning && IsAnyMediaPlaying ? 336 : 300;
                _springH.Target = 34;
                _springTopR.Target = 10;
                _springBotR.Target = 15;
                _springCompactAlpha.Target = 1;
                _springExpandedAlpha.Target = 0;
                _springHudAlpha.Target = 0;
                _springBannerAlpha.Target = 0;
                ExpandedLayer.IsHitTestVisible = false;
                NotificationBannerLayer.IsHitTestVisible = false;
                break;

            case NotchState.TransientHud:
                _springW.Target = 324;
                _springH.Target = 44;
                _springTopR.Target = 12;
                _springBotR.Target = 18;
                _springCompactAlpha.Target = 0;
                _springExpandedAlpha.Target = 0;
                _springHudAlpha.Target = 1;
                _springBannerAlpha.Target = 0;
                ExpandedLayer.IsHitTestVisible = false;
                NotificationBannerLayer.IsHitTestVisible = false;
                break;

            case NotchState.NotificationBanner:
                _springW.Target = 398;
                _springH.Target = 74;
                _springTopR.Target = 15;
                _springBotR.Target = 24;
                _springCompactAlpha.Target = 0;
                _springExpandedAlpha.Target = 0;
                _springHudAlpha.Target = 0;
                _springBannerAlpha.Target = 1;
                ExpandedLayer.IsHitTestVisible = false;
                NotificationBannerLayer.IsHitTestVisible = true;
                break;

            case NotchState.Expanded:
                _springW.Target = 604;
                _springH.Target = GetExpandedTargetHeight();
                _springTopR.Target = _settingsService.Current.UseLiquidGlass ? 18 : 20;
                _springBotR.Target = _settingsService.Current.UseLiquidGlass ? 24 : 28;
                if (_settingsService.Current.UseLiquidGlass)
                    _ = RefreshDesktopSnapshotAsync();
                _springCompactAlpha.Target = 0;
                _springExpandedAlpha.Target = 1;
                _springHudAlpha.Target = 0;
                _springBannerAlpha.Target = 0;
                ExpandedLayer.IsHitTestVisible = true;
                NotificationBannerLayer.IsHitTestVisible = false;
                break;
        }

        EnsureRenderLoopActive();
    }

    private void EnsureRenderLoopActive()
    {
        if (_renderHooked) return;
        _lastFrameTime = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRenderFrame;
        _renderHooked = true;
    }

    private void UnhookRenderLoop()
    {
        if (!_renderHooked) return;
        CompositionTarget.Rendering -= OnRenderFrame;
        _renderHooked = false;
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Max(0.001, now - _lastFrameTime);
        _lastFrameTime = now;

        _springW.Step(dt);
        _springH.Step(dt);
        _springTopR.Step(dt);
        _springBotR.Step(dt);
        _springCompactAlpha.Step(dt);
        _springExpandedAlpha.Step(dt);
        _springHudAlpha.Step(dt);
        _springBannerAlpha.Step(dt);
        _springGlassAlpha.Step(dt);

        UpdateNotchVisuals();

        bool needsVisualizer = _state == NotchState.Compact
            && IsAnyMediaPlaying
            && _settingsService.Current.ShowAudioVisualizer;

        if (needsVisualizer) UpdateVisualizerBars();

        bool allSettled =
            _springW.IsSettled &&
            _springH.IsSettled &&
            _springTopR.IsSettled &&
            _springBotR.IsSettled &&
            _springCompactAlpha.IsSettled &&
            _springExpandedAlpha.IsSettled &&
            _springHudAlpha.IsSettled &&
            _springBannerAlpha.IsSettled &&
            _springGlassAlpha.IsSettled;

        if (allSettled && !needsVisualizer)
            UnhookRenderLoop();
    }

    private void UpdateNotchVisuals()
    {
        var geometry = NotchGeometryBuilder.Build(
            _springW.Value,
            _springH.Value,
            _springTopR.Value,
            _springBotR.Value);

        NotchPath.Data = geometry;

        double glassAlpha = Math.Clamp(_springGlassAlpha.Value, 0, 1);
        bool allowBackdrop = !BackdropBlurService.IsReducedTransparencyEnabled();

        if (glassAlpha > 0.005)
        {
            NotchGlassRimPath.Data = geometry;

            double hostWidth = WindowRootGrid.ActualWidth > 0 ? WindowRootGrid.ActualWidth : Width;
            double offsetX = Math.Max(0, (hostWidth - _springW.Value) / 2.0);
            GlassBackdropHost.Clip = NotchGeometryBuilder.Build(
                _springW.Value,
                _springH.Value,
                _springTopR.Value,
                _springBotR.Value,
                offsetX);

            if (allowBackdrop && _backdropService.HasBackdrop && !_gamingModeEnabled && Visibility == Visibility.Visible)
            {
                RenderLiquidGlassOpticalPass();
            }
        }

        GlassBackdropHost.Opacity = (allowBackdrop && _backdropService.HasBackdrop) ? glassAlpha : 0;
        NotchGlassRimPath.Opacity = glassAlpha;

        double compAlpha = Math.Clamp(_springCompactAlpha.Value, 0, 1);
        double expAlpha = Math.Clamp(_springExpandedAlpha.Value, 0, 1);
        double hudAlpha = Math.Clamp(_springHudAlpha.Value, 0, 1);
        double bannerAlpha = Math.Clamp(_springBannerAlpha.Value, 0, 1);

        CompactLayer.Opacity = compAlpha;
        CompactLayer.Width = Math.Max(220, _springW.Value);

        HudLayer.Opacity = hudAlpha;
        NotificationBannerLayer.Opacity = bannerAlpha;

        ExpandedLayer.Opacity = expAlpha;
        double scale = 0.92 + (0.08 * expAlpha);
        ExpandedScale.ScaleX = scale;
        ExpandedScale.ScaleY = scale;

        double maxOverlay = Math.Max(Math.Max(expAlpha, hudAlpha), bannerAlpha);
        CameraDot.Opacity = Math.Clamp(1.0 - maxOverlay * 1.6, 0, 0.85);
    }

    private void UpdateVisualizerBars()
    {
        double[] bands = _visualizerService.GetBandsSnapshot();
        for (int i = 0; i < _vizBars.Length && i < bands.Length; i++)
            _vizBars[i].Height = 3.5 + (bands[i] * 13.5);
    }

    // =========================================================================
    // Quick Settings / Control Center UI & Interactions
    // =========================================================================

    private void ApplyQuickSettingsUi(QuickSettingsSnapshot s)
    {
        SetTileActive(TileBtnWifi, s.WifiEnabled);
        TileWifiText.Text = s.WifiLabel;

        SetTileActive(TileBtnBluetooth, s.BluetoothEnabled);
        SetTileActive(TileBtnAirplane, s.AirplaneModeEnabled);
        SetTileActive(TileBtnNightLight, s.NightLightEnabled);

        SetTileActive(TileBtnVpn, s.VpnConnected);
        TileVpnText.Text = s.VpnLabel;

        SetTileActive(TileBtnProject, s.MultiDisplayConnected);
        SetTileActive(TileBtnCast, s.MultiDisplayConnected);
        TileCastText.Text = s.MultiDisplayConnected ? $"Displays ({s.DisplayCount})" : "Wired Display";

        SetTileActive(TileBtnHotspot, s.HotspotEnabled);
        ControlFooterInfoText.Text = $"Output: {_volumeService.ActiveDeviceName}";
    }

    private void SetTileActive(Button tile, bool active)
    {
        tile.Background = active
            ? (Brush)FindResource("TileOnBrush")
            : (Brush)FindResource("TileOffBrush");
        tile.BorderBrush = active
            ? new SolidColorBrush(Color.FromArgb(145, _accentSecondary.R, _accentSecondary.G, _accentSecondary.B))
            : (Brush)FindResource("TileOffBorderBrush");
    }

    private async void TileWifi_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await _quickSettingsService.ToggleWifiAsync();
        if (!ok) OpenControlSubPanel(ControlSubPanel.WifiNetworks);
    }

    private void TileWifiChevron_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.WifiNetworks);

    private async void TileBluetooth_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await _quickSettingsService.ToggleBluetoothAsync();
        if (!ok) OpenControlSubPanel(ControlSubPanel.BluetoothDevices);
    }

    private void TileBluetoothChevron_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.BluetoothDevices);

    private async void TileAirplane_Click(object sender, RoutedEventArgs e) => await _quickSettingsService.ToggleAirplaneModeAsync();

    private async void TileNightLight_Click(object sender, RoutedEventArgs e) => await _quickSettingsService.ToggleNightLightAsync();
    private void TileNightLightChevron_Click(object sender, RoutedEventArgs e) => _quickSettingsService.OpenNightLightSettings();

    private void TileVpn_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.VpnConnections);
    private void TileCast_Click(object sender, RoutedEventArgs e) => _quickSettingsService.OpenCastPanel();
    private void TileHotspot_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.HotspotPanel);

    private void TileProject_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.ProjectModes);
    private void TileAccessibility_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.AccessibilityTools);
    private void BtnAudioOutputs_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.AudioDevices);
    private void BtnCloseSubPanel_Click(object sender, RoutedEventArgs e) => OpenControlSubPanel(ControlSubPanel.None);

    private void SetKeyboardInputAllowed(bool allow)
    {
        _isInlineInputActive = allow;
        _trayService.AllowWindowActivation = allow;

        if (_hwnd == IntPtr.Zero) return;
        int exStyle = Win32Interop.GetWindowLong(_hwnd, Win32Interop.GWL_EXSTYLE);
        int updated = allow
            ? (exStyle & ~Win32Interop.WS_EX_NOACTIVATE)
            : (exStyle | Win32Interop.WS_EX_NOACTIVATE);
        Win32Interop.SetWindowLong(_hwnd, Win32Interop.GWL_EXSTYLE, updated);

        if (allow)
        {
            Win32Interop.SetForegroundWindow(_hwnd);
            Activate();
        }
    }

    private void HideWifiPasswordPrompt()
    {
        _pendingPasswordNetwork = null;
        WifiPasswordPrompt.Visibility = Visibility.Collapsed;
        WifiPasswordBox.Clear();
        if (_isInlineInputActive)
            SetKeyboardInputAllowed(false);
    }

    private void OpenControlSubPanel(ControlSubPanel panel)
    {
        HideWifiPasswordPrompt();
        _activeControlSubPanel = panel;
        SubPanelStatusBadge.Text = string.Empty;

        if (panel == ControlSubPanel.None)
        {
            ControlSubPanelBorder.Visibility = Visibility.Collapsed;
            ControlTilesGrid.Visibility = Visibility.Visible;
            ControlCenterTabView.Height = 296;
            if (_state == NotchState.Expanded && _activeTab == ExpandedTab.ControlCenter)
            {
                _springH.Target = GetExpandedTargetHeight();
                EnsureRenderLoopActive();
            }
            return;
        }

        ControlTilesGrid.Visibility = Visibility.Collapsed;
        ControlSubPanelBorder.Visibility = Visibility.Visible;
        ControlCenterTabView.Height = 326;

        SubPanelAudioList.Visibility = panel == ControlSubPanel.AudioDevices ? Visibility.Visible : Visibility.Collapsed;
        SubPanelProjectModes.Visibility = panel == ControlSubPanel.ProjectModes ? Visibility.Visible : Visibility.Collapsed;
        SubPanelAccessibility.Visibility = panel == ControlSubPanel.AccessibilityTools ? Visibility.Visible : Visibility.Collapsed;
        SubPanelWifi.Visibility = panel == ControlSubPanel.WifiNetworks ? Visibility.Visible : Visibility.Collapsed;
        SubPanelBluetooth.Visibility = panel == ControlSubPanel.BluetoothDevices ? Visibility.Visible : Visibility.Collapsed;
        SubPanelVpn.Visibility = panel == ControlSubPanel.VpnConnections ? Visibility.Visible : Visibility.Collapsed;
        SubPanelHotspot.Visibility = panel == ControlSubPanel.HotspotPanel ? Visibility.Visible : Visibility.Collapsed;

        SubPanelTitleText.Text = panel switch
        {
            ControlSubPanel.AudioDevices => "Select Audio Output",
            ControlSubPanel.ProjectModes => "Project Display Mode",
            ControlSubPanel.AccessibilityTools => "Accessibility Tools",
            ControlSubPanel.WifiNetworks => "Wi-Fi Networks",
            ControlSubPanel.BluetoothDevices => "Bluetooth Devices",
            ControlSubPanel.VpnConnections => "VPN Connections",
            ControlSubPanel.HotspotPanel => "Mobile Hotspot",
            _ => ""
        };

        bool hasRefresh = panel is ControlSubPanel.WifiNetworks or ControlSubPanel.BluetoothDevices or ControlSubPanel.VpnConnections or ControlSubPanel.HotspotPanel;
        BtnSubPanelRefresh.Visibility = hasRefresh ? Visibility.Visible : Visibility.Collapsed;

        bool hasRadioAction = panel is ControlSubPanel.WifiNetworks or ControlSubPanel.BluetoothDevices;
        BtnSubPanelAction.Visibility = hasRadioAction ? Visibility.Visible : Visibility.Collapsed;

        if (panel == ControlSubPanel.AudioDevices)
        {
            AudioDevicesItemsControl.ItemsSource = _volumeService.GetOutputDevices();
        }
        else if (panel == ControlSubPanel.WifiNetworks)
        {
            _ = LoadWifiPanelAsync(triggerScan: true);
        }
        else if (panel == ControlSubPanel.BluetoothDevices)
        {
            _ = LoadBluetoothPanelAsync();
        }
        else if (panel == ControlSubPanel.VpnConnections)
        {
            _ = LoadVpnPanelAsync();
        }
        else if (panel == ControlSubPanel.HotspotPanel)
        {
            _hotspotPasswordVisible = false;
            LoadHotspotPanel();
        }

        if (_state == NotchState.Expanded && _activeTab == ExpandedTab.ControlCenter)
        {
            _springH.Target = GetExpandedTargetHeight();
            EnsureRenderLoopActive();
        }
    }

    private async void BtnSubPanelRefresh_Click(object sender, RoutedEventArgs e)
    {
        switch (_activeControlSubPanel)
        {
            case ControlSubPanel.WifiNetworks:
                await LoadWifiPanelAsync(triggerScan: true);
                break;
            case ControlSubPanel.BluetoothDevices:
                await LoadBluetoothPanelAsync();
                break;
            case ControlSubPanel.VpnConnections:
                await LoadVpnPanelAsync();
                break;
            case ControlSubPanel.HotspotPanel:
                await _quickSettingsService.RefreshAsync();
                LoadHotspotPanel();
                break;
        }
    }

    private async void BtnSubPanelAction_Click(object sender, RoutedEventArgs e)
    {
        if (_activeControlSubPanel == ControlSubPanel.WifiNetworks)
        {
            SubPanelStatusBadge.Text = "Updating...";
            await _quickSettingsService.ToggleWifiAsync();
            await LoadWifiPanelAsync(triggerScan: true);
        }
        else if (_activeControlSubPanel == ControlSubPanel.BluetoothDevices)
        {
            SubPanelStatusBadge.Text = "Updating...";
            await _quickSettingsService.ToggleBluetoothAsync();
            await LoadBluetoothPanelAsync();
        }
    }

    // --- Inline Wi-Fi Handlers ---

    private async Task LoadWifiPanelAsync(bool triggerScan)
    {
        await _quickSettingsService.RefreshAsync();
        BtnSubPanelAction.Content = _quickSettingsService.Current.WifiEnabled ? "Turn Off" : "Turn On";
        SubPanelStatusBadge.Text = triggerScan && _quickSettingsService.Current.WifiEnabled ? "Scanning..." : string.Empty;

        if (_quickSettingsService.Current.WifiEnabled && (WifiNetworksItemsControl.Items.Count == 0))
        {
            WifiEmptyText.Text = "Scanning for Wi-Fi networks...";
            WifiEmptyText.Visibility = Visibility.Visible;
        }

        var (networks, note) = await _quickSettingsService.GetWifiNetworksAsync(triggerScan);
        if (_activeControlSubPanel != ControlSubPanel.WifiNetworks) return;

        WifiNetworksItemsControl.ItemsSource = networks;
        WifiEmptyText.Text = note;
        WifiEmptyText.Visibility = networks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SubPanelStatusBadge.Text = _quickSettingsService.Current.WifiEnabled
            ? (networks.Count > 0 ? $"{networks.Count} found" : string.Empty)
            : "Off";
    }

    private async void WifiNetworkItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WifiNetworkItem net) return;

        if (net.IsConnected)
        {
            SubPanelStatusBadge.Text = "Disconnecting...";
            await _quickSettingsService.DisconnectWifiAsync();
            await LoadWifiPanelAsync(triggerScan: false);
            return;
        }

        // Unsaved secured network -> prompt inline password right inside the notch
        if (net.IsSecured && !net.IsSavedProfile)
        {
            _pendingPasswordNetwork = net;
            WifiPasswordSsidText.Text = net.Ssid;
            WifiPasswordBox.Clear();
            WifiPasswordPrompt.Visibility = Visibility.Visible;
            SetKeyboardInputAllowed(true);
            WifiPasswordBox.Focus();
            return;
        }

        SubPanelStatusBadge.Text = "Connecting...";
        var (_, msg) = await _quickSettingsService.ConnectWifiAsync(net);
        SubPanelStatusBadge.Text = msg;
        await LoadWifiPanelAsync(triggerScan: false);
    }

    private async void BtnWifiPasswordSubmit_Click(object sender, RoutedEventArgs e)
    {
        await SubmitPendingWifiPasswordAsync();
    }

    private async void WifiPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SubmitPendingWifiPasswordAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideWifiPasswordPrompt();
        }
    }

    private void BtnWifiPasswordCancel_Click(object sender, RoutedEventArgs e) => HideWifiPasswordPrompt();

    private async Task SubmitPendingWifiPasswordAsync()
    {
        if (_pendingPasswordNetwork is null) return;
        var target = _pendingPasswordNetwork;
        string pwd = WifiPasswordBox.Password;
        if (string.IsNullOrEmpty(pwd)) return;

        HideWifiPasswordPrompt();
        SubPanelStatusBadge.Text = "Connecting...";
        var (_, msg) = await _quickSettingsService.ConnectWifiAsync(target, pwd);
        SubPanelStatusBadge.Text = msg;
        await LoadWifiPanelAsync(triggerScan: false);
    }

    // --- Inline Bluetooth Handlers ---

    private async Task LoadBluetoothPanelAsync()
    {
        await _quickSettingsService.RefreshAsync();
        BtnSubPanelAction.Content = _quickSettingsService.Current.BluetoothEnabled ? "Turn Off" : "Turn On";
        SubPanelStatusBadge.Text = "Loading...";

        var (devices, note) = await _quickSettingsService.GetBluetoothDevicesAsync();
        if (_activeControlSubPanel != ControlSubPanel.BluetoothDevices) return;

        BluetoothDevicesItemsControl.ItemsSource = devices;
        BluetoothEmptyText.Text = note;
        BluetoothEmptyText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SubPanelStatusBadge.Text = _quickSettingsService.Current.BluetoothEnabled
            ? $"{devices.Count(d => d.IsConnected)} connected"
            : "Off";
    }

    private async void BluetoothDeviceItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BluetoothDeviceItem dev) return;
        SubPanelStatusBadge.Text = dev.IsConnected ? "Disconnecting..." : "Connecting...";
        var (_, msg) = await _quickSettingsService.ToggleBluetoothDeviceAsync(dev);
        await LoadBluetoothPanelAsync();
        SubPanelStatusBadge.Text = msg;
    }

    // --- Inline VPN Handlers ---

    private async Task LoadVpnPanelAsync()
    {
        SubPanelStatusBadge.Text = "Checking...";
        await _quickSettingsService.RefreshAsync();

        var (vpns, note) = await _quickSettingsService.GetVpnConnectionsAsync();
        if (_activeControlSubPanel != ControlSubPanel.VpnConnections) return;

        VpnItemsControl.ItemsSource = vpns;
        VpnEmptyText.Text = note;
        VpnEmptyText.Visibility = vpns.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SubPanelStatusBadge.Text = vpns.Any(v => v.IsConnected) ? "Connected" : $"{vpns.Count} profiles";
    }

    private async void VpnItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not VpnConnectionItem vpn) return;
        SubPanelStatusBadge.Text = vpn.IsConnected ? "Disconnecting..." : "Connecting...";
        var (_, msg) = await _quickSettingsService.ToggleVpnConnectionAsync(vpn);
        await LoadVpnPanelAsync();
        SubPanelStatusBadge.Text = msg;
    }

    // --- Inline Mobile Hotspot Handlers ---

    private void LoadHotspotPanel()
    {
        var details = _quickSettingsService.GetHotspotDetails();
        _hotspotRealPassword = details.Password;

        HotspotStateText.Text = $"Mobile Hotspot • {details.StateLabel}";
        HotspotClientsText.Text = string.IsNullOrWhiteSpace(details.StatusNote)
            ? $"{details.ClientCount} / {details.MaxClientCount} devices connected • {details.BandLabel}"
            : details.StatusNote;

        HotspotSsidText.Text = details.Ssid;
        HotspotPasswordText.Text = _hotspotPasswordVisible || _hotspotRealPassword == "—"
            ? _hotspotRealPassword
            : new string('•', Math.Clamp(_hotspotRealPassword.Length, 8, 14));
        BtnHotspotRevealPass.Content = _hotspotPasswordVisible ? "Hide" : "Show";

        BtnHotspotInlineToggle.IsEnabled = details.IsAvailable;
        BtnHotspotInlineToggle.Content = details.IsEnabled ? "Turn Off" : "Turn On";
        BtnHotspotInlineToggle.Background = details.IsEnabled
            ? new SolidColorBrush(Color.FromArgb(46, 251, 113, 133))
            : (Brush)FindResource("AccentBrush");
        BtnHotspotInlineToggle.Foreground = details.IsEnabled
            ? new SolidColorBrush(Color.FromRgb(255, 142, 161))
            : Brushes.White;

        SubPanelStatusBadge.Text = details.IsEnabled ? "Active" : "Off";
    }

    private async void BtnHotspotInlineToggle_Click(object sender, RoutedEventArgs e)
    {
        BtnHotspotInlineToggle.IsEnabled = false;
        SubPanelStatusBadge.Text = "Updating...";
        var (_, msg) = await _quickSettingsService.ToggleHotspotInlineAsync();
        LoadHotspotPanel();
        SubPanelStatusBadge.Text = msg;
    }

    private void BtnHotspotRevealPass_Click(object sender, RoutedEventArgs e)
    {
        _hotspotPasswordVisible = !_hotspotPasswordVisible;
        LoadHotspotPanel();
    }

    private void BtnHotspotCopyPass_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_hotspotRealPassword) || _hotspotRealPassword == "—") return;
        try
        {
            Clipboard.SetText(_hotspotRealPassword);
            SubPanelStatusBadge.Text = "Password copied!";
        }
        catch { }
    }

    private void AudioDeviceItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string deviceId)
        {
            _volumeService.SwitchOutputDevice(deviceId);
            AudioDevicesItemsControl.ItemsSource = _volumeService.GetOutputDevices();
            SyncVolumeSlider(_volumeService.CurrentVolume, _volumeService.IsMuted);
            ControlFooterInfoText.Text = $"Output: {_volumeService.ActiveDeviceName}";
        }
    }

    private void BtnOpenSoundMixer_Click(object sender, RoutedEventArgs e) => _quickSettingsService.OpenSoundMixer();

    private void BtnProjectMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string arg)
        {
            _quickSettingsService.ApplyProjectMode(arg);
            OpenControlSubPanel(ControlSubPanel.None);
        }
    }

    private void BtnAccessTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string exe)
            _quickSettingsService.LaunchAccessibilityTool(exe);
    }

    private void BtnAccessSettings_Click(object sender, RoutedEventArgs e) => _quickSettingsService.OpenAccessibilitySettings();
    private async void BtnRefreshControl_Click(object sender, RoutedEventArgs e) => await _quickSettingsService.RefreshAsync();
    private void BtnOpenWinSettings_Click(object sender, RoutedEventArgs e) => _quickSettingsService.OpenWindowsSettings();

    // Volume & Brightness Sliders
    private void SyncVolumeSlider(float volume, bool muted)
    {
        _isUpdatingSliders = true;
        int pct = (int)Math.Round(volume * 100);
        VolumeSlider.Value = muted ? 0 : pct;
        VolumePercentText.Text = muted ? "Mute" : $"{pct}%";
        ControlVolumeIcon.Data = Geometry.Parse(muted || pct == 0 ? MuteIconData : VolumeIconData);
        ControlVolumeIcon.Fill = muted ? new SolidColorBrush(Color.FromRgb(251, 113, 133)) : new SolidColorBrush(Color.FromArgb(230, 255, 255, 255));
        _isUpdatingSliders = false;
    }

    private void SyncBrightnessSlider(int percent)
    {
        _isUpdatingSliders = true;
        BrightnessSlider.Value = Math.Clamp(percent, 15, 100);
        BrightnessPercentText.Text = $"{percent}%";
        _isUpdatingSliders = false;
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingSliders || !IsLoaded) return;
        int pct = (int)Math.Round(e.NewValue);
        VolumePercentText.Text = $"{pct}%";
        _volumeService.SetVolume(pct / 100f);
    }

    private void BtnMuteToggle_Click(object sender, RoutedEventArgs e)
    {
        _volumeService.ToggleMute();
        SyncVolumeSlider(_volumeService.CurrentVolume, _volumeService.IsMuted);
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingSliders || !IsLoaded) return;
        int pct = (int)Math.Round(e.NewValue);
        BrightnessPercentText.Text = $"{pct}%";
        _brightnessService.SetBrightness(pct, _hwnd);
    }

    // =========================================================================
    // Windows Notifications (Banner + Center)
    // =========================================================================

    private void OnIncomingNotification(NotificationItem item)
    {
        RefreshNotificationUi();

        if (_gamingModeEnabled || !_settingsService.Current.ShowNotificationBanners || _state == NotchState.Expanded)
            return;

        BannerAppNameText.Text = item.AppName;
        BannerTitleText.Text = item.Title;
        BannerBodyText.Text = string.IsNullOrWhiteSpace(item.Body) ? "New notification received" : item.Body;

        if (item.AppIcon is not null)
        {
            BannerAppIcon.Source = item.AppIcon;
            BannerIconFallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            BannerAppIcon.Source = null;
            BannerIconFallback.Visibility = Visibility.Visible;
        }

        TransitionTo(NotchState.NotificationBanner);
        _bannerDismissTimer.Stop();
        _bannerDismissTimer.Start();
    }

    private void NotificationBanner_Click(object sender, MouseButtonEventArgs e)
    {
        _bannerDismissTimer.Stop();
        SelectTab(ExpandedTab.Notifications);
        TransitionTo(NotchState.Expanded);
        e.Handled = true;
    }

    private void RefreshNotificationUi()
    {
        int count = _notificationService.Items.Count;

        NotifEmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TabNotifBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TabNotifCountText.Text = count > 9 ? "9+" : count.ToString();

        CompactUnreadBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CompactUnreadText.Text = count > 9 ? "9+" : count.ToString();

        if (_gamingModeEnabled) return;

        if (_state == NotchState.Closed && count > 0)
            TransitionTo(NotchState.Compact);
        else if (_state == NotchState.Compact && !ShouldShowCompact)
            TransitionTo(NotchState.Closed);
    }

    private void BtnDismissNotification_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NotificationItem item)
            _notificationService.Dismiss(item);
    }

    private void BtnClearNotifications_Click(object sender, RoutedEventArgs e) => _notificationService.ClearAll();

    private void BtnTestNotification_Click(object sender, RoutedEventArgs e)
    {
        // Briefly collapse so user can see the live Dynamic Island pop-in banner animation!
        TransitionTo(NotchState.Compact);
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            _notificationService.PushTestNotification();
        };
        delay.Start();
    }

    // =========================================================================
    // Media, HUDs, Power & System Tick
    // =========================================================================

    private void ApplyMediaInfo(MediaInfo info)
    {
        TrackTitleText.Text = info.Title;
        TrackArtistText.Text = info.Artist;
        TrackSourceText.Text = info.SourceApp;
        PlayPauseIcon.Data = Geometry.Parse(info.IsPlaying ? PauseIconData : PlayIconData);

        if (info.Thumbnail is not null)
        {
            ExpandedAlbumImage.Source = info.Thumbnail;
            CompactAlbumImage.Source = info.Thumbnail;
            ExpandedMusicFallback.Visibility = Visibility.Collapsed;
            CompactMusicFallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            ExpandedAlbumImage.Source = null;
            CompactAlbumImage.Source = null;
            ExpandedMusicFallback.Visibility = Visibility.Visible;
            CompactMusicFallback.Visibility = Visibility.Visible;
        }

        Color effectiveAccent = info.Thumbnail is not null ? info.AccentColor : _accentPrimary;
        var accentBrush = new SolidColorBrush(effectiveAccent);
        var glowBrush = new SolidColorBrush(Color.FromArgb(95, effectiveAccent.R, effectiveAccent.G, effectiveAccent.B));
        AlbumGlow.Background = glowBrush;
        MediaProgressBar.Background = accentBrush;
        foreach (var bar in _vizBars) bar.Background = accentBrush;

        UpdateLiveMediaTimeline();

        if (!_gamingModeEnabled && IsAnyMediaPlaying && _settingsService.Current.ShowAudioVisualizer)
            _visualizerService.Start();
        else
            _visualizerService.Stop();

        CompactVisualizerPanel.Visibility = IsAnyMediaPlaying && _settingsService.Current.ShowAudioVisualizer
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateCompactLeftIcon();

        if (_state == NotchState.Closed && IsAnyMediaPlaying)
            TransitionTo(NotchState.Compact);
        else if (_state == NotchState.Compact && !ShouldShowCompact)
            TransitionTo(NotchState.Closed);
        else if (_state == NotchState.Compact)
            EnsureRenderLoopActive();
    }

    private void UpdateCompactLeftIcon()
    {
        bool showTimerOnly = _focusRunning && !IsAnyMediaPlaying;
        if (showTimerOnly)
        {
            CompactAlbumImage.Visibility = Visibility.Collapsed;
            CompactMusicFallback.Visibility = Visibility.Collapsed;
            CompactTimerIcon.Visibility = Visibility.Visible;
        }
        else
        {
            CompactTimerIcon.Visibility = Visibility.Collapsed;
            bool hasThumb = ActiveMediaInfo.Thumbnail is not null;
            CompactAlbumImage.Visibility = hasThumb ? Visibility.Visible : Visibility.Collapsed;
            CompactMusicFallback.Visibility = hasThumb ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void UpdateLiveMediaTimeline()
    {
        var (pos, dur) = _useLocalPlayer
            ? _localPlayer.GetLiveTimeline()
            : _mediaService.GetLiveTimeline();

        TrackElapsedText.Text = FormatTime(pos);
        TrackDurationText.Text = FormatTime(dur);

        double trackWidth = MediaProgressTrack.ActualWidth > 10 ? MediaProgressTrack.ActualWidth : 244.0;
        if (dur.TotalSeconds > 0.1)
        {
            double ratio = Math.Clamp(pos.TotalSeconds / dur.TotalSeconds, 0, 1);
            MediaProgressBar.Width = ratio * trackWidth;
        }
        else
        {
            MediaProgressBar.Width = 0;
        }
    }

    private void UpdateMediaModeButtons()
    {
        HighlightTab(BtnModeLocal, _useLocalPlayer);
        HighlightTab(BtnModeSystem, !_useLocalPlayer);
    }

    private void BtnModeLocal_Click(object sender, RoutedEventArgs e)
    {
        _useLocalPlayer = true;
        UpdateMediaModeButtons();
        ApplyMediaInfo(_localPlayer.Current);
    }

    private void BtnModeSystem_Click(object sender, RoutedEventArgs e)
    {
        _useLocalPlayer = false;
        UpdateMediaModeButtons();
        _ = _mediaService.RefreshAsync();
        ApplyMediaInfo(_mediaService.Current);
    }

    private void BtnAddMusicFiles_Click(object sender, RoutedEventArgs e)
    {
        _isDialogOpen = true;
        _hoverCloseTimer.Stop();
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Audio Files",
                Multiselect = true,
                Filter = "Audio Files|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.wma;*.aiff|All Files|*.*"
            };

            if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
            {
                _useLocalPlayer = true;
                UpdateMediaModeButtons();
                _localPlayer.AddFiles(dlg.FileNames, autoPlayFirstAdded: true);
            }
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private void BtnAddMusicFolder_Click(object sender, RoutedEventArgs e)
    {
        _isDialogOpen = true;
        _hoverCloseTimer.Stop();
        try
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Select Music Folder"
            };

            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                _useLocalPlayer = true;
                UpdateMediaModeButtons();
                _localPlayer.AddFiles([dlg.FolderName], autoPlayFirstAdded: true);
            }
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private async void MediaProgressTrack_MouseDown(object sender, MouseButtonEventArgs e)
    {
        double trackWidth = MediaProgressTrack.ActualWidth;
        if (trackWidth <= 0) return;

        double clickX = e.GetPosition(MediaProgressTrack).X;
        double ratio = Math.Clamp(clickX / trackWidth, 0, 1);

        var (_, dur) = _useLocalPlayer
            ? _localPlayer.GetLiveTimeline()
            : _mediaService.GetLiveTimeline();

        if (dur.TotalSeconds <= 0.1) return;

        TimeSpan target = TimeSpan.FromSeconds(dur.TotalSeconds * ratio);
        if (_useLocalPlayer)
            _localPlayer.Seek(target);
        else
            await _mediaService.SeekAsync(target);

        UpdateLiveMediaTimeline();
        e.Handled = true;
    }

    private void ShowVolumeHud(float volume, bool muted)
    {
        if (_gamingModeEnabled || _state == NotchState.Expanded) return;

        int pct = (int)Math.Round(volume * 100);
        HudIconPath.Data = Geometry.Parse(muted || pct == 0 ? MuteIconData : VolumeIconData);
        HudIconPath.Fill = muted ? new SolidColorBrush(Color.FromRgb(251, 113, 133)) : Brushes.White;
        HudProgressFill.Background = muted
            ? new SolidColorBrush(Color.FromRgb(251, 113, 133))
            : new SolidColorBrush(_accentPrimary);
        HudProgressFill.Width = (muted ? 0 : volume) * 190.0;
        HudValueText.Text = muted ? "Mute" : $"{pct}%";

        TransitionTo(NotchState.TransientHud);
        _hudDismissTimer.Stop();
        _hudDismissTimer.Start();
    }

    private void ShowPowerHud(int percent, bool isCharging)
    {
        if (_gamingModeEnabled || _state == NotchState.Expanded) return;

        var color = isCharging ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36);
        HudIconPath.Data = Geometry.Parse(BoltIconData);
        HudIconPath.Fill = new SolidColorBrush(color);
        HudProgressFill.Background = new SolidColorBrush(color);
        HudProgressFill.Width = Math.Clamp(percent / 100.0, 0, 1) * 190.0;
        HudValueText.Text = isCharging ? $"{percent}% ⚡" : $"{percent}%";

        TransitionTo(NotchState.TransientHud);
        _hudDismissTimer.Stop();
        _hudDismissTimer.Start();
    }

    private void UpdatePowerBadge()
    {
        if (!_powerService.HasBattery)
        {
            BatteryBolt.Visibility = Visibility.Collapsed;
            BatteryStatusText.Text = "AC";
            return;
        }
        BatteryBolt.Visibility = _powerService.IsCharging ? Visibility.Visible : Visibility.Collapsed;
        BatteryStatusText.Text = $"{_powerService.BatteryPercent}%";
    }

    private void OnSystemTick(object? sender, EventArgs e)
    {
        UpdateClock();

        if (_gamingModeEnabled)
        {
            if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
            return;
        }

        if (_settingsService.Current.AutoHideInFullscreen)
        {
            bool fullscreen = Win32Interop.IsFullscreenAppActive();
            if (fullscreen && _state != NotchState.Expanded)
            {
                if (Visibility == Visibility.Visible)
                {
                    Visibility = Visibility.Hidden;
                    _backdropTimer.Stop();
                }
            }
            else if (!fullscreen && Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
                UpdateBackdropCaptureState();
            }
        }
        else if (Visibility != Visibility.Visible)
        {
            Visibility = Visibility.Visible;
        }
    }

    private void UpdateClock() => ClockText.Text = DateTime.Now.ToString("HH:mm");

    // =========================================================================
    // Mouse & Drag-and-Drop
    // =========================================================================

    private void NotchRoot_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_gamingModeEnabled) return;
        _hoverCloseTimer.Stop();
        if (_state == NotchState.NotificationBanner)
        {
            _bannerDismissTimer.Stop();
            return;
        }

        if (_settingsService.Current.OpenOnHover && _state != NotchState.Expanded)
        {
            _hoverOpenTimer.Stop();
            _hoverOpenTimer.Start();
        }
    }

    private void NotchRoot_MouseMove(object sender, MouseEventArgs e)
    {
        if (_gamingModeEnabled || !_settingsService.Current.UseLiquidGlass) return;

        double w = Math.Max(60, _springW.Value);
        double h = Math.Max(20, _springH.Value);
        Point pos = e.GetPosition(NotchPath);

        _cursorNormX = Math.Clamp(pos.X / w, 0.04, 0.96);
        _cursorNormY = Math.Clamp(pos.Y / h, 0.04, 0.96);

        double now = _clock.Elapsed.TotalSeconds;
        if (_backdropService.HasBackdrop && (now - _lastGlassRenderTime) >= 0.016)
        {
            RenderLiquidGlassOpticalPass();
        }
    }

    private void NotchRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverOpenTimer.Stop();
        if (_state == NotchState.NotificationBanner)
        {
            _bannerDismissTimer.Start();
            return;
        }

        if (_state == NotchState.Expanded && !_isReorderingApp)
        {
            _hoverCloseTimer.Stop();
            _hoverCloseTimer.Start();
        }
    }

    private void NotchRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_gamingModeEnabled) return;
        if (_state != NotchState.Expanded)
        {
            _hoverOpenTimer.Stop();
            TransitionTo(NotchState.Expanded);
        }
    }

    private void NotchRoot_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_state == NotchState.Expanded && (_activeTab == ExpandedTab.Notifications || _activeTab == ExpandedTab.ControlCenter || _activeTab == ExpandedTab.Apps))
            return;

        float delta = e.Delta > 0 ? 0.04f : -0.04f;
        _volumeService.StepVolume(delta);
        e.Handled = true;
    }

    private void NotchRoot_PreviewDragEnter(object sender, DragEventArgs e)
    {
        if (_gamingModeEnabled) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        if (e.Data.GetDataPresent(AppReorderDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            return;
        }
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            bool allAudio = e.Data.GetData(DataFormats.FileDrop) is string[] files
                && files.Length > 0
                && files.All(LocalPlayerService.IsSupportedAudioFile);

            bool allApps = e.Data.GetData(DataFormats.FileDrop) is string[] dropFiles
                && dropFiles.Length > 0
                && dropFiles.All(AppLauncherService.IsLaunchableFile);

            if (allApps && _activeTab == ExpandedTab.Apps)
                SelectTab(ExpandedTab.Apps);
            else if (allAudio && _activeTab != ExpandedTab.Shelf)
                SelectTab(ExpandedTab.Media);
            else
                SelectTab(ExpandedTab.Shelf);

            TransitionTo(NotchState.Expanded);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void NotchRoot_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(AppReorderDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            return;
        }
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void NotchRoot_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(AppReorderDragFormat))
        {
            _appLauncherService.SaveOrder();
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            bool allAudio = files.All(LocalPlayerService.IsSupportedAudioFile);
            bool allApps = files.All(AppLauncherService.IsLaunchableFile);

            if (allApps && _activeTab == ExpandedTab.Apps)
            {
                _appLauncherService.AddPaths(files);
                CloseAppPicker(updateHeight: true);
            }
            else if (allAudio && _activeTab == ExpandedTab.Media)
            {
                _useLocalPlayer = true;
                UpdateMediaModeButtons();
                _localPlayer.AddFiles(files, autoPlayFirstAdded: true);
            }
            else
            {
                _shelfService.AddPaths(files);
                SelectTab(ExpandedTab.Shelf);
            }
        }
        e.Handled = true;
    }

    // =========================================================================
    // Tabs & Media Transport
    // =========================================================================

    private void SelectTab(ExpandedTab tab)
    {
        _activeTab = tab;

        if (tab != ExpandedTab.Apps)
            CloseAppPicker(updateHeight: false);

        MediaTabView.Visibility = tab == ExpandedTab.Media ? Visibility.Visible : Visibility.Collapsed;
        ControlCenterTabView.Visibility = tab == ExpandedTab.ControlCenter ? Visibility.Visible : Visibility.Collapsed;
        AppsTabView.Visibility = tab == ExpandedTab.Apps ? Visibility.Visible : Visibility.Collapsed;
        NotificationsTabView.Visibility = tab == ExpandedTab.Notifications ? Visibility.Visible : Visibility.Collapsed;
        ShelfTabView.Visibility = tab == ExpandedTab.Shelf ? Visibility.Visible : Visibility.Collapsed;
        TimerTabView.Visibility = tab == ExpandedTab.Timer ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabView.Visibility = tab == ExpandedTab.Settings ? Visibility.Visible : Visibility.Collapsed;

        HighlightTab(TabBtnMedia, tab == ExpandedTab.Media);
        HighlightTab(TabBtnControl, tab == ExpandedTab.ControlCenter);
        HighlightTab(TabBtnApps, tab == ExpandedTab.Apps);
        HighlightTab(TabBtnNotif, tab == ExpandedTab.Notifications);
        HighlightTab(TabBtnShelf, tab == ExpandedTab.Shelf);
        HighlightTab(TabBtnTimer, tab == ExpandedTab.Timer);
        HighlightTab(TabBtnSettings, tab == ExpandedTab.Settings);

        if (tab == ExpandedTab.ControlCenter)
        {
            OpenControlSubPanel(ControlSubPanel.None);
            _ = _quickSettingsService.RefreshAsync();
        }
        else if (tab == ExpandedTab.Notifications)
        {
            _ = _notificationService.SyncNotificationsAsync();
        }

        // Morph notch height smoothly when switching between compact and tall tabs
        if (_state == NotchState.Expanded)
        {
            _springH.Target = GetExpandedTargetHeight();
            EnsureRenderLoopActive();
        }
    }

    private void HighlightTab(Button btn, bool active)
    {
        btn.Background = active ? new SolidColorBrush(Color.FromArgb(56, _accentPrimary.R, _accentPrimary.G, _accentPrimary.B)) : Brushes.Transparent;
        btn.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromArgb(155, 255, 255, 255));
    }

    private void TabBtnMedia_Click(object sender, RoutedEventArgs e) => SelectTab(ExpandedTab.Media);
    private void TabBtnControl_Click(object sender, RoutedEventArgs e) => SelectTab(ExpandedTab.ControlCenter);
    private void TabBtnApps_Click(object sender, RoutedEventArgs e) => SelectTab(ExpandedTab.Apps);
    private void TabBtnNotif_Click(object sender, RoutedEventArgs e) => SelectTab(ExpandedTab.Notifications);
    private void TabBtnShelf_Click(object sender, RoutedEventArgs e) => SelectTab(ExpandedTab.Shelf);
    private void TabBtnTimer_Click(object sender, RoutedEventArgs e) => SelectTab(ExpandedTab.Timer);
    private void TabBtnSettings_Click(object sender, RoutedEventArgs e) => SelectTab(ExpandedTab.Settings);
    private void QuickDropZone_Click(object sender, MouseButtonEventArgs e) => SelectTab(ExpandedTab.Shelf);

    private async void BtnPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_useLocalPlayer) _localPlayer.PreviousTrack();
        else await _mediaService.PreviousTrackAsync();
    }

    private async void BtnPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_useLocalPlayer)
        {
            if (!_localPlayer.HasTracks)
            {
                BtnAddMusicFiles_Click(sender, e);
                return;
            }
            _localPlayer.TogglePlayPause();
        }
        else
        {
            await _mediaService.TogglePlayPauseAsync();
        }
    }

    private async void BtnNext_Click(object sender, RoutedEventArgs e)
    {
        if (_useLocalPlayer) _localPlayer.NextTrack();
        else await _mediaService.NextTrackAsync();
    }

    // =========================================================================
    // App Launcher (Quick Shortcuts + Inline Installed Apps Picker)
    // =========================================================================

    private void RefreshAppsUi()
    {
        int count = _appLauncherService.PinnedApps.Count;
        AppsEmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnClearApps.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AppsFooterHintText.Text = count == 0
            ? "Add apps for 1-click launch"
            : $"{count} {(count == 1 ? "app" : "apps")} • Drag to reorder • Right-click to remove";
    }

    private void PinnedAppTile_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _appDragStartPoint = e.GetPosition(null);
        _appDragCandidate = (sender as FrameworkElement)?.DataContext as AppShortcutItem;
    }

    private void PinnedAppTile_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _appDragCandidate = null;
    }

    private void PinnedAppTile_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _appDragCandidate is null || _isReorderingApp)
            return;

        Point current = e.GetPosition(null);
        double minX = Math.Max(6.0, SystemParameters.MinimumHorizontalDragDistance);
        double minY = Math.Max(6.0, SystemParameters.MinimumVerticalDragDistance);

        if (Math.Abs(current.X - _appDragStartPoint.X) < minX &&
            Math.Abs(current.Y - _appDragStartPoint.Y) < minY)
            return;

        var dragged = _appDragCandidate;
        _appDragCandidate = null;
        _isReorderingApp = true;
        _hoverCloseTimer.Stop();

        var visual = sender as UIElement;
        if (visual is not null) visual.Opacity = 0.45;

        try
        {
            var data = new DataObject(AppReorderDragFormat, dragged);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
        finally
        {
            if (visual is not null) visual.Opacity = 1.0;
            _isReorderingApp = false;
            _lastAppDragEndTime = _clock.Elapsed.TotalSeconds;
            _appLauncherService.SaveOrder();
        }
    }

    private void PinnedAppTile_DragEnter(object sender, DragEventArgs e) => HandleAppTileDragHover(sender, e);
    private void PinnedAppTile_DragOver(object sender, DragEventArgs e) => HandleAppTileDragHover(sender, e);

    private void HandleAppTileDragHover(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(AppReorderDragFormat))
            return;

        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        if (e.Data.GetData(AppReorderDragFormat) is not AppShortcutItem dragged)
            return;
        if ((sender as FrameworkElement)?.DataContext is not AppShortcutItem target)
            return;
        if (ReferenceEquals(dragged, target))
            return;

        double now = _clock.Elapsed.TotalSeconds;
        if ((now - _lastAppReorderSwapTime) < 0.14)
            return;

        _lastAppReorderSwapTime = now;
        _appLauncherService.MoveApp(dragged, target, save: false);
    }

    private void PinnedAppTile_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(AppReorderDragFormat))
            return;

        if (e.Data.GetData(AppReorderDragFormat) is AppShortcutItem dragged &&
            (sender as FrameworkElement)?.DataContext is AppShortcutItem target &&
            !ReferenceEquals(dragged, target))
        {
            _appLauncherService.MoveApp(dragged, target, save: false);
        }

        _appLauncherService.SaveOrder();
        e.Handled = true;
    }

    private void PinnedAppsArea_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(AppReorderDragFormat))
            return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void PinnedAppsArea_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(AppReorderDragFormat))
            return;
        _appLauncherService.SaveOrder();
        e.Handled = true;
    }

    private void PinnedAppTile_Click(object sender, RoutedEventArgs e)
    {
        // Ignore click fired right after completing a drag-to-reorder gesture
        if (_isReorderingApp || (_clock.Elapsed.TotalSeconds - _lastAppDragEndTime) < 0.25)
            return;

        if ((sender as FrameworkElement)?.DataContext is not AppShortcutItem item)
            return;

        if (_appLauncherService.Launch(item))
        {
            // Collapse notch smoothly so user jumps directly into the launched app
            TransitionToIdleState();
        }
    }

    private void PinnedAppTile_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AppShortcutItem item)
        {
            _appLauncherService.Remove(item);
            e.Handled = true;
        }
    }

    private async void BtnOpenAppPicker_Click(object sender, RoutedEventArgs e)
    {
        _isAppPickerOpen = true;
        AppsTabView.Height = 280;
        AppsGridView.Visibility = Visibility.Collapsed;
        AppsPickerView.Visibility = Visibility.Visible;
        AppSearchBox.Text = string.Empty;
        AppSearchPlaceholder.Visibility = Visibility.Visible;
        AppPickerEmptyText.Text = "Scanning installed apps...";
        AppPickerEmptyText.Visibility = Visibility.Visible;
        AppPickerStatusText.Text = "Scanning...";

        if (_state == NotchState.Expanded && _activeTab == ExpandedTab.Apps)
        {
            _springH.Target = GetExpandedTargetHeight();
            EnsureRenderLoopActive();
        }

        SetKeyboardInputAllowed(true);
        AppSearchBox.Focus();

        _allInstalledApps = await _appLauncherService.DiscoverInstalledAppsAsync();
        if (!_isAppPickerOpen) return;

        ApplyAppPickerFilter();
    }

    private void BtnCloseAppPicker_Click(object sender, RoutedEventArgs e)
    {
        CloseAppPicker(updateHeight: true);
    }

    private void CloseAppPicker(bool updateHeight)
    {
        if (!_isAppPickerOpen) return;
        _isAppPickerOpen = false;
        AppsPickerView.Visibility = Visibility.Collapsed;
        AppsGridView.Visibility = Visibility.Visible;
        AppsTabView.Height = 202;

        if (_isInlineInputActive && _pendingPasswordNetwork is null)
            SetKeyboardInputAllowed(false);

        if (updateHeight && _state == NotchState.Expanded && _activeTab == ExpandedTab.Apps)
        {
            _springH.Target = GetExpandedTargetHeight();
            EnsureRenderLoopActive();
        }
    }

    private void AppSearchBox_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isInlineInputActive)
            SetKeyboardInputAllowed(true);
    }

    private void AppSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        AppSearchPlaceholder.Visibility = string.IsNullOrEmpty(AppSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyAppPickerFilter();
    }

    private void ApplyAppPickerFilter()
    {
        string query = AppSearchBox.Text?.Trim() ?? string.Empty;

        var filtered = string.IsNullOrEmpty(query)
            ? _allInstalledApps
            : _allInstalledApps
                .Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        // Sync pinned state badges accurately
        foreach (var item in filtered)
            item.IsPinned = _appLauncherService.IsPinned(item.ExecutablePath);

        InstalledAppsItemsControl.ItemsSource = null;
        InstalledAppsItemsControl.ItemsSource = filtered;

        AppPickerEmptyText.Text = string.IsNullOrEmpty(query)
            ? "No Start Menu shortcuts found. Click Browse .exe to add any app."
            : $"No apps matching \"{query}\".";
        AppPickerEmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppPickerStatusText.Text = $"{filtered.Count} apps";
    }

    private void InstalledAppItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AppShortcutItem item)
            return;

        if (_appLauncherService.IsPinned(item.ExecutablePath))
        {
            _appLauncherService.RemoveByPath(item.ExecutablePath);
            item.IsPinned = false;
        }
        else
        {
            _appLauncherService.AddApp(item.ExecutablePath, item.Name);
            item.IsPinned = true;
        }

        ApplyAppPickerFilter();
    }

    private void BtnBrowseAppExe_Click(object sender, RoutedEventArgs e)
    {
        _isDialogOpen = true;
        _hoverCloseTimer.Stop();
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Application or Shortcut",
                Multiselect = true,
                DereferenceLinks = false,
                Filter = "Applications & Shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd|All Files|*.*"
            };

            if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
            {
                _appLauncherService.AddPaths(dlg.FileNames);
                if (_isAppPickerOpen)
                    CloseAppPicker(updateHeight: true);
            }
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private void BtnClearApps_Click(object sender, RoutedEventArgs e) => _appLauncherService.Clear();

    // =========================================================================
    // File Shelf
    // =========================================================================

    private void RefreshShelfUi()
    {
        int count = _shelfService.Items.Count;
        ShelfEmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QuickShelfCountText.Text = count == 0 ? "Drop files here" : (count == 1 ? "1 file ready" : $"{count} files ready");
    }

    private void ShelfItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _dragCandidate = (sender as FrameworkElement)?.DataContext as ShelfItem;

        if (e.ClickCount == 2 && _dragCandidate is not null)
        {
            try { Process.Start(new ProcessStartInfo(_dragCandidate.FullPath) { UseShellExecute = true }); } catch { }
        }
    }

    private void ShelfItem_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null) return;

        Point current = e.GetPosition(null);
        if (Math.Abs(current.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(current.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var data = new DataObject(DataFormats.FileDrop, new[] { _dragCandidate.FullPath });
            _dragCandidate = null;
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
    }

    private void ShelfItem_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ShelfItem item)
            _shelfService.Remove(item);
    }

    private void BtnDragAll_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_shelfService.Items.Count == 0) return;
        var data = new DataObject(DataFormats.FileDrop, _shelfService.Items.Select(i => i.FullPath).ToArray());
        DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    private void BtnClearShelf_Click(object sender, RoutedEventArgs e) => _shelfService.Clear();

    // =========================================================================
    // Focus Timer (Wall-Clock Precision + Smooth Green -> Yellow -> Red Color Animation)
    // =========================================================================

    private void BtnTimerPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int minutes))
        {
            _focusPreset = TimeSpan.FromMinutes(minutes);
            _focusRemaining = _focusPreset;
            if (_focusRunning)
                _focusEndUtc = DateTime.UtcNow.Add(_focusRemaining);
            SnapTimerColorForRatio(1.0);
            UpdateTimerTexts();
        }
    }

    private void BtnTimerToggle_Click(object sender, RoutedEventArgs e)
    {
        _focusRunning = !_focusRunning;
        if (_focusRunning)
        {
            if (_focusRemaining <= TimeSpan.Zero)
            {
                _focusRemaining = _focusPreset;
                SnapTimerColorForRatio(1.0);
            }
            _focusEndUtc = DateTime.UtcNow.Add(_focusRemaining);
            _focusTimer.Start();
            BtnTimerToggle.Content = "Pause";
        }
        else
        {
            _focusTimer.Stop();
            TimeSpan left = _focusEndUtc - DateTime.UtcNow;
            _focusRemaining = left > TimeSpan.Zero ? left : TimeSpan.Zero;
            BtnTimerToggle.Content = "Start Timer";
        }

        UpdateTimerTexts();
        UpdateCompactLeftIcon();
    }

    private void BtnTimerReset_Click(object sender, RoutedEventArgs e)
    {
        _focusRunning = false;
        _focusTimer.Stop();
        _focusRemaining = _focusPreset;
        BtnTimerToggle.Content = "Start Timer";
        SnapTimerColorForRatio(1.0);
        UpdateTimerTexts();
        UpdateCompactLeftIcon();
    }

    private void OnFocusTimerTick(object? sender, EventArgs e)
    {
        if (!_focusRunning) return;

        TimeSpan remaining = _focusEndUtc - DateTime.UtcNow;
        if (remaining > TimeSpan.Zero)
        {
            _focusRemaining = remaining;
            UpdateTimerTexts();
        }
        else
        {
            _focusRemaining = TimeSpan.Zero;
            _focusRunning = false;
            _focusTimer.Stop();
            BtnTimerToggle.Content = "Start Timer";
            UpdateTimerTexts();
            UpdateCompactLeftIcon();

            System.Media.SystemSounds.Exclamation.Play();

            var doneColor = Color.FromRgb(248, 113, 113);
            HudIconPath.Data = Geometry.Parse(BoltIconData);
            HudIconPath.Fill = new SolidColorBrush(doneColor);
            HudProgressFill.Background = new SolidColorBrush(doneColor);
            HudProgressFill.Width = 190.0;
            HudValueText.Text = "Done!";
            TransitionTo(NotchState.TransientHud);
            _hudDismissTimer.Stop();
            _hudDismissTimer.Start();
        }
    }

    private static (Color Start, Color End) GetTargetTimerColors(double ratio)
    {
        // 100% -> 30%: Vibrant Green
        if (ratio > 0.30)
            return (Color.FromRgb(16, 185, 129), Color.FromRgb(74, 222, 128));

        // 30% -> 10%: Warm Yellow / Amber
        if (ratio > 0.10)
            return (Color.FromRgb(245, 158, 11), Color.FromRgb(250, 204, 21));

        // 10% -> 0%: Critical Red
        return (Color.FromRgb(220, 38, 38), Color.FromRgb(248, 113, 113));
    }

    private void SnapTimerColorForRatio(double ratio)
    {
        var (c1, c2) = GetTargetTimerColors(ratio);
        _timerCurR1 = c1.R; _timerCurG1 = c1.G; _timerCurB1 = c1.B;
        _timerCurR2 = c2.R; _timerCurG2 = c2.G; _timerCurB2 = c2.B;
        _timerPulsePhase = 0;
    }

    private void UpdateTimerTexts()
    {
        // Round up partial seconds while running so 00:01 displays cleanly until hitting 00:00
        int totalSecs = _focusRunning
            ? (int)Math.Ceiling(_focusRemaining.TotalSeconds)
            : (int)Math.Round(_focusRemaining.TotalSeconds);
        totalSecs = Math.Max(0, totalSecs);

        int mins = totalSecs / 60;
        int secs = totalSecs % 60;
        string formatted = $"{mins:00}:{secs:00}";

        ExpandedTimerDisplay.Text = formatted;
        CompactTimerText.Text = formatted;
        CompactTimerText.Visibility = _focusRunning ? Visibility.Visible : Visibility.Collapsed;
        TimerLiveDot.Visibility = _focusRunning ? Visibility.Visible : Visibility.Collapsed;

        double trackWidth = TimerProgressTrack.ActualWidth > 10 ? TimerProgressTrack.ActualWidth : 340.0;
        double ratio = _focusPreset.TotalSeconds > 0
            ? Math.Clamp(_focusRemaining.TotalSeconds / _focusPreset.TotalSeconds, 0, 1)
            : 0;
        TimerProgressBar.Width = ratio * trackWidth;

        // Smoothly animate timer color across 100%->30% (Green), 30%->10% (Yellow), 10%->0% (Red)
        var (targetStart, targetEnd) = GetTargetTimerColors(ratio);
        double lerp = _focusRunning ? 0.22 : 1.0;

        _timerCurR1 += (targetStart.R - _timerCurR1) * lerp;
        _timerCurG1 += (targetStart.G - _timerCurG1) * lerp;
        _timerCurB1 += (targetStart.B - _timerCurB1) * lerp;

        _timerCurR2 += (targetEnd.R - _timerCurR2) * lerp;
        _timerCurG2 += (targetEnd.G - _timerCurG2) * lerp;
        _timerCurB2 += (targetEnd.B - _timerCurB2) * lerp;

        var liveStart = Color.FromRgb((byte)Math.Clamp(_timerCurR1, 0, 255), (byte)Math.Clamp(_timerCurG1, 0, 255), (byte)Math.Clamp(_timerCurB1, 0, 255));
        var liveEnd = Color.FromRgb((byte)Math.Clamp(_timerCurR2, 0, 255), (byte)Math.Clamp(_timerCurG2, 0, 255), (byte)Math.Clamp(_timerCurB2, 0, 255));
        var liveBrush = new SolidColorBrush(liveEnd);

        TimerGradStart.Color = liveStart;
        TimerGradEnd.Color = liveEnd;
        TimerLiveDot.Fill = liveBrush;
        CompactTimerText.Foreground = liveBrush;
        CompactTimerIcon.Fill = liveBrush;

        if (_focusRunning)
        {
            ExpandedTimerDisplay.Foreground = liveBrush;

            // Subtle urgency breathing pulse during the final 10% red zone
            if (ratio <= 0.10)
            {
                _timerPulsePhase += 0.35;
                double pulse = 0.62 + 0.38 * Math.Sin(_timerPulsePhase);
                TimerLiveDot.Opacity = pulse;
                CompactTimerText.Opacity = 0.72 + 0.28 * Math.Sin(_timerPulsePhase);
            }
            else
            {
                TimerLiveDot.Opacity = 1.0;
                CompactTimerText.Opacity = 1.0;
            }
        }
        else
        {
            ExpandedTimerDisplay.Foreground = Brushes.White;
            TimerLiveDot.Opacity = 1.0;
            CompactTimerText.Opacity = 1.0;
        }
    }

    // =========================================================================
    // Settings & Exit
    // =========================================================================

    // =========================================================================
    // Gaming Mode (Complete Zero-Overhead Island Disable)
    // =========================================================================

    private void BtnGamingMode_Click(object sender, RoutedEventArgs e)
    {
        SetGamingMode(!_gamingModeEnabled);
    }

    private void ChkGamingMode_Click(object sender, RoutedEventArgs e)
    {
        SetGamingMode(ChkGamingMode.IsChecked == true);
    }

    private void SetGamingMode(bool enable)
    {
        if (_gamingModeEnabled == enable) return;
        _gamingModeEnabled = enable;

        ChkGamingMode.IsChecked = enable;
        _trayService.SetGamingModeState(enable);

        if (enable)
        {
            // Stop all interactive timers, audio capture, and render loop for 0% gaming overhead
            _hoverOpenTimer.Stop();
            _hoverCloseTimer.Stop();
            _hudDismissTimer.Stop();
            _bannerDismissTimer.Stop();
            _mediaTimelineTimer.Stop();
            _backdropTimer.Stop();
            _visualizerService.Stop();
            UnhookRenderLoop();

            _state = NotchState.Closed;
            ExpandedLayer.IsHitTestVisible = false;
            NotificationBannerLayer.IsHitTestVisible = false;
            IsHitTestVisible = false;
            Visibility = Visibility.Hidden;
        }
        else
        {
            IsHitTestVisible = true;
            Visibility = Visibility.Visible;
            _mediaTimelineTimer.Start();
            UpdateBackdropCaptureState();

            if (IsAnyMediaPlaying && _settingsService.Current.ShowAudioVisualizer)
                _visualizerService.Start();

            // Show brief confirmation HUD that Dynamic Island is active again
            HudIconPath.Data = Geometry.Parse(GamepadIconData);
            HudIconPath.Fill = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            HudProgressFill.Background = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            HudProgressFill.Width = 190.0;
            HudValueText.Text = "Active";
            TransitionTo(NotchState.TransientHud);
            _hudDismissTimer.Stop();
            _hudDismissTimer.Start();
        }
    }

    // =========================================================================
    // Appearance Theme Engine (Classic Obsidian vs Apple Liquid Glass)
    // =========================================================================

    private void BtnThemeClassic_Click(object sender, RoutedEventArgs e)
    {
        if (!_settingsService.Current.UseLiquidGlass) return;
        _settingsService.Current.UseLiquidGlass = false;
        _settingsService.Save();
        ApplyTheme(useLiquidGlass: false, instant: false);
    }

    private void BtnThemeLiquidGlass_Click(object sender, RoutedEventArgs e)
    {
        if (_settingsService.Current.UseLiquidGlass) return;
        _settingsService.Current.UseLiquidGlass = true;
        _settingsService.Save();
        ApplyTheme(useLiquidGlass: true, instant: false);
    }

    private void UpdateBackdropCaptureState()
    {
        bool shouldCapture = _settingsService.Current.UseLiquidGlass
            && !_gamingModeEnabled
            && Visibility == Visibility.Visible
            && !BackdropBlurService.IsReducedTransparencyEnabled();

        if (shouldCapture)
        {
            _ = RefreshDesktopSnapshotAsync();
            if (!_backdropTimer.IsEnabled)
                _backdropTimer.Start();
        }
        else
        {
            _backdropTimer.Stop();
        }
    }

    private async Task RefreshDesktopSnapshotAsync()
    {
        if (!_settingsService.Current.UseLiquidGlass || _gamingModeEnabled || Visibility != Visibility.Visible || _hwnd == IntPtr.Zero)
            return;

        if (BackdropBlurService.IsReducedTransparencyEnabled())
        {
            GlassBackdropHost.Opacity = 0;
            _backdropTimer.Stop();
            return;
        }

        bool ok = await _backdropService.CaptureCleanBackdropAsync(this, _hwnd);
        if (ok && _settingsService.Current.UseLiquidGlass && !_gamingModeEnabled)
        {
            RenderLiquidGlassOpticalPass();
            UpdateNotchVisuals();
        }
    }

    private void RenderLiquidGlassOpticalPass()
    {
        if (!_backdropService.HasBackdrop) return;

        _lastGlassRenderTime = _clock.Elapsed.TotalSeconds;
        double winW = WindowRootGrid.ActualWidth > 0 ? WindowRootGrid.ActualWidth : Width;
        double winH = WindowRootGrid.ActualHeight > 0 ? WindowRootGrid.ActualHeight : Height;

        var bmp = _backdropService.RenderLiquidGlassFrame(
            winW,
            winH,
            _springW.Value,
            _springH.Value,
            _springTopR.Value,
            _springBotR.Value,
            _cursorNormX,
            _cursorNormY,
            NotchRoot.IsMouseOver);

        if (bmp is not null && !ReferenceEquals(GlassBackdropImage.Source, bmp))
        {
            GlassBackdropImage.Source = bmp;
        }
    }

    private void ApplyTheme(bool useLiquidGlass, bool instant)
    {
        HighlightTab(BtnThemeClassic, !useLiquidGlass);
        HighlightTab(BtnThemeLiquidGlass, useLiquidGlass);

        bool reducedTransparency = BackdropBlurService.IsReducedTransparencyEnabled();

        ThemeDescText.Text = useLiquidGlass
            ? (reducedTransparency
                ? "Apple Liquid Glass (Reduced Transparency active)"
                : "Apple Liquid Glass • Optical refraction, RGB dispersion & Fresnel rim")
            : "Classic Obsidian matte dark surface";

        if (useLiquidGlass)
        {
            // Keep NotchPath crystal transparent (#01 alpha only for hit-testing) so the real optical glass shines purely!
            NotchPath.Fill = reducedTransparency
                ? new SolidColorBrush(Color.FromArgb(238, 22, 24, 32))
                : new SolidColorBrush(Color.FromArgb(2, 255, 255, 255));
            NotchPath.Stroke = Brushes.Transparent;
            NotchPath.StrokeThickness = 0;

            // Nested Apple Liquid Glass diagonal specular borders for inner cards & pills
            var nestedRim = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            nestedRim.GradientStops.Add(new GradientStop(Color.FromArgb(115, 255, 255, 255), 0.0));
            nestedRim.GradientStops.Add(new GradientStop(Color.FromArgb(28, 255, 255, 255), 0.45));
            nestedRim.GradientStops.Add(new GradientStop(Color.FromArgb(75, 255, 255, 255), 1.0));
            nestedRim.Freeze();

            var subtleRim = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            subtleRim.GradientStops.Add(new GradientStop(Color.FromArgb(90, 255, 255, 255), 0.0));
            subtleRim.GradientStops.Add(new GradientStop(Color.FromArgb(22, 255, 255, 255), 0.5));
            subtleRim.GradientStops.Add(new GradientStop(Color.FromArgb(62, 255, 255, 255), 1.0));
            subtleRim.Freeze();

            Application.Current.Resources["TileOffBrush"] = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
            Application.Current.Resources["TileOffBorderBrush"] = nestedRim;
            Application.Current.Resources["SurfacePanelBrush"] = new SolidColorBrush(Color.FromArgb(44, 10, 12, 18));
            Application.Current.Resources["SurfacePanelBorderBrush"] = subtleRim;
            Application.Current.Resources["TileShellBrush"] = new SolidColorBrush(Color.FromArgb(22, 14, 16, 26));
            Application.Current.Resources["TileShellBorderBrush"] = subtleRim;

            RebuildAccentTileBrush(useLiquidGlass: true);
        }
        else
        {
            // Classic Obsidian matte black
            NotchPath.Fill = new SolidColorBrush(Color.FromRgb(6, 6, 10));
            NotchPath.Stroke = new SolidColorBrush(Color.FromArgb(29, 255, 255, 255));
            NotchPath.StrokeThickness = 0.75;

            Application.Current.Resources["TileOffBrush"] = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
            Application.Current.Resources["TileOffBorderBrush"] = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
            Application.Current.Resources["SurfacePanelBrush"] = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            Application.Current.Resources["SurfacePanelBorderBrush"] = new SolidColorBrush(Color.FromArgb(32, 255, 255, 255));
            Application.Current.Resources["TileShellBrush"] = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            Application.Current.Resources["TileShellBorderBrush"] = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));

            RebuildAccentTileBrush(useLiquidGlass: false);
        }

        if (_state == NotchState.Expanded)
        {
            _springTopR.Target = useLiquidGlass ? 18 : 20;
            _springBotR.Target = useLiquidGlass ? 24 : 28;
        }

        ApplyQuickSettingsUi(_quickSettingsService.Current);
        UpdateBackdropCaptureState();

        double targetAlpha = useLiquidGlass ? 1.0 : 0.0;
        if (instant)
        {
            _springGlassAlpha.Snap(targetAlpha);
            UpdateNotchVisuals();
        }
        else
        {
            _springGlassAlpha.Target = targetAlpha;
            EnsureRenderLoopActive();
        }
    }

    // =========================================================================
    // Icon & Accent Color Engine (9 Curated Apple-Style Palettes)
    // =========================================================================

    private void AccentSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string name)
        {
            ApplyAccentColor(name, save: true);
        }
    }

    private void ApplyAccentColor(string? colorName, bool save)
    {
        string normalized = string.IsNullOrWhiteSpace(colorName) ? "Violet" : colorName;

        (string label, Color primary, Color secondary, Color gradStart, Color gradEnd) = normalized switch
        {
            "Blue"    => ("Ocean Blue",    Color.FromRgb(59, 130, 246),  Color.FromRgb(96, 165, 250),  Color.FromRgb(37, 99, 235),   Color.FromRgb(96, 165, 250)),
            "Cyan"    => ("Sky Cyan",      Color.FromRgb(6, 182, 212),   Color.FromRgb(56, 189, 248),  Color.FromRgb(8, 145, 178),   Color.FromRgb(56, 189, 248)),
            "Emerald" => ("Emerald",       Color.FromRgb(16, 185, 129),  Color.FromRgb(52, 211, 153),  Color.FromRgb(5, 150, 105),   Color.FromRgb(52, 211, 153)),
            "Amber"   => ("Amber Gold",    Color.FromRgb(245, 158, 11),  Color.FromRgb(251, 191, 36),  Color.FromRgb(217, 119, 6),   Color.FromRgb(251, 191, 36)),
            "Orange"  => ("Sunset Orange", Color.FromRgb(249, 115, 22),  Color.FromRgb(251, 146, 60),  Color.FromRgb(234, 88, 12),   Color.FromRgb(251, 146, 60)),
            "Rose"    => ("Rose Pink",     Color.FromRgb(236, 72, 153),  Color.FromRgb(244, 114, 182), Color.FromRgb(219, 39, 119),  Color.FromRgb(244, 114, 182)),
            "Crimson" => ("Crimson Red",   Color.FromRgb(239, 68, 68),   Color.FromRgb(251, 113, 133), Color.FromRgb(220, 38, 38),   Color.FromRgb(251, 113, 133)),
            "Silver"  => ("Pure Silver",   Color.FromRgb(212, 212, 216), Color.FromRgb(244, 244, 245), Color.FromRgb(161, 161, 170), Color.FromRgb(244, 244, 245)),
            _         => ("Violet",        Color.FromRgb(124, 134, 255), Color.FromRgb(167, 139, 250), Color.FromRgb(99, 102, 241),  Color.FromRgb(139, 92, 246))
        };

        _accentPrimary = primary;
        _accentSecondary = secondary;
        _accentGradStart = gradStart;
        _accentGradEnd = gradEnd;

        if (save)
        {
            _settingsService.Current.AccentColorName = normalized;
            _settingsService.Save();
        }

        // Update all DynamicResource accent brushes across the entire application immediately
        var primaryBrush = new SolidColorBrush(primary);
        var secondaryBrush = new SolidColorBrush(secondary);
        var softBrush = new SolidColorBrush(Color.FromArgb(44, primary.R, primary.G, primary.B));
        var borderBrush = new SolidColorBrush(Color.FromArgb(90, secondary.R, secondary.G, secondary.B));
        var mutedBrush = new SolidColorBrush(Color.FromArgb(108, primary.R, primary.G, primary.B));

        var gradBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        gradBrush.GradientStops.Add(new GradientStop(gradStart, 0.0));
        gradBrush.GradientStops.Add(new GradientStop(secondary, 1.0));
        gradBrush.Freeze();

        Application.Current.Resources["AccentBrush"] = primaryBrush;
        Application.Current.Resources["AccentSecondaryBrush"] = secondaryBrush;
        Application.Current.Resources["AccentSoftBrush"] = softBrush;
        Application.Current.Resources["AccentBorderBrush"] = borderBrush;
        Application.Current.Resources["AccentMutedBrush"] = mutedBrush;
        Application.Current.Resources["AccentGradientBrush"] = gradBrush;

        RebuildAccentTileBrush(_settingsService.Current.UseLiquidGlass);

        // Update swatch selection rings & label
        AccentColorLabel.Text = label;
        foreach (var swatch in _accentSwatches)
        {
            bool isSelected = string.Equals(swatch.Tag?.ToString(), normalized, StringComparison.OrdinalIgnoreCase);
            swatch.BorderBrush = isSelected ? Brushes.White : Brushes.Transparent;
        }

        // Re-tint active tabs, mode buttons, quick tiles, and fallback media UI
        HighlightTab(TabBtnMedia, _activeTab == ExpandedTab.Media);
        HighlightTab(TabBtnControl, _activeTab == ExpandedTab.ControlCenter);
        HighlightTab(TabBtnApps, _activeTab == ExpandedTab.Apps);
        HighlightTab(TabBtnNotif, _activeTab == ExpandedTab.Notifications);
        HighlightTab(TabBtnShelf, _activeTab == ExpandedTab.Shelf);
        HighlightTab(TabBtnTimer, _activeTab == ExpandedTab.Timer);
        HighlightTab(TabBtnSettings, _activeTab == ExpandedTab.Settings);
        HighlightTab(BtnThemeClassic, !_settingsService.Current.UseLiquidGlass);
        HighlightTab(BtnThemeLiquidGlass, _settingsService.Current.UseLiquidGlass);
        UpdateMediaModeButtons();
        ApplyQuickSettingsUi(_quickSettingsService.Current);

        if (ActiveMediaInfo.Thumbnail is null)
            ApplyMediaInfo(ActiveMediaInfo);
    }

    private void RebuildAccentTileBrush(bool useLiquidGlass)
    {
        byte alpha = useLiquidGlass ? (byte)208 : (byte)255;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, _accentGradStart.R, _accentGradStart.G, _accentGradStart.B), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, _accentGradEnd.R, _accentGradEnd.G, _accentGradEnd.B), 1.0));
        brush.Freeze();
        Application.Current.Resources["TileOnBrush"] = brush;
    }

    private void SyncSettingsToUi()
    {
        var s = _settingsService.Current;
        HighlightTab(BtnThemeClassic, !s.UseLiquidGlass);
        HighlightTab(BtnThemeLiquidGlass, s.UseLiquidGlass);
        ChkGamingMode.IsChecked = _gamingModeEnabled;
        ChkFullscreenHide.IsChecked = s.AutoHideInFullscreen;
        ChkHoverOpen.IsChecked = s.OpenOnHover;
        ChkVisualizer.IsChecked = s.ShowAudioVisualizer;
        ChkVolumeHud.IsChecked = s.ShowVolumeHud;
        ChkNotifBanners.IsChecked = s.ShowNotificationBanners;
        ChkStartup.IsChecked = s.LaunchAtStartup;
    }

    private void SettingToggle_Click(object sender, RoutedEventArgs e)
    {
        var s = _settingsService.Current;
        s.AutoHideInFullscreen = ChkFullscreenHide.IsChecked == true;
        s.OpenOnHover = ChkHoverOpen.IsChecked == true;
        s.ShowAudioVisualizer = ChkVisualizer.IsChecked == true;
        s.ShowVolumeHud = ChkVolumeHud.IsChecked == true;
        s.ShowNotificationBanners = ChkNotifBanners.IsChecked == true;
        s.LaunchAtStartup = ChkStartup.IsChecked == true;
        _settingsService.Save();

        if (!s.ShowAudioVisualizer) _visualizerService.Stop();
        else if (IsAnyMediaPlaying) _visualizerService.Start();
    }

    private void BtnExitApp_Click(object sender, RoutedEventArgs e) => ExitApplication();

    private void ExitApplication()
    {
        Close();
        Application.Current.Shutdown();
    }

    private static string FormatTime(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}";
        return $"{ts.Minutes}:{ts.Seconds:00}";
    }
}
