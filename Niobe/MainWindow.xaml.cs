using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;
using Niobe.Windows;

namespace Niobe
{
    public partial class MainWindow : Window
    {
        private readonly SystemMediaService _mediaService = new();
        private readonly SystemAudioService _audioService = new();
        private readonly ClipboardHistoryService _clipboardService = new();
        private readonly NiobeSettingsService _settingsService = new();
        private readonly ScreenRecorderService _screenRecorder = new();
        private readonly LocalDirectSyncHost _directSyncHost = new();
        private readonly NiobeSyncService _directSyncClient = new();
        private readonly NiobeSyncService _syncService = new();
        private readonly IphoneAncsService _iphoneAncsService = new();
        private readonly List<PinnedScreenshotWindow> _pinnedScreenshots = new();

        private readonly DispatcherTimer _clockTimer = new();
        private readonly DispatcherTimer _collapseDebounceTimer = new();
        private readonly DispatcherTimer _topmostWatchdogTimer = new();
        private readonly DispatcherTimer _snippingWatchdogTimer = new();
        private readonly DispatcherTimer _playbackTimelineTimer = new();
        private readonly DispatcherTimer _trackToastTimer = new();
        private readonly DispatcherTimer _marqueeDebounceTimer = new();
        private readonly DispatcherTimer _expandedTitleMarqueeDebounceTimer = new();
        private readonly DispatcherTimer _fullscreenWatchdogTimer = new();
        private readonly DispatcherTimer _previewReleaseTimer = new();
        private readonly DispatcherTimer _idleTrimTimer = new();
        private DispatcherTimer? _hideTimer;
        private DispatcherTimer? _errorBannerTimer;

        private Border[] _waveBars = Array.Empty<Border>();
        private readonly SolidColorBrush[] _waveBrushes = new SolidColorBrush[14];
        private readonly double[] _currentHeights = new double[14];
        private readonly double[] _targetHeights = new double[14];
        private readonly double[] _waveEnvelopes = new double[14];
        private readonly Stopwatch _animStopwatch = new();

        private static readonly CubicEase FluidEaseOut = CreateFrozenCubicEase(EasingMode.EaseOut);
        private static readonly CubicEase FluidEaseIn = CreateFrozenCubicEase(EasingMode.EaseIn);
        private static readonly QuarticEase SmoothDecelEase = CreateFrozenQuarticEase(EasingMode.EaseOut);
        private static readonly SineEase MarqueeSineEase = CreateFrozenSineEase();

        private IntPtr _hWnd;
        private int _targetWindowLeftPx;
        private int _targetWindowTopPx;
        private bool _hasTargetWindowPos;
        private bool _isExpanded = false;
        private bool _isPinned = false;
        private bool _isToastActive = false;
        private bool _hasTrackCover = false;
        private bool _isSnippingActive = false;
        private bool _isHiddenForCapture = false;
        private bool _isCaptureInProgress = false;
        private bool _isFolderDialogOpen = false;
        private bool _isRecording = false;
        private bool _isDraggingProgressBar = false;
        private bool _isFullscreenMode = false;
        private bool _isWindowBarMode = false;
        private bool _isInternalVolumeUpdate = true;
        private bool _suppressNextVKeyUp = false;
        private bool _suppressNextSKeyUp = false;
        private bool _screenshotHotKeyRegistered = false;
        private DateTime _lastScreenshotTriggerUtc = DateTime.MinValue;
        private bool _isImagePreviewOpen = false;
        private bool _isDraggingExternalFile = false;
        private bool _isContextMenuOpen = false;
        private bool _clipboardDirty = true;
        private bool _waveStaticApplied = false;
        private bool _shimmerStaticApplied = false;
        private bool _isRenderLoopAttached = false;
        private DateTime _lastMemoryTrimUtc = DateTime.MinValue;
        private readonly System.Text.StringBuilder _enumClassBuf = new(256);
        private double _lastRenderTime = -1;
        private string _lastClockText = "";
        private string _lastMainClockTime = "";
        private string _lastMainClockDate = "";
        private ulong _prevCpuIdle;
        private ulong _prevCpuKernel;
        private ulong _prevCpuUser;
        private int _lastCpuPercent;
        private int _telemetryTickCounter;
        private string _lastIndicatorSignature = "";

