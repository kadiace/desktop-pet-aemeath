using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AemeathCompanion.Engine;
using AemeathCompanion.Media;
using AemeathCompanion.Native;
using AemeathCompanion.Update;

namespace AemeathCompanion.UI;

public partial class CompanionWindow : Window
{
    private readonly GifSpriteBank _sprites = new();
    private readonly CompanionController _controller = new();
    private readonly BoingAnimator _boing = new();
    private readonly WindowPlatformScanner _platformScanner = new();
    private readonly WasapiLoopbackAnalyzer _audioAnalyzer = new();
    private readonly SmtcMediaService _smtcService;
    private readonly AppUpdateService _updateService;
    private readonly MusicBubbleWindow _bubbleWindow;
    private readonly PlatformMiniPlayerWindow _miniPlayerWindow;
    private readonly UpdateBubbleWindow _updateBubbleWindow;
    private readonly ActionMenuWindow _menuWindow;
    private readonly TrayIconService _trayService;

    private bool _updateNoticeActive;
    private string? _activeUpdateTag;
    private string? _dismissedUpdateTag;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTickSec;
    private double _platformScanCooldown;
    private double _monitorScanCooldown;
    private double _topmostWatchdogCooldown;

    private List<MonitorBounds> _monitors = [];
    private List<RawWindowInfo> _rawWindows = [];
    private List<PlatformSurface> _platforms = [];
    private volatile IReadOnlyList<string> _browserTitlesSnapshot = Array.Empty<string>();

    // Sprite frame state
    private string _currentSpriteName = string.Empty;
    private int _currentFrameIndex;
    private double _frameElapsed;
    private double _padLeftDip;
    private double _padTopDip;

    // Input state
    private bool _leftArmed;
    private bool _dragStarted;
    private bool _holdMenuOpened;
    private NativePoint _pressCursorPx;
    private double _pressTimeSec;
    private double _grabOffsetX;
    private double _grabOffsetY;
    private double _lastClickDownTimeSec = -10;
    private NativePoint _lastClickPosPx;

    // Win32 handles & foreground hook
    private nint _hwnd;
    private nint _foregroundHook;
    private Win32Interop.WinEventDelegate? _winEventCallback;
    private bool _closing;