        private IntPtr _lastSnipFgHwnd = IntPtr.Zero;
        private uint _lastSnipFgPid = 0;
        private bool _lastSnipFgIsClipper = false;
        private DateTime _lastSnipActiveProcCheckUtc = DateTime.MinValue;

        private Color _targetAccentColor = Color.FromRgb(233, 91, 120);
        private Color _currentAccentColor = Color.FromRgb(233, 91, 120);
        private Color _userAccentColor = Color.FromRgb(142, 162, 255);
        private double _currentAccentR = 233;
        private double _currentAccentG = 91;
        private double _currentAccentB = 120;
        private string _lastTrackId = "";
        private double _lastMusicVolume = 100;

        private const int HOTKEY_ID = 9001;
        private const int HOTKEY_SCREENSHOT_ID = 9002;
        private const int HOTKEY_SHIFT_ID = 9003;
        private const double COMPACT_WIDTH = 360;
        private const double COMPACT_HEIGHT = 46;
        private const double EXPANDED_WIDTH = 710;
        private const double EXPANDED_HEIGHT = 398;
        private const double IPHONE_BAR_WIDTH = 136;
        private const double IPHONE_BAR_HEIGHT = 10;
        private string _appVersionLabel = "v1.3.0";

        private AudioSourceInfo _currentSource = AudioSourceInfo.FromAppIdOrProcess("");
        private string? _pinnedProcessName = null;
        private string? _pinnedDisplayName = null;
        private AudioSourceInfo? _pinnedSourceInfo = null;
        private int _activeTabIndex = 0;
        private int _activeSettingsCategory = 0;
        private DateTime _lastCollapsedUtc = DateTime.MinValue;
        private DateTime _lastTabSwitchUtc = DateTime.MinValue;

        private IntPtr _keyboardHookId = IntPtr.Zero;
        private Win32.HookProc? _keyboardHookProc;
        private ClipboardImagePreviewWindow? _imagePreviewWindow;
        private NotificationToastHostWindow? _toastHostWindow;
        private UIElement? _previewCaptureElement;
        private UpdateCheckResult? _latestUpdateResult;

        private NiobeSettings _settings => _settingsService.Current;

        private static CubicEase CreateFrozenCubicEase(EasingMode mode)
        {
            var ease = new CubicEase { EasingMode = mode };
            ease.Freeze();
            return ease;
        }

        private static QuarticEase CreateFrozenQuarticEase(EasingMode mode)
        {
            var ease = new QuarticEase { EasingMode = mode };
            ease.Freeze();
            return ease;
        }

        private static SineEase CreateFrozenSineEase()
        {
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            ease.Freeze();
            return ease;
        }

        public MainWindow()
        {
            InitializeComponent();

            for (int i = 0; i < 14; i++)
            {
                double norm = i / 13.0;
                _waveEnvelopes[i] = 0.45 + 0.55 * Math.Sin(norm * Math.PI) * (1.0 - 0.45 * Math.Sin(norm * Math.PI * 2));
            }

            _settingsService.Load();
            _clipboardService.SetMaxEntries(_settings.ClipboardHistoryLimit);

            SourceInitialized += MainWindow_SourceInitialized;
            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;

            _clockTimer.Interval = TimeSpan.FromSeconds(2);
            _clockTimer.Tick += (s, e) => UpdateClock();
            _clockTimer.Start();

            _topmostWatchdogTimer.Interval = TimeSpan.FromMilliseconds(700);
            _topmostWatchdogTimer.Tick += (s, e) => EnsureTopmost();
            _topmostWatchdogTimer.Start();

            _snippingWatchdogTimer.Interval = TimeSpan.FromMilliseconds(400);
            _snippingWatchdogTimer.Tick += SnippingWatchdogTimer_Tick;
            _snippingWatchdogTimer.Start();

            _playbackTimelineTimer.Interval = TimeSpan.FromMilliseconds(500);
            _playbackTimelineTimer.Tick += PlaybackTimelineTimer_Tick;

            _idleTrimTimer.Interval = TimeSpan.FromSeconds(10);
            _idleTrimTimer.Tick += (s, e) =>
            {
                _idleTrimTimer.Stop();
                if (!_isExpanded && !_isImagePreviewOpen && (DateTime.UtcNow - _lastMemoryTrimUtc).TotalSeconds >= 25)
                {
                    _lastMemoryTrimUtc = DateTime.UtcNow;
                    _ = System.Threading.Tasks.Task.Run(Win32.TrimWorkingSet);
                }
            };

            _trackToastTimer.Interval = TimeSpan.FromSeconds(4.5);
            _trackToastTimer.Tick += (s, e) =>
            {
                _trackToastTimer.Stop();
                if (!_isExpanded && !PillBorder.IsMouseOver && _isToastActive)
                {
                    EndTrackToast();
                }
            };

            _marqueeDebounceTimer.Interval = TimeSpan.FromMilliseconds(75);
            _marqueeDebounceTimer.Tick += (s, e) =>
            {
                _marqueeDebounceTimer.Stop();
                UpdateMarqueeAnimation();
            };

            _expandedTitleMarqueeDebounceTimer.Interval = TimeSpan.FromMilliseconds(80);
            _expandedTitleMarqueeDebounceTimer.Tick += (s, e) =>
            {
                _expandedTitleMarqueeDebounceTimer.Stop();
                UpdateExpandedTitleMarquee();
            };

            _collapseDebounceTimer.Interval = TimeSpan.FromMilliseconds(320);
            _collapseDebounceTimer.Tick += (s, e) =>
            {
                _collapseDebounceTimer.Stop();
                if (!_isPinned && !PillBorder.IsMouseOver && _isExpanded && !_isImagePreviewOpen && !_isFolderDialogOpen && !_isDraggingExternalFile && !_isContextMenuOpen && !IsToolsTextBoxFocused())
                {
                    CollapseNiobe();
                }
            };

            _previewReleaseTimer.Interval = TimeSpan.FromMilliseconds(45);
            _previewReleaseTimer.Tick += (s, e) =>
            {
                if (_isImagePreviewOpen && (Win32.GetAsyncKeyState(Win32.VK_RBUTTON) & 0x8000) == 0)
                {
                    CloseImagePreview();
                }
            };

            _fullscreenWatchdogTimer.Interval = TimeSpan.FromMilliseconds(500);
            _fullscreenWatchdogTimer.Tick += FullscreenWatchdogTimer_Tick;
            _fullscreenWatchdogTimer.Start();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }

        private void MainWindow_SourceInitialized(object? sender, EventArgs e)
        {
            _hWnd = new WindowInteropHelper(this).Handle;
            Win32.SetNoActivate(_hWnd);
            Win32.SetWindowDisplayAffinity(_hWnd, Win32.WDA_NONE);

            _keyboardHookProc = KeyboardHookCallback;
            using (var curProcess = Process.GetCurrentProcess())
            using (var curModule = curProcess.MainModule)
            {
                IntPtr modHandle = curModule != null ? Win32.GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
                _keyboardHookId = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _keyboardHookProc, modHandle, 0);
                if (_keyboardHookId == IntPtr.Zero)
                {
                    _keyboardHookId = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _keyboardHookProc, IntPtr.Zero, 0);
                }
            }

            Win32.RegisterHotKey(_hWnd, HOTKEY_ID, Win32.MOD_CONTROL | Win32.MOD_ALT, Win32.VK_I);
            Win32.RegisterHotKey(_hWnd, HOTKEY_SHIFT_ID, Win32.MOD_CONTROL | Win32.MOD_SHIFT | Win32.MOD_NOREPEAT, Win32.VK_I);
            _screenshotHotKeyRegistered = Win32.RegisterHotKey(_hWnd, HOTKEY_SCREENSHOT_ID, Win32.MOD_CONTROL | Win32.MOD_SHIFT | Win32.MOD_NOREPEAT, Win32.VK_S);

            var mainHwndSource = HwndSource.FromHwnd(_hWnd);
            if (mainHwndSource != null)
            {
                if (mainHwndSource.CompositionTarget != null)
                {
                    mainHwndSource.CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                }
                mainHwndSource.AddHook(WndProc);
            }