    public CompanionWindow()
    {
        InitializeComponent();

        string spriteDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Sprites");
        _sprites.LoadFromDirectory(spriteDir);

        _monitors = Win32Interop.GetAllMonitors();
        _rawWindows = _platformScanner.CaptureVisibleWindows(_monitors);
        _platforms = WindowPlatformScanner.ComputeVisiblePlatforms(_rawWindows, _monitors);
        _browserTitlesSnapshot = _platformScanner.GetOpenBrowserTitles(_rawWindows);

        var saved = CompanionStateStorage.Load();
        _controller.InitializeFromState(saved, _monitors, 1.0);
        _controller.SpriteRestartRequested += OnSpriteRestartRequested;
        AutoStartService.RefreshPathIfEnabled();
        _updateService = new AppUpdateService(saved.UpdateServerUrl);

        _bubbleWindow = new MusicBubbleWindow();
        _miniPlayerWindow = new PlatformMiniPlayerWindow();
        _updateBubbleWindow = new UpdateBubbleWindow();
        _updateBubbleWindow.BubbleClicked += () =>
        {
            DismissUpdateBubble();
            OpenActionMenu();
        };
        _menuWindow = new ActionMenuWindow();
        WireActionMenuEvents();

        _updateService.UpdateStatusChanged += result =>
        {
            if (_closing) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_closing) return;
                if (result.IsUpdateAvailable &&
                    !string.Equals(result.LatestTag, _dismissedUpdateTag, StringComparison.OrdinalIgnoreCase))
                {
                    _activeUpdateTag = result.LatestTag;
                    _updateBubbleWindow.SetVersionTag(result.LatestTag);
                    _updateNoticeActive = true;
                }
                if (_menuWindow.IsVisible)
                    _menuWindow.SyncUpdateUi(result, _updateService.IsChecking, _updateService.IsUpdating);
            });
        };

        _trayService = new TrayIconService(spriteDir);
        WireTrayEvents();

        _smtcService = new SmtcMediaService(() => _browserTitlesSnapshot);
        _smtcService.SnapshotUpdated += OnSmtcSnapshotUpdated;

        _bubbleWindow.PreviousClicked += () => _ = _smtcService.SkipPreviousAsync();
        _bubbleWindow.PlayPauseClicked += () => _ = _smtcService.TogglePlayPauseAsync();
        _bubbleWindow.NextClicked += () => _ = _smtcService.SkipNextAsync();

        _miniPlayerWindow.PreviousClicked += () => _ = _smtcService.SkipPreviousAsync();
        _miniPlayerWindow.PlayPauseClicked += () => _ = _smtcService.TogglePlayPauseAsync();
        _miniPlayerWindow.NextClicked += () => _ = _smtcService.SkipNextAsync();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnWindowClosing;

        MouseLeftButtonDown += OnMouseLeftDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseLeftUp;
        MouseRightButtonUp += OnMouseRightUp;

        ApplyWindowScale();
        ApplyCurrentSpriteFrame(forceRedraw: true);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ConfigureOverlayWindow(_hwnd, clickThrough: false, noActivate: true);

        // Re-assert topmost whenever another window takes foreground (Condition 2)
        _winEventCallback = OnWinEvent;
        _foregroundHook = Win32Interop.SetWinEventHook(
            Win32Interop.EVENT_SYSTEM_FOREGROUND,
            Win32Interop.EVENT_SYSTEM_FOREGROUND,
            0,
            _winEventCallback,
            0,
            0,
            Win32Interop.WINEVENT_OUTOFCONTEXT | Win32Interop.WINEVENT_SKIPOWNPROCESS);

        MoveSelfPhysical(enforceTopmost: _controller.AlwaysOnTop);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Guard against launchers/runners that spawn child processes with STARTUPINFO wShowWindow = SW_HIDE
        if (_hwnd != 0 && !Win32Interop.IsWindowVisible(_hwnd))
        {
            Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_SHOWNOACTIVATE);
            MoveSelfPhysical(enforceTopmost: _controller.AlwaysOnTop);
        }

        _lastTickSec = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnCompositionRendering;
        _ = _updateService.CheckForUpdatesAsync();
        await _smtcService.StartAsync();
    }

    private void OnWinEvent(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_closing || !_controller.AlwaysOnTop) return;
        Dispatcher.BeginInvoke(ReinforceTopmostAll);
    }

    private void ReinforceTopmostAll()
    {
        if (_closing || !_controller.AlwaysOnTop) return;
        if (_hwnd != 0) Win32Interop.ForceTopmost(_hwnd);
        _bubbleWindow.ReinforceTopmost();
        _miniPlayerWindow.ReinforceTopmost();
        _updateBubbleWindow.ReinforceTopmost();
    }

    private bool ShouldRunAudioVisualizer()
        => _controller.MusicPlaying || (_controller.ShouldShowPlatformMiniPlayer && _smtcService.Current.IsMusicPlaying);

    private void OnSpriteRestartRequested(string spriteName)
    {
        if (string.Equals(_currentSpriteName, spriteName, StringComparison.OrdinalIgnoreCase))
        {
            _currentFrameIndex = 0;
            _frameElapsed = 0;
        }
    }

    private void OnSmtcSnapshotUpdated(MediaSnapshot snapshot)
    {
        if (_closing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            double dpiScale = CurrentDpiScale();
            _controller.UpdateMusicState(snapshot.IsMusicPlaying, _monitors, dpiScale, snapshot.HasMusicSession);
            _bubbleWindow.ApplySnapshot(snapshot);
            _miniPlayerWindow.ApplySnapshot(snapshot);
            _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());

            if (_menuWindow.IsVisible)
            {
                _menuWindow.SyncUi(_controller, snapshot);
            }
        });
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_closing) return;

        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.0, 0.05);
        _lastTickSec = now;

        double dpiScale = CurrentDpiScale();

        // Periodically refresh monitors
        _monitorScanCooldown -= dt;
        if (_monitorScanCooldown <= 0)
        {
            _monitors = Win32Interop.GetAllMonitors();
            _monitorScanCooldown = 2.0;
        }

        // Refresh window platforms rapidly in Mode B (~30Hz) so window landing & window riding feel locked in;
        // slower in Mode A (~1.7Hz) just to keep browser tab titles fresh for Condition 4.
        _platformScanCooldown -= dt;
        if (_platformScanCooldown <= 0)
        {
            _rawWindows = _platformScanner.CaptureVisibleWindows(_monitors);
            _browserTitlesSnapshot = _platformScanner.GetOpenBrowserTitles(_rawWindows);
            if (_controller.Mode == CompanionMode.B)
            {
                _platforms = WindowPlatformScanner.ComputeVisiblePlatforms(_rawWindows, _monitors);
                _platformScanCooldown = 0.033;
            }
            else
            {
                _platformScanCooldown = 0.6;
            }
        }

        // Poll physical left button & cursor while armed/dragging so WS_EX_NOACTIVATE
        // or sprite-size changes can never drop drag tracking or leave drag stuck.
        if (_leftArmed)
        {
            if (!Win32Interop.IsLeftMouseButtonDown())
            {
                FinishLeftPointer();
            }
            else if (Win32Interop.GetCursorPos(out var dragCur))
            {
                StepLeftPointerDrag(dragCur, dpiScale);
            }
        }

        // Long-press fallback (650ms stationary left press opens menu, matching Wallpaper Engine muscle memory)
        if (_leftArmed && !_dragStarted && !_holdMenuOpened && !_menuWindow.IsVisible)
        {
            if (now - _pressTimeSec >= 0.65 && Win32Interop.GetCursorPos(out var cur))
            {
                double dx = cur.X - _pressCursorPx.X;
                double dy = cur.Y - _pressCursorPx.Y;
                double thresh = 7.0 * dpiScale;
                if (dx * dx + dy * dy <= thresh * thresh)
                {
                    _holdMenuOpened = true;
                    _leftArmed = false;
                    if (IsMouseCaptured) ReleaseMouseCapture();
                    OpenActionMenu();
                }
            }
        }

        _controller.MenuOpen = _menuWindow.IsVisible;
        if (_menuWindow.IsVisible)
        {
            _menuWindow.UpdatePlaybackTime(_smtcService.Current);
        }

        NativePoint? cursor = Win32Interop.GetCursorPos(out var pt) ? pt : null;
        _controller.Tick(dt, _monitors, _platforms, cursor, dpiScale);
        _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());

        // Periodic topmost watchdog (Condition 2)
        _topmostWatchdogCooldown -= dt;
        bool enforceTop = false;
        if (_controller.AlwaysOnTop && _topmostWatchdogCooldown <= 0)
        {
            enforceTop = true;
            _topmostWatchdogCooldown = 1.25;
        }

        MoveSelfPhysical(enforceTopmost: enforceTop);
        _boing.Update(dt);
        AdvanceSpriteAnimation(dt);

        _bubbleWindow.UpdateLayoutAndRender(
            visible: _controller.ShouldShowBubble,
            companionCenterX: _controller.X,
            companionCenterY: _controller.Y,
            companionHalfPx: _controller.HalfSizePx(dpiScale),
            monitors: _monitors,
            dt: dt,
            audio: _audioAnalyzer,
            enforceTopmost: enforceTop);

        double spriteTopPadPx = _controller.ActiveMetrics.TopPadDip * _controller.SizeMultiplier * dpiScale;
        _miniPlayerWindow.UpdateLayoutAndRender(
            visible: _controller.ShouldShowPlatformMiniPlayer,
            companionCenterX: _controller.X,
            companionCenterY: _controller.Y,
            companionHalfWpx: _controller.HalfWidthPx(dpiScale),
            companionHalfHpx: _controller.HalfHeightPx(dpiScale),
            spriteTopPadPx: spriteTopPadPx,
            monitors: _monitors,
            dt: dt,
            audio: _audioAnalyzer,
            enforceTopmost: enforceTop);

        bool showUpdateBubble = _updateNoticeActive &&
                                !_controller.ShouldShowBubble &&
                                !_controller.ShouldShowPlatformMiniPlayer;
        _updateBubbleWindow.UpdateLayoutAndRender(
            visible: showUpdateBubble,
            companionCenterX: _controller.X,
            companionCenterY: _controller.Y,
            companionHalfHpx: _controller.HalfHeightPx(dpiScale),
            spriteTopPadPx: spriteTopPadPx,
            monitors: _monitors,
            dt: dt,
            enforceTopmost: enforceTop);

        if (_controller.ConsumeDirtyFlag(dt))
        {
            CompanionStateStorage.Save(_controller.ExportState());
        }
    }

    private void AdvanceSpriteAnimation(double dt)
    {
        string targetName = _controller.ActiveSpriteName;
        bool switched = !string.Equals(targetName, _currentSpriteName, StringComparison.OrdinalIgnoreCase);

        if (switched)
        {
            _currentSpriteName = targetName;
            _currentFrameIndex = 0;
            _frameElapsed = 0;
            ApplyWindowScale();
            ApplyCurrentSpriteFrame(forceRedraw: true);
            MoveSelfPhysical(enforceTopmost: false);
        }
        else
        {
            var anim = _sprites.Get(_currentSpriteName);
            if (anim.Frames.Count > 1)
            {
                _frameElapsed += dt;
                double delay = anim.Frames[_currentFrameIndex].DelaySeconds;
                if (_frameElapsed >= delay)
                {
                    _frameElapsed %= delay;
                    _currentFrameIndex = (_currentFrameIndex + 1) % anim.Frames.Count;
                    ApplyCurrentSpriteFrame(forceRedraw: false);
                }
            }
        }

        double facingSign = _controller.ShouldFlipHorizontal ? -1.0 : 1.0;
        double desiredScaleX = facingSign * _boing.ScaleX;
        double desiredScaleY = _boing.ScaleY;
        if (Math.Abs(SpriteFlipTransform.ScaleX - desiredScaleX) > 0.001)
            SpriteFlipTransform.ScaleX = desiredScaleX;
        if (Math.Abs(SpriteFlipTransform.ScaleY - desiredScaleY) > 0.001)
            SpriteFlipTransform.ScaleY = desiredScaleY;
    }

    private void ApplyCurrentSpriteFrame(bool forceRedraw)
    {
        if (string.IsNullOrEmpty(_currentSpriteName))
            _currentSpriteName = _controller.ActiveSpriteName;

        var anim = _sprites.Get(_currentSpriteName);
        if (_currentFrameIndex >= anim.Frames.Count) _currentFrameIndex = 0;
        SpriteImage.Source = anim.Frames[_currentFrameIndex].Bitmap;
    }

    private void ApplyWindowScale()
    {
        var metrics = _controller.ActiveMetrics;
        double spriteW = Math.Max(48.0, metrics.WidthDip * _controller.SizeMultiplier);
        double spriteH = Math.Max(48.0, metrics.HeightDip * _controller.SizeMultiplier);

        // Transparent elastic padding around the sprite so Squash & Stretch never clips at window edges
        _padLeftDip = Math.Ceiling(spriteW * 0.16);
        _padTopDip = Math.Ceiling(spriteH * 0.20);
        double padRightDip = _padLeftDip;
        double padBottomDip = Math.Ceiling(spriteH * 0.04);

        double winW = spriteW + _padLeftDip + padRightDip;
        double winH = spriteH + _padTopDip + padBottomDip;

        SpriteImage.Width = spriteW;
        SpriteImage.Height = spriteH;
        SpriteImage.Margin = new Thickness(_padLeftDip, _padTopDip, 0, 0);

        // Anchor squash & stretch at the sprite's resting contact baseline so feet stay planted on platforms
        double pivotY = Math.Clamp(1.0 - (metrics.BottomPadDip / Math.Max(1.0, metrics.HeightDip)), 0.5, 1.0);
        SpriteImage.RenderTransformOrigin = new Point(0.5, pivotY);

        if (Math.Abs(Width - winW) > 0.25 || Math.Abs(Height - winH) > 0.25)
        {
            Width = winW;
            Height = winH;
        }
    }

    private void MoveSelfPhysical(bool enforceTopmost)
    {
        if (_hwnd == 0) return;
        double dpiScale = CurrentDpiScale();
        double halfW = _controller.HalfWidthPx(dpiScale);
        double halfH = _controller.HalfHeightPx(dpiScale);
        int leftPx = (int)Math.Round(_controller.X - halfW - _padLeftDip * dpiScale);
        int topPx = (int)Math.Round(_controller.Y - halfH - _padTopDip * dpiScale);
        Win32Interop.MoveWindowPhysical(_hwnd, leftPx, topPx, enforceTopmost);
    }

    private double CurrentDpiScale() => _hwnd != 0 ? Win32Interop.GetWindowDpiScale(_hwnd) : 1.0;

    // --- Native Mouse Interactions ---

    private void DismissUpdateBubble()
    {
        if (!_updateNoticeActive) return;
        _updateNoticeActive = false;
        _dismissedUpdateTag = _activeUpdateTag;
        if (_updateBubbleWindow.IsVisible)
            _updateBubbleWindow.Hide();
    }

    private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        DismissUpdateBubble();
        if (_menuWindow.IsVisible) _menuWindow.Hide();

        if (!Win32Interop.GetCursorPos(out var cur)) return;
        _leftArmed = true;
        _dragStarted = false;
        _holdMenuOpened = false;
        _pressCursorPx = cur;
        _pressTimeSec = _clock.Elapsed.TotalSeconds;
        _grabOffsetX = _controller.X - cur.X;
        _grabOffsetY = _controller.Y - cur.Y;
        CaptureMouse();
        e.Handled = true;
    }

    private void StepLeftPointerDrag(NativePoint cur, double dpiScale)
    {
        if (!_dragStarted)
        {
            double dx = cur.X - _pressCursorPx.X;
            double dy = cur.Y - _pressCursorPx.Y;
            double thresh = 7.0 * dpiScale;
            if (dx * dx + dy * dy > thresh * thresh)
            {
                _dragStarted = true;
                _lastClickDownTimeSec = -10; // Cancel any pending double-click sequence
                _controller.BeginDrag(_monitors, dpiScale);
                _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());
            }
        }

        if (_dragStarted)
        {
            _controller.UpdateDrag(cur.X + _grabOffsetX, cur.Y + _grabOffsetY, _monitors, dpiScale);
            MoveSelfPhysical(enforceTopmost: false);
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_leftArmed) return;
        if (e.LeftButton != MouseButtonState.Pressed && !Win32Interop.IsLeftMouseButtonDown())
        {
            FinishLeftPointer();
            return;
        }

        if (!Win32Interop.GetCursorPos(out var cur)) return;
        StepLeftPointerDrag(cur, CurrentDpiScale());
    }

    private void OnMouseLeftUp(object sender, MouseButtonEventArgs e)
    {
        FinishLeftPointer();
        e.Handled = true;
    }

    private void FinishLeftPointer()
    {
        if (!_leftArmed) return;
        _leftArmed = false;
        if (IsMouseCaptured) ReleaseMouseCapture();

        if (_holdMenuOpened)
        {
            _holdMenuOpened = false;
            return;
        }

        double dpiScale = CurrentDpiScale();
        if (_dragStarted)
        {
            _dragStarted = false;
            _lastClickDownTimeSec = -10;
            // Refresh platforms right before drop so landing is exact
            if (_controller.Mode == CompanionMode.B)
            {
                _rawWindows = _platformScanner.CaptureVisibleWindows(_monitors);
                _platforms = WindowPlatformScanner.ComputeVisiblePlatforms(_rawWindows, _monitors);
            }
            _controller.EndDrag(_monitors, dpiScale);
            return;
        }

        // Standard Windows double-click criteria:
        // 1st click Down -> 2nd click Down within GetDoubleClickTime()
        // and within SM_CXDOUBLECLK x SM_CYDOUBLECLK rectangle (evaluated on non-drag release).
        double dblIntervalSec = Win32Interop.GetDoubleClickTime() / 1000.0;
        double halfDblW = Math.Max(2.0, Win32Interop.GetSystemMetrics(Win32Interop.SM_CXDOUBLECLK) * 0.5);
        double halfDblH = Math.Max(2.0, Win32Interop.GetSystemMetrics(Win32Interop.SM_CYDOUBLECLK) * 0.5);
        double downToDownSec = _pressTimeSec - _lastClickDownTimeSec;
        bool isDoubleClick = downToDownSec >= 0 &&
                             downToDownSec <= dblIntervalSec &&
                             Math.Abs(_pressCursorPx.X - _lastClickPosPx.X) <= halfDblW &&
                             Math.Abs(_pressCursorPx.Y - _lastClickPosPx.Y) <= halfDblH;

        if (isDoubleClick)
        {
            _lastClickDownTimeSec = -10;
            _boing.Trigger(1.05);
            _controller.HandleDoubleClick(_monitors, dpiScale);
        }
        else
        {
            _lastClickDownTimeSec = _pressTimeSec;
            _lastClickPosPx = _pressCursorPx;
            _boing.Trigger(1.0);
            _controller.HandleSingleClick(_monitors, dpiScale);
        }

        _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());
        if (_controller.Mode == CompanionMode.B)
        {
            _rawWindows = _platformScanner.CaptureVisibleWindows(_monitors);
            _platforms = WindowPlatformScanner.ComputeVisiblePlatforms(_rawWindows, _monitors);
        }
    }

    private void OnMouseRightUp(object sender, MouseButtonEventArgs e)
    {
        DismissUpdateBubble();
        if (_leftArmed)
        {
            _leftArmed = false;
            _dragStarted = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }
        OpenActionMenu();
        e.Handled = true;
    }

    private void OpenActionMenu()
    {
        DismissUpdateBubble();
        double dpiScale = CurrentDpiScale();
        _menuWindow.ShowAt(
            _controller.X,
            _controller.Y,
            _controller.HalfWidthPx(dpiScale),
            _monitors,
            _controller,
            _smtcService.Current,
            _updateService.LatestResult,
            _updateService.IsChecking,
            _updateService.IsUpdating);

        // Automatically refresh latest version status whenever the context menu opens
        // while preserving the manual "최신 확인" button.
        if (!_updateService.IsChecking && !_updateService.IsUpdating)
        {
            OnCheckUpdateRequested();
        }
    }

    private void WireActionMenuEvents()
    {
        _menuWindow.ModeSelected += mode =>
        {
            double dpiScale = CurrentDpiScale();
            _controller.SetMode(mode, _monitors, dpiScale);
            _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());
            if (mode == CompanionMode.B)
            {
                _rawWindows = _platformScanner.CaptureVisibleWindows(_monitors);
                _platforms = WindowPlatformScanner.ComputeVisiblePlatforms(_rawWindows, _monitors);
            }
        };

        _menuWindow.MusicModeSelected += () =>
        {
            double dpiScale = CurrentDpiScale();
            _controller.EnterMusicMode(_monitors, dpiScale);
            _bubbleWindow.ApplySnapshot(_smtcService.Current);
            _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());
        };

        _menuWindow.VisualSelected += visual =>
        {
            double dpiScale = CurrentDpiScale();
            _controller.SelectManualVisual(visual, _monitors, dpiScale);
            if (_controller.Mode == CompanionMode.B)
            {
                _rawWindows = _platformScanner.CaptureVisibleWindows(_monitors);
                _platforms = WindowPlatformScanner.ComputeVisiblePlatforms(_rawWindows, _monitors);
            }
        };

        _menuWindow.ScaleChanged += scale =>
        {
            double dpiScale = CurrentDpiScale();
            _controller.SetSizeMultiplier(scale, _monitors, dpiScale);
            ApplyWindowScale();
            MoveSelfPhysical(enforceTopmost: false);
        };

        _menuWindow.AlwaysOnTopToggled += () =>
        {
            _controller.AlwaysOnTop = !_controller.AlwaysOnTop;
            Topmost = _controller.AlwaysOnTop;
            _bubbleWindow.Topmost = _controller.AlwaysOnTop;
            _miniPlayerWindow.Topmost = _controller.AlwaysOnTop;
            _updateBubbleWindow.Topmost = _controller.AlwaysOnTop;
            if (_controller.AlwaysOnTop) ReinforceTopmostAll();
            CompanionStateStorage.Save(_controller.ExportState());
            _menuWindow.SyncUi(_controller, _smtcService.Current);
        };

        _menuWindow.AutoStartToggled += ToggleAutoStart;

        _menuWindow.MediaPreviousRequested += () => _ = _smtcService.SkipPreviousAsync();
        _menuWindow.MediaPlayPauseRequested += () => _ = _smtcService.TogglePlayPauseAsync();
        _menuWindow.MediaNextRequested += () => _ = _smtcService.SkipNextAsync();
        _menuWindow.CheckUpdateRequested += OnCheckUpdateRequested;
        _menuWindow.ApplyUpdateRequested += OnApplyUpdateRequested;
        _menuWindow.ResetPositionRequested += ResetPositionToPrimaryCenter;
        _menuWindow.ExitRequested += ShutdownApp;
    }

    private async void OnCheckUpdateRequested()
    {
        if (_updateService.IsChecking || _updateService.IsUpdating) return;
        _menuWindow.SyncUpdateUi(_updateService.LatestResult, isChecking: true, isUpdating: _updateService.IsUpdating);
        var result = await _updateService.CheckForUpdatesAsync();
        if (!_closing && _menuWindow.IsVisible)
            _menuWindow.SyncUpdateUi(result, isChecking: false, isUpdating: _updateService.IsUpdating);
    }

    private async void OnApplyUpdateRequested()
    {
        var latest = _updateService.LatestResult;
        if (!latest.IsUpdateAvailable) return;

        _menuWindow.SyncUpdateUi(latest, isChecking: false, isUpdating: true, progressText: "다운로드 준비 중...");
        var (shouldShutdown, message) = await _updateService.DownloadAndApplyUpdateAsync(
            latest,
            pct => Dispatcher.BeginInvoke(() =>
            {
                if (!_closing && _menuWindow.IsVisible)
                    _menuWindow.SyncUpdateUi(latest, isChecking: false, isUpdating: true, progressText: $"다운로드 {pct}%");
            }));

        if (shouldShutdown)
        {
            ShutdownApp();
            return;
        }

        if (!_closing && _menuWindow.IsVisible)
        {
            var updated = latest with { StatusText = message };
            _menuWindow.SyncUpdateUi(updated, isChecking: false, isUpdating: false);
        }
    }

    private void WireTrayEvents()
    {
        _trayService.OpenMenuRequested += () => Dispatcher.BeginInvoke(OpenActionMenu);
        _trayService.SwitchModeARequested += () => Dispatcher.BeginInvoke(() =>
        {
            DismissUpdateBubble();
            _controller.SetMode(CompanionMode.A, _monitors, CurrentDpiScale());
            _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());
        });
        _trayService.SwitchModeBRequested += () => Dispatcher.BeginInvoke(() =>
        {
            DismissUpdateBubble();
            _controller.SetMode(CompanionMode.B, _monitors, CurrentDpiScale());
            _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());
            _rawWindows = _platformScanner.CaptureVisibleWindows(_monitors);
            _platforms = WindowPlatformScanner.ComputeVisiblePlatforms(_rawWindows, _monitors);
        });
        _trayService.SwitchMusicModeRequested += () => Dispatcher.BeginInvoke(() =>
        {
            DismissUpdateBubble();
            _controller.EnterMusicMode(_monitors, CurrentDpiScale());
            _bubbleWindow.ApplySnapshot(_smtcService.Current);
            _audioAnalyzer.SetActive(ShouldRunAudioVisualizer());
        });
        _trayService.ResetPositionRequested += () => Dispatcher.BeginInvoke(ResetPositionToPrimaryCenter);
        _trayService.ResetScaleRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _controller.SetSizeMultiplier(1.0, _monitors, CurrentDpiScale());
            ApplyWindowScale();
            MoveSelfPhysical(enforceTopmost: false);
        });
        _trayService.ToggleTopmostRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _controller.AlwaysOnTop = !_controller.AlwaysOnTop;
            Topmost = _controller.AlwaysOnTop;
            _bubbleWindow.Topmost = _controller.AlwaysOnTop;
            _miniPlayerWindow.Topmost = _controller.AlwaysOnTop;
            _updateBubbleWindow.Topmost = _controller.AlwaysOnTop;
            if (_controller.AlwaysOnTop) ReinforceTopmostAll();
            CompanionStateStorage.Save(_controller.ExportState());
        });
        _trayService.ToggleAutoStartRequested += () => Dispatcher.BeginInvoke(ToggleAutoStart);
        _trayService.ExitRequested += () => Dispatcher.BeginInvoke(ShutdownApp);
    }

    private void ToggleAutoStart()
    {
        bool next = !AutoStartService.IsEnabled();
        AutoStartService.SetEnabled(next);
        bool actual = AutoStartService.IsEnabled();
        _trayService.SetAutoStartChecked(actual);
        if (_menuWindow.IsVisible)
            _menuWindow.SyncAutoStartUi(actual);
    }

    private void ResetPositionToPrimaryCenter()
    {
        _monitors = Win32Interop.GetAllMonitors();
        var primary = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors[0];
        double cx = (primary.WorkRect.Left + primary.WorkRect.Right) * 0.5;
        double cy = (primary.WorkRect.Top + primary.WorkRect.Bottom) * 0.5;
        _controller.SetPosition(cx, cy, _monitors, CurrentDpiScale());
        MoveSelfPhysical(enforceTopmost: _controller.AlwaysOnTop);
        CompanionStateStorage.Save(_controller.ExportState());
    }

    public void RequestShutdown() => ShutdownApp();

    private void ShutdownApp()
    {
        if (_closing) return;
        Close();
        Application.Current.Shutdown();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        CompositionTarget.Rendering -= OnCompositionRendering;

        if (_foregroundHook != 0)
        {
            Win32Interop.UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }

        CompanionStateStorage.Save(_controller.ExportState());
        _updateService.Dispose();
        _smtcService.Dispose();
        _audioAnalyzer.Dispose();
        _trayService.Dispose();

        try { _menuWindow.Close(); } catch { }
        try { _bubbleWindow.Close(); } catch { }
        try { _miniPlayerWindow.Close(); } catch { }
        try { _updateBubbleWindow.Close(); } catch { }
    }
}