            Win32.AddClipboardFormatListener(_hWnd);
            _clipboardService.HistoryUpdated += (s, args) => Dispatcher.BeginInvoke(OnClipboardHistoryUpdated);
            _ = _clipboardService.InitializeAsync();

            PositionWindowOnSelectedMonitor();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            PositionWindowOnSelectedMonitor();
            _isFullscreenMode = CheckIsForegroundFullscreen();
            _isWindowBarMode = _settings.DesktopOnlyPillMode && CheckHasOpenWindowsOnMonitor();
            ApplySettingsToUI();
            UpdateCompactIndicator(force: true);

            EnsureTopmost();
            UpdateClock();
            SwitchTab(0);
            InitializeSyncService();
            InitializeLiveActivities();
            InitializeWeather();
            InitializeToolsTab();
            InitializeActionsTab();
            InitializeMusicAutoPause();
            Deactivated += (s, e) => { if (_activeTabIndex == 6) System.Windows.Input.Keyboard.ClearFocus(); };
            _ = RunStartupUpdateCheckAsync();

            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string? infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                string verLabel;
                if (!string.IsNullOrWhiteSpace(infoVer))
                {
                    int plusIdx = infoVer.IndexOf('+');
                    if (plusIdx > 0) infoVer = infoVer.Substring(0, plusIdx);
                    verLabel = infoVer.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? infoVer : $"v{infoVer}";
                }
                else
                {
                    var ver = asm.GetName().Version;
                    verLabel = ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.3.0";
                }

                _appVersionLabel = verLabel;
                if (NiobeVersionText != null) NiobeVersionText.Text = verLabel;
            }
            catch { }

            _isInternalVolumeUpdate = true;
            try
            {
                _audioService.MasterVolumeChanged += AudioService_MasterVolumeChanged;
                float currentVol = _audioService.GetVolume();
                MasterVolumeSlider.Value = currentVol;
                MasterVolumeText.Text = $"{Math.Round(currentVol)}%";
                ApplyVolumeGlyph(MasterVolumeSpeakerIcon, currentVol, _audioService.IsMuted());

                float currentMusicVol = _audioService.GetAppVolume(_currentSource.ProcessKeywords, _currentSource.VolumeLabel);
                MusicVolumeSlider.Value = currentMusicVol;
                MusicVolumeText.Text = $"{Math.Round(currentMusicVol)}%";
                ApplyVolumeGlyph(MusicVolumeMuteBtnText, currentMusicVol, currentMusicVol <= 0, MusicVolumeMuteLabel);

                UpdatePinnedRowUI();
            }
            catch { }
            finally
            {
                _isInternalVolumeUpdate = false;
            }

            if (ExpandedTitleContainer != null)
            {
                ExpandedTitleContainer.SizeChanged += (s, args) =>
                {
                    _expandedTitleMarqueeDebounceTimer.Stop();
                    _expandedTitleMarqueeDebounceTimer.Start();
                };
            }

            _waveBars = new Border[]
            {
                Wb0, Wb1, Wb2, Wb3, Wb4, Wb5, Wb6,
                Wb7, Wb8, Wb9, Wb10, Wb11, Wb12, Wb13
            };
            for (int i = 0; i < 14; i++)
            {
                _waveBrushes[i] = new SolidColorBrush(Colors.White);
                _waveBars[i].Background = _waveBrushes[i];
                _currentHeights[i] = _waveBars[i].Height;
            }

            UpdateRenderLoopState();
            _idleTrimTimer.Start();

            _ = InitializeMediaServiceAsync();

            HappVpnService.Instance.VpnStateChanged += (connected, server) => Dispatcher.Invoke(() => UpdateVpnUI(connected, server));
            HappVpnService.Instance.ServersUpdated += (servers) => Dispatcher.Invoke(() => UpdateVpnServersUI(servers));
            HappVpnService.Instance.InstallationStateChanged += (_) => Dispatcher.BeginInvoke(UpdateVpnAvailabilityUI);
            HappVpnService.Instance.ErrorOccurred += ShowVpnErrorBanner;
            HappVpnService.Instance.Configure(_settings.HappExePath, _settings.HappSubscriptionUrl, _settings.HappServers);
            UpdateVpnUI(HappVpnService.Instance.IsConnected, HappVpnService.Instance.SelectedServer);
            UpdateVpnServersUI(HappVpnService.Instance.Servers);

            _screenRecorder.RecordingStateChanged += ScreenRecorder_RecordingStateChanged;
            _screenRecorder.RecordingFinished += ScreenRecorder_RecordingFinished;

            string? recentErr = HappVpnService.CheckRecentSubscriptionError(DateTime.Now.AddSeconds(-20));
            if (!string.IsNullOrEmpty(recentErr)) ShowVpnErrorBanner(recentErr);

            TrackMarqueeContainer.SizeChanged += (s, args) =>
            {
                _marqueeDebounceTimer.Stop();
                _marqueeDebounceTimer.Start();
            };
            UpdateMarqueeAnimation();
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            string compactText = now.ToString("HH:mm");
            if (compactText != _lastClockText && ClockText != null)
            {
                _lastClockText = compactText;
                ClockText.Text = compactText;
            }

            if (MainFooterClockTimeText != null)
            {
                string fmt = _settings.MainClock24Hour
                    ? (_settings.MainClockShowSeconds ? "HH:mm:ss" : "HH:mm")
                    : (_settings.MainClockShowSeconds ? "h:mm:ss tt" : "h:mm tt");
                string timeText = _settings.MainClock24Hour
                    ? now.ToString(fmt)
                    : now.ToString(fmt, CultureInfo.InvariantCulture);

                if (timeText != _lastMainClockTime)
                {
                    _lastMainClockTime = timeText;
                    MainFooterClockTimeText.Text = timeText;
                }
            }

            if (MainFooterClockDateText != null && _settings.MainClockShowDate)
            {
                var ru = CultureInfo.GetCultureInfo("ru-RU");
                string rawDate = now.ToString("ddd, d MMM", ru);
                string capDate = rawDate.Length > 0 ? char.ToUpper(rawDate[0], ru) + rawDate.Substring(1) : rawDate;
                string dateText = $" · {capDate}";
                if (dateText != _lastMainClockDate)
                {
                    _lastMainClockDate = dateText;
                    MainFooterClockDateText.Text = dateText;
                }
            }

            if (_pcShutdownTargetUtc.HasValue || _rebootConfirmPending || _shutdownNowConfirmPending)
            {
                TickShutdownTimerUI();
            }
        }

        private bool HasVisibleWpfPopup()
        {
            foreach (PresentationSource src in PresentationSource.CurrentSources)
            {
                if (src is HwndSource hwndSrc &&
                    hwndSrc.Handle != IntPtr.Zero &&
                    hwndSrc.Handle != _hWnd &&
                    hwndSrc.RootVisual != null &&
                    string.Equals(hwndSrc.RootVisual.GetType().Name, "PopupRoot", StringComparison.Ordinal) &&
                    Win32.IsWindowVisible(hwndSrc.Handle))
                {
                    return true;
                }
            }
            return false;
        }

        private bool IsCoveredByExternalWindow()
        {
            if (_hWnd == IntPtr.Zero) return false;
            uint myPid = (uint)Environment.ProcessId;
            IntPtr prev = Win32.GetWindow(_hWnd, Win32.GW_HWNDPREV);
            int guard = 0;
            while (prev != IntPtr.Zero && guard++ < 64)
            {
                if (Win32.IsWindowVisible(prev) && !Win32.IsWindowCloaked(prev))
                {
                    Win32.GetWindowThreadProcessId(prev, out uint pid);
                    if (pid != myPid &&
                        Win32.GetWindowRect(prev, out Win32.RECT r) &&
                        r.Width > 0 && r.Height > 0)
                    {
                        return true;
                    }
                }
                prev = Win32.GetWindow(prev, Win32.GW_HWNDPREV);
            }
            return false;
        }

        private bool HasFloatingDialogOpen()
        {
            return (_settingsWindow != null && _settingsWindow.IsVisible) ||
                   (_bugReportWindow != null && _bugReportWindow.IsVisible) ||
                   (_totpAddWindow != null && _totpAddWindow.IsVisible) ||
                   (_quickActionEditorWindow != null && _quickActionEditorWindow.IsVisible);
        }

        public void EnsureTopmost()
        {
            if (_hWnd != IntPtr.Zero && !_isSnippingActive && !_isHiddenForCapture && Visibility == Visibility.Visible)
            {
                bool needsMove = _hasTargetWindowPos &&
                    Win32.GetWindowRect(_hWnd, out Win32.RECT curRect) &&
                    (Math.Abs(curRect.Left - _targetWindowLeftPx) > 1 || Math.Abs(curRect.Top - _targetWindowTopPx) > 1);

                if (_isContextMenuOpen || HasVisibleWpfPopup() || HasFloatingDialogOpen())
                {
                    if (needsMove)
                    {
                        Win32.SetWindowPos(_hWnd, IntPtr.Zero, _targetWindowLeftPx, _targetWindowTopPx, 0, 0,
                            Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
                    }
                    return;
                }

                if (!needsMove && !IsCoveredByExternalWindow())
                {
                    return;
                }

                uint flags = Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW | Win32.SWP_NOOWNERZORDER;
                if (needsMove)
                {
                    Win32.SetWindowPos(_hWnd, Win32.HWND_TOPMOST, _targetWindowLeftPx, _targetWindowTopPx, 0, 0, flags);
                }
                else
                {
                    Win32.SetWindowPos(_hWnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, flags | Win32.SWP_NOMOVE);
                }
            }
        }

        private void ShowTemporaryStatus(string message, double seconds = 3.5)
        {
            // Reserved hook for status notifications
        }

        private void TriggerScreenshotFromHotkey()
        {
            var now = DateTime.UtcNow;
            if (_isCaptureInProgress || (now - _lastScreenshotTriggerUtc).TotalMilliseconds < 600)
                return;

            _lastScreenshotTriggerUtc = now;
            _ = LaunchNiobeCaptureAsync(CaptureOverlayMode.Region);
        }

        private bool NeedsKeyboardFocus() => _isWifiPasswordOpen || (_isExpanded && _activeTabIndex == 6);

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32.WM_WINDOWPOSCHANGING && _hasTargetWindowPos && lParam != IntPtr.Zero)
            {
                var wp = Marshal.PtrToStructure<Win32.WINDOWPOS>(lParam);
                if ((wp.flags & Win32.SWP_NOMOVE) == 0 && (wp.x != _targetWindowLeftPx || wp.y != _targetWindowTopPx))
                {
                    wp.x = _targetWindowLeftPx;
                    wp.y = _targetWindowTopPx;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }

            if (msg == Win32.WM_MOUSEACTIVATE && !NeedsKeyboardFocus())
            {
                handled = true;
                return new IntPtr(Win32.MA_NOACTIVATE);
            }

            if (msg == Win32.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == HOTKEY_ID || id == HOTKEY_SHIFT_ID)
                {
                    if (!_isExpanded)
                    {
                        _hideTimer?.Stop();
                        if (!_isHiddenForCapture) Visibility = Visibility.Visible;
                        ExpandNiobe();
                    }
                    else
                    {
                        CollapseNiobe();
                    }
                    handled = true;
                }
                else if (id == HOTKEY_SCREENSHOT_ID)
                {
                    TriggerScreenshotFromHotkey();
                    handled = true;
                }
            }
            else if (msg == Win32.WM_CLIPBOARDUPDATE)
            {
                _clipboardService.OnClipboardUpdateMessage();
                handled = true;
            }

            return IntPtr.Zero;
        }

        private void PositionWindowOnSelectedMonitor()
        {
            try
            {
                var monitors = Win32.GetMonitors();
                if (monitors.Count > 0)
                {
                    Win32.MonitorDisplayInfo? target = null;
                    if (_settings.MonitorIndex > 0 && _settings.MonitorIndex <= monitors.Count)
                    {
                        target = monitors[_settings.MonitorIndex - 1];
                    }
                    target ??= monitors.Find(m => m.IsPrimary) ?? monitors[0];

                    int physLeft;
                    int physTop = target.Bounds.Top;

                    var source = PresentationSource.FromVisual(this);
                    if (source?.CompositionTarget != null)
                    {
                        var fromDev = source.CompositionTarget.TransformFromDevice;
                        var toDev = source.CompositionTarget.TransformToDevice;
                        var topLeft = fromDev.Transform(new Point(target.Bounds.Left, target.Bounds.Top));
                        var bottomRight = fromDev.Transform(new Point(target.Bounds.Right, target.Bounds.Bottom));
                        double monW = bottomRight.X - topLeft.X;

                        double winWidthPx = toDev.Transform(new Vector(Width, 0)).X;
                        physLeft = target.Bounds.Left + (int)Math.Round((target.Bounds.Width - winWidthPx) / 2.0);
                        _targetWindowLeftPx = physLeft;
                        _targetWindowTopPx = physTop;
                        _hasTargetWindowPos = true;

                        Left = topLeft.X + (monW - Width) / 2.0;
                        Top = topLeft.Y;
                    }
                    else
                    {
                        physLeft = target.Bounds.Left + (int)Math.Round((target.Bounds.Width - Width) / 2.0);
                        _targetWindowLeftPx = physLeft;
                        _targetWindowTopPx = physTop;
                        _hasTargetWindowPos = true;

                        Left = physLeft;
                        Top = physTop;
                    }

                    if (_hWnd != IntPtr.Zero)
                    {
                        if (HasFloatingDialogOpen())
                        {
                            Win32.SetWindowPos(_hWnd, IntPtr.Zero, physLeft, physTop, 0, 0,
                                Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
                        }
                        else
                        {
                            Win32.SetWindowPos(_hWnd, Win32.HWND_TOPMOST, physLeft, physTop, 0, 0,
                                Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
                        }
                    }
                    return;
                }
            }
            catch { }

            _hasTargetWindowPos = false;
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
            Top = 0;
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                PositionWindowOnSelectedMonitor();
                _toastHostWindow?.SetMonitorIndex(_settings.MonitorIndex);
                EnsureTopmost();
            });
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (_isRenderLoopAttached)
            {
                CompositionTarget.Rendering -= OnCompositionRendering;
                _isRenderLoopAttached = false;
            }

            _animStopwatch.Stop();
            _clockTimer.Stop();
            _collapseDebounceTimer.Stop();
            _topmostWatchdogTimer.Stop();
            _snippingWatchdogTimer.Stop();
            _playbackTimelineTimer.Stop();
            _trackToastTimer.Stop();
            _marqueeDebounceTimer.Stop();
            _expandedTitleMarqueeDebounceTimer.Stop();
            _fullscreenWatchdogTimer.Stop();
            _previewReleaseTimer.Stop();
            _idleTrimTimer.Stop();
            _weatherRefreshTimer.Stop();
            _hideTimer?.Stop();
            _errorBannerTimer?.Stop();

            StopBluetoothNearbyScan();
            try { _settingsWindow?.Close(); _settingsWindow = null; } catch { }
            try { _bugReportWindow?.Close(); _bugReportWindow = null; } catch { }
            try { _imagePreviewWindow?.Close(); _imagePreviewWindow = null; } catch { }
            try { _toastHostWindow?.Close(); _toastHostWindow = null; } catch { }
            foreach (var pin in _pinnedScreenshots.ToArray())
            {
                try { pin.Close(); } catch { }
            }
            _pinnedScreenshots.Clear();

            if (_keyboardHookId != IntPtr.Zero)
            {
                Win32.UnhookWindowsHookEx(_keyboardHookId);
                _keyboardHookId = IntPtr.Zero;
            }

            if (_hWnd != IntPtr.Zero)
            {
                Win32.RemoveClipboardFormatListener(_hWnd);
                Win32.UnregisterHotKey(_hWnd, HOTKEY_ID);
                Win32.UnregisterHotKey(_hWnd, HOTKEY_SCREENSHOT_ID);
                Win32.UnregisterHotKey(_hWnd, HOTKEY_SHIFT_ID);
            }

            try { _audioService.MasterVolumeChanged -= AudioService_MasterVolumeChanged; } catch { }
            _screenRecorder.Dispose();
            _audioService.Dispose();
            _mediaService.Dispose();
            DisposeActionsTab();
            DisposeMusicAutoPause();
            _clipboardService.Dispose();
            DisposeLiveActivities();
            _directSyncClient.Dispose();
            _directSyncHost.Dispose();
            _syncService.Dispose();
            _iphoneAncsService.Dispose();
            HappVpnService.Instance.Dispose();
        }
    }
}
