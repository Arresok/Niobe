using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Niobe.Helpers;
using Niobe.Services;
using Niobe.Sync.Protocol;

namespace Niobe
{
    public partial class MainWindow
    {
        private enum CompactActivityKind
        {
            Media,
            Timer,
            Discord,
            Recording
        }

        private readonly TimerService _timerService = new();
        private readonly DiscordCallService _discordCallService = new();
        private readonly WindowsNotificationService _winNotifService = new();

        private readonly DispatcherTimer _islandNotifTimer = new();
        private CompactActivityKind _selectedCompactActivity = CompactActivityKind.Media;
        private bool _isIslandNotifActive;
        private bool _wasRecordingActive;
        private bool _wasDiscordInCall;
        private bool _wasTimerActive;
        private LocalWindowsNotification? _currentIslandNotif;
        private Action? _currentIslandNotifCustomAction;

        private void InitializeLiveActivities()
        {
            _islandNotifTimer.Interval = TimeSpan.FromSeconds(5.5);
            _islandNotifTimer.Tick += (s, e) => DismissIslandNotification();

            _timerService.Configure(_settings.TimerDefaultMinutes, _settings.PomodoroFocusMinutes, _settings.PomodoroBreakMinutes);
            _timerService.StateChanged += () => Dispatcher.BeginInvoke(OnTimerServiceStateChanged);
            _timerService.TimerCompleted += (mode, wasBreak) => Dispatcher.BeginInvoke(() => OnTimerCompleted(mode, wasBreak));

            _discordCallService.StateChanged += () => Dispatcher.BeginInvoke(OnDiscordCallStateChanged);
            _discordCallService.SetEnabled(_settings.ShowDiscordCallIsland);

            _winNotifService.NotificationReceived += n => Dispatcher.BeginInvoke(() => OnWindowsNotificationArrived(n));
            _winNotifService.SetEnabled(_settings.ShowWindowsNotificationsInIsland);

            RenderTimerPresets();
            UpdateTimerTabUI();
            RefreshCompactActivityUI(animateWidth: false);
        }

        private void DisposeLiveActivities()
        {
            _islandNotifTimer.Stop();
            _timerService.Dispose();
            _discordCallService.Dispose();
            _winNotifService.Dispose();
        }

        private List<CompactActivityKind> GetActiveCompactActivities()
        {
            var list = new List<CompactActivityKind>(4) { CompactActivityKind.Media };
            if (_timerService.IsActive) list.Add(CompactActivityKind.Timer);
            if (_settings.ShowDiscordCallIsland && _discordCallService.IsInCall) list.Add(CompactActivityKind.Discord);
            if (_isRecording) list.Add(CompactActivityKind.Recording);
            return list;
        }

        private double GetTargetCompactHeight() => GetActiveCompactActivities().Count >= 2 ? 50.0 : COMPACT_HEIGHT;

        private void OnTimerServiceStateChanged()
        {
            bool nowActive = _timerService.IsActive;
            if (nowActive && !_wasTimerActive)
            {
                _selectedCompactActivity = CompactActivityKind.Timer;
            }
            _wasTimerActive = nowActive;

            UpdateTimerTabUI();
            RefreshCompactActivityUI(animateWidth: !_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive);
        }

        private void OnTimerCompleted(TimerRunMode mode, bool wasBreak)
        {
            if (_settings.TimerSoundEnabled)
            {
                TimerSoundService.PlayTimerComplete(_settings);
            }

            UpdateTimerTabUI();
            RefreshCompactActivityUI(animateWidth: !_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive);

            string title = mode == TimerRunMode.Pomodoro
                ? (wasBreak ? "Перерыв окончен" : "Фокус-сессия завершена")
                : "Таймер завершён";
            string body = mode == TimerRunMode.Pomodoro
                ? (wasBreak ? $"Готов цикл #{_timerService.PomodoroCycle}" : $"Время перерыва ({_settings.PomodoroBreakMinutes} мин)")
                : "Обратный отсчёт дошёл до 00:00";

            var toastPayload = new NotificationSyncPayload
            {
                NotificationId = "timer-" + Guid.NewGuid().ToString("N")[..8],
                AppPackage = "Niobe.Timer",
                AppName = mode == TimerRunMode.Pomodoro ? "Помодоро" : "Таймер",
                Title = title,
                Body = body,
                AccentHex = "#FF9F0A",
                TimestampUtc = DateTimeOffset.UtcNow
            };
            EnsureToastHostWindow().ShowNotification(
                toastPayload,
                string.Empty,
                "Niobe",
                localFilePath: null,
                iconFilePath: null,
                onCardClick: () =>
                {
                    SwitchTab(4);
                    ExpandNiobe();
                });
        }

        private void OnDiscordCallStateChanged()
        {
            bool inCall = _settings.ShowDiscordCallIsland && _discordCallService.IsInCall;
            if (inCall && !_wasDiscordInCall)
            {
                _selectedCompactActivity = CompactActivityKind.Discord;
            }
            _wasDiscordInCall = inCall;

            UpdateDiscordUI();
            RefreshCompactActivityUI(animateWidth: !_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive);
        }

        private void OnRecordingStateChangedForActivities(bool isRecording, TimeSpan elapsed)
        {
            if (CompactRecTimerText != null)
            {
                CompactRecTimerText.Text = elapsed.TotalHours >= 1
                    ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}"
                    : $"{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
            }

            if (isRecording && !_wasRecordingActive)
            {
                _selectedCompactActivity = CompactActivityKind.Recording;
            }
            _wasRecordingActive = isRecording;

            RefreshCompactActivityUI(animateWidth: !_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive);
        }

        private void UpdateDiscordUI()
        {
            bool inCall = _settings.ShowDiscordCallIsland && _discordCallService.IsInCall;
            bool muted = _discordCallService.IsMicMuted;
            bool speaking = _discordCallService.IsSpeaking;
            TimeSpan dur = _discordCallService.CallDuration;
            string durStr = dur.TotalHours >= 1
                ? $"{(int)dur.TotalHours}:{dur.Minutes:D2}:{dur.Seconds:D2}"
                : $"{dur.Minutes:D2}:{dur.Seconds:D2}";

            if (CompactDiscordDurationText != null) CompactDiscordDurationText.Text = durStr;
            if (ExpandedDiscordDurationText != null) ExpandedDiscordDurationText.Text = durStr;

            if (DiscordSpeakDot != null)
            {
                DiscordSpeakDot.Fill = muted
                    ? UiBrushes.Get(255, 69, 58)
                    : (speaking ? UiBrushes.Get(48, 209, 88) : UiBrushes.Get(100, 112, 130));
                DiscordSpeakDot.Opacity = speaking && !muted ? 1.0 : 0.78;
            }

            if (CompactDiscordMicBtn != null && CompactDiscordMicIcon != null && CompactDiscordMicLabel != null)
            {
                if (muted)
                {
                    CompactDiscordMicBtn.Background = UiBrushes.Get(46, 16, 20);
                    CompactDiscordMicBtn.BorderBrush = UiBrushes.Get(108, 36, 44);
                    CompactDiscordMicIcon.Text = "\uEC54";
                    CompactDiscordMicIcon.Foreground = UiBrushes.Get(255, 92, 84);
                    CompactDiscordMicLabel.Text = "MUTE";
                    CompactDiscordMicLabel.Foreground = UiBrushes.Get(255, 116, 108);
                }
                else
                {
                    CompactDiscordMicBtn.Background = UiBrushes.Get(19, 42, 28);
                    CompactDiscordMicBtn.BorderBrush = UiBrushes.Get(40, 88, 56);
                    CompactDiscordMicIcon.Text = "\uE720";
                    CompactDiscordMicIcon.Foreground = UiBrushes.Get(48, 209, 88);
                    CompactDiscordMicLabel.Text = "MIC";
                    CompactDiscordMicLabel.Foreground = UiBrushes.Get(48, 209, 88);
                }
            }

            if (ExpandedDiscordChip != null)
            {
                ExpandedDiscordChip.Visibility = inCall ? Visibility.Visible : Visibility.Collapsed;
                if (ExpandedDiscordMicIcon != null)
                {
                    ExpandedDiscordMicIcon.Text = muted ? "\uEC54" : "\uE720";
                    ExpandedDiscordMicIcon.Foreground = muted ? UiBrushes.Get(255, 92, 84) : UiBrushes.Get(48, 209, 88);
                }
            }

            if (!_isExpanded && IsIphoneBarActive && !_isIslandNotifActive && PillBorder != null)
            {
                PillBorder.BorderBrush = GetIphoneBarStatusBorderBrush();
            }
        }

        private Brush GetIphoneBarStatusBorderBrush()
        {
            if (_isRecording) return UiBrushes.Get(255, 69, 58);
            if (_settings.ShowDiscordCallIsland && _discordCallService.IsInCall) return UiBrushes.Get(88, 101, 242);
            if (_timerService.State == TimerState.Running) return UiBrushes.Get(_userAccentColor);

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            return theme.IsLiquidGlass ? CreateLiquidGlassBorderBrush() : UiBrushes.Get(theme.PillBorder);
        }

        private void RefreshCompactActivityUI(bool animateWidth)
        {
            var activeList = GetActiveCompactActivities();
            if (!activeList.Contains(_selectedCompactActivity))
            {
                _selectedCompactActivity = activeList.Contains(CompactActivityKind.Recording)
                    ? CompactActivityKind.Recording
                    : activeList.Contains(CompactActivityKind.Discord)
                        ? CompactActivityKind.Discord
                        : activeList.Contains(CompactActivityKind.Timer)
                            ? CompactActivityKind.Timer
                            : CompactActivityKind.Media;
            }

            if (CompactMediaPanel != null)
                CompactMediaPanel.Visibility = _selectedCompactActivity == CompactActivityKind.Media ? Visibility.Visible : Visibility.Collapsed;
            if (CompactTimerPanel != null)
                CompactTimerPanel.Visibility = _selectedCompactActivity == CompactActivityKind.Timer ? Visibility.Visible : Visibility.Collapsed;
            if (CompactDiscordPanel != null)
                CompactDiscordPanel.Visibility = _selectedCompactActivity == CompactActivityKind.Discord ? Visibility.Visible : Visibility.Collapsed;
            if (CompactRecordingPanel != null)
                CompactRecordingPanel.Visibility = _selectedCompactActivity == CompactActivityKind.Recording ? Visibility.Visible : Visibility.Collapsed;

            RenderActivityDots(activeList);

            if (CompactTimerPanel != null && CompactTimerPanel.Visibility == Visibility.Visible)
            {
                UpdateCompactTimerElements();
            }

            if (!_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive)
            {
                UpdatePillWidth(animateWidth);
            }
            else if (!_isExpanded && IsIphoneBarActive && !_isIslandNotifActive && PillBorder != null)
            {
                PillBorder.BorderBrush = GetIphoneBarStatusBorderBrush();
            }

            UpdateRenderLoopState();
        }

        private void UpdateCompactTimerElements()
        {
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            bool isPomo = _timerService.Mode == TimerRunMode.Pomodoro;
            Color tint = isPomo
                ? (_timerService.IsBreak ? Color.FromRgb(48, 209, 88) : Color.FromRgb(255, 100, 130))
                : Color.FromRgb(255, 159, 10);
            Color uiTint = AdaptTintForTheme(tint, theme.IsLight);

            if (CompactTimerCountdownText != null)
                CompactTimerCountdownText.Text = TimerService.FormatCountdown(_timerService.Remaining);

            if (CompactTimerPhaseTag != null)
            {
                CompactTimerPhaseTag.Text = isPomo
                    ? (_timerService.IsBreak ? "Перерыв" : $"Фокус #{_timerService.PomodoroCycle}")
                    : "Таймер";
                CompactTimerPhaseTag.Foreground = UiBrushes.Get(uiTint);
            }

            if (CompactTimerIcon != null) CompactTimerIcon.Foreground = UiBrushes.Get(uiTint);

            if (CompactTimerPhaseBadge != null)
            {
                CompactTimerPhaseBadge.Background = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)32 : (byte)46, uiTint.R, uiTint.G, uiTint.B));
                CompactTimerPhaseBadge.BorderBrush = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)110 : (byte)115, uiTint.R, uiTint.G, uiTint.B));
            }

            if (CompactTimerProgressBg != null && CompactTimerProgressFill != null)
            {
                double trackW = CompactTimerProgressBg.ActualWidth > 10 ? CompactTimerProgressBg.ActualWidth : 74.0;
                CompactTimerProgressFill.Width = Math.Round(trackW * _timerService.Progress, 1);
                CompactTimerProgressFill.Background = UiBrushes.Get(uiTint);
            }

            if (CompactTimerToggleIcon != null)
            {
                CompactTimerToggleIcon.Text = _timerService.State == TimerState.Running ? "\uE769" : "\uE768";
            }
        }

        private void RenderActivityDots(List<CompactActivityKind> activeList)
        {
            if (ActivityDotsPanel == null) return;
            ActivityDotsPanel.Children.Clear();

            if (activeList.Count < 2)
            {
                ActivityDotsPanel.Visibility = Visibility.Collapsed;
                return;
            }

            ActivityDotsPanel.Visibility = Visibility.Visible;
            var accentBrush = UiBrushes.Get(_userAccentColor);
            var idleBrush = UiBrushes.Get(100, 106, 126);

            for (int i = 0; i < activeList.Count; i++)
            {
                var kind = activeList[i];
                bool selected = kind == _selectedCompactActivity;
                var dot = new Border
                {
                    Width = selected ? 14 : 5,
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Margin = i < activeList.Count - 1 ? new Thickness(0, 0, 4, 0) : new Thickness(0),
                    Background = selected ? accentBrush : idleBrush,
                    Opacity = selected ? 1.0 : 0.55,
                    Cursor = Cursors.Hand,
                    ToolTip = kind switch
                    {
                        CompactActivityKind.Media => "Медиаплеер",
                        CompactActivityKind.Timer => "Таймер",
                        CompactActivityKind.Discord => "Звонок Discord",
                        CompactActivityKind.Recording => "Запись экрана",
                        _ => null
                    }
                };

                var captured = kind;
                dot.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _selectedCompactActivity = captured;
                    RefreshCompactActivityUI(animateWidth: true);
                };

                ActivityDotsPanel.Children.Add(dot);
            }
        }

        private void Pill_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_isExpanded || IsIphoneBarActive || _isIslandNotifActive) return;

            var active = GetActiveCompactActivities();
            if (active.Count < 2) return;

            int idx = active.IndexOf(_selectedCompactActivity);
            if (idx < 0) idx = 0;
            int step = e.Delta < 0 ? 1 : -1;
            int next = (idx + step + active.Count) % active.Count;
            _selectedCompactActivity = active[next];
            RefreshCompactActivityUI(animateWidth: true);
            e.Handled = true;
        }

        private void CompactTimerToggle_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.ToggleStartPause();
        }

        private void CompactTimerReset_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.Reset();
        }

        private void CompactDiscordFocus_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _discordCallService.FocusDiscordWindow();
        }

        private void CompactDiscordMic_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _discordCallService.ToggleMicMute();
        }

        #region Timer Tab UI

        private static Color AdaptTintForTheme(Color tint, bool isLight) =>
            isLight ? DarkenForLightBg(tint) : tint;

        private static SolidColorBrush GetContrastForeground(Color bg)
        {
            double luma = bg.R * 0.299 + bg.G * 0.587 + bg.B * 0.114;
            return luma > 165.0 ? UiBrushes.Get(18, 20, 28) : Brushes.White;
        }

        private void UpdateTimerTabUI()
        {
            if (TimerMainReadout == null) return;

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            bool isPomo = _timerService.Mode == TimerRunMode.Pomodoro;
            bool isRunning = _timerService.State == TimerState.Running;
            Color btnAccent = GetReadableAccent(theme, _userAccentColor);
            var accentFg = GetContrastForeground(btnAccent);

            Color tint = isPomo
                ? (_timerService.IsBreak ? Color.FromRgb(48, 209, 88) : Color.FromRgb(255, 100, 130))
                : Color.FromRgb(255, 159, 10);
            Color uiTint = AdaptTintForTheme(tint, theme.IsLight);

            TimerMainReadout.Text = TimerService.FormatCountdown(_timerService.Remaining);

            if (TimerModeCountdownBtn != null && TimerModePomodoroBtn != null)
            {
                TimerModeCountdownBtn.Background = !isPomo ? UiBrushes.Get(btnAccent) : Brushes.Transparent;
                TimerModePomodoroBtn.Background = isPomo ? UiBrushes.Get(btnAccent) : Brushes.Transparent;

                if (TimerModeCountdownLabel != null)
                    TimerModeCountdownLabel.Foreground = !isPomo ? accentFg : (Brush)FindResource("ThemeTextPrimary");
                if (TimerModePomodoroLabel != null)
                    TimerModePomodoroLabel.Foreground = isPomo ? accentFg : (Brush)FindResource("ThemeTextPrimary");
            }

            if (TimerPhaseBadgeText != null)
            {
                TimerPhaseBadgeText.Text = isPomo
                    ? (_timerService.IsBreak ? $"Перерыв · {_settings.PomodoroBreakMinutes} мин" : $"Цикл #{_timerService.PomodoroCycle} · Фокус")
                    : (_timerService.State == TimerState.Running ? "Отсчёт идёт" : (_timerService.State == TimerState.Paused ? "На паузе" : "Обычный таймер"));
                TimerPhaseBadgeText.Foreground = UiBrushes.Get(uiTint);
            }

            if (TimerTabProgressFill != null)
            {
                double trackW = TimerTabProgressBg != null && TimerTabProgressBg.Width > 0 ? TimerTabProgressBg.Width : 380.0;
                TimerTabProgressFill.Width = Math.Round(trackW * _timerService.Progress, 1);
                TimerTabProgressFill.Background = UiBrushes.Get(uiTint);
            }

            if (TimerStartPauseBtn != null)
            {
                TimerStartPauseBtn.Background = UiBrushes.Get(btnAccent);
                TimerStartPauseBtn.BorderThickness = new Thickness(1.0);
                TimerStartPauseBtn.BorderBrush = (Brush)FindResource("ThemeTileBorder");
            }
            if (TimerStartPauseIcon != null)
            {
                TimerStartPauseIcon.Text = isRunning ? "\uE769" : "\uE768";
                TimerStartPauseIcon.Foreground = accentFg;
            }
            if (TimerStartPauseLabel != null)
            {
                TimerStartPauseLabel.Text = isRunning ? "Пауза" : (_timerService.State == TimerState.Paused ? "Продолжить" : "Старт");
                TimerStartPauseLabel.Foreground = accentFg;
            }
            if (TimerSkipBtn != null)
            {
                TimerSkipBtn.Visibility = isPomo ? Visibility.Visible : Visibility.Collapsed;
            }
            if (TimerSoundToggleIcon != null)
            {
                TimerSoundToggleIcon.Text = _settings.TimerSoundEnabled ? "\uE767" : "\uE74F";
                TimerSoundToggleIcon.Foreground = _settings.TimerSoundEnabled
                    ? UiBrushes.Get(btnAccent)
                    : (Brush)FindResource("ThemeTextSecondary");
            }

            if (CompactTimerPanel != null && CompactTimerPanel.Visibility == Visibility.Visible)
            {
                UpdateCompactTimerElements();
            }
        }

        private void RenderTimerPresets()
        {
            if (TimerPresetsPanel == null) return;
            TimerPresetsPanel.Children.Clear();

            if (_timerService.Mode == TimerRunMode.Pomodoro)
            {
                var pomoPresets = new (int focus, int brk, string label)[]
                {
                    (25, 5, "25 / 5 мин"),
                    (50, 10, "50 / 10 мин"),
                    (15, 3, "15 / 3 мин"),
                    (40, 10, "40 / 10 мин")
                };

                foreach (var p in pomoPresets)
                {
                    var btn = CreateTimerPresetChip(p.label, p.focus == _settings.PomodoroFocusMinutes && p.brk == _settings.PomodoroBreakMinutes);
                    var captured = p;
                    btn.MouseLeftButtonDown += (s, e) =>
                    {
                        e.Handled = true;
                        _settings.PomodoroFocusMinutes = captured.focus;
                        _settings.PomodoroBreakMinutes = captured.brk;
                        _settingsService.Save();
                        _timerService.SetPomodoroDurations(captured.focus, captured.brk);
                        RenderTimerPresets();
                        UpdateTimerTabUI();
                    };
                    TimerPresetsPanel.Children.Add(btn);
                }
            }
            else
            {
                int[] mins = { 1, 3, 5, 10, 15, 25, 45 };
                foreach (int m in mins)
                {
                    var btn = CreateTimerPresetChip($"{m} мин", _timerService.State == TimerState.Idle && Math.Abs(_timerService.TotalDuration.TotalMinutes - m) < 0.1);
                    int captured = m;
                    btn.MouseLeftButtonDown += (s, e) =>
                    {
                        e.Handled = true;
                        _settings.TimerDefaultMinutes = captured;
                        _settingsService.Save();
                        _timerService.SetCountdownDuration(TimeSpan.FromMinutes(captured));
                        RenderTimerPresets();
                        UpdateTimerTabUI();
                    };
                    TimerPresetsPanel.Children.Add(btn);
                }
            }
        }

        private Border CreateTimerPresetChip(string label, bool selected)
        {
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color chipAccent = GetReadableAccent(theme, _userAccentColor);
            var accent = UiBrushes.Get(chipAccent);
            return new Border
            {
                Background = selected
                    ? UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)36 : (byte)48, chipAccent.R, chipAccent.G, chipAccent.B))
                    : (Brush)FindResource("ThemeTileBg"),
                BorderBrush = selected ? accent : (Brush)FindResource("ThemeTileBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(3),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = label,
                    FontSize = 10.5,
                    FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = selected ? accent : (Brush)FindResource("ThemeTextPrimary")
                }
            };
        }

        private void TimerModeCountdown_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.SetMode(TimerRunMode.Countdown);
            RenderTimerPresets();
            UpdateTimerTabUI();
        }

        private void TimerModePomodoro_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.SetMode(TimerRunMode.Pomodoro);
            RenderTimerPresets();
            UpdateTimerTabUI();
        }

        private void TimerStartPause_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.ToggleStartPause();
            RenderTimerPresets();
        }

        private void TimerReset_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.Reset();
            RenderTimerPresets();
        }

        private void TimerSkip_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.SkipPomodoroPhase(autoStart: _timerService.State == TimerState.Running);
        }

        private void TimerMinusMin_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.AdjustMinutes(-1);
            RenderTimerPresets();
        }

        private void TimerPlusMin_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _timerService.AdjustMinutes(1);
            RenderTimerPresets();
        }

        private void TimerSoundToggle_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _settings.TimerSoundEnabled = !_settings.TimerSoundEnabled;
            _settingsService.Save();
            UpdateTimerTabUI();
        }

        #endregion

        #region Local Windows Notifications inside the Island

        private void OnWindowsNotificationArrived(LocalWindowsNotification notif)
        {
            if (!_settings.ShowWindowsNotificationsInIsland) return;
            if (_isFullscreenMode && _settings.SuppressIslandNotifsInFullscreen) return;

            if (_settings.SyncAutoCopyOtp && !string.IsNullOrEmpty(notif.OtpCode))
            {
                try { Clipboard.SetText(notif.OtpCode); } catch { }
            }

            var (cleanAppName, cleanAccent, _) = WindowsNotificationService.NormalizeAppInfo(notif.AppId, notif.AppName);
            var payload = new NotificationSyncPayload
            {
                NotificationId = $"win-{notif.Order}-{Guid.NewGuid().ToString("N")[..6]}",
                AppPackage = notif.AppId,
                AppName = cleanAppName,
                Title = notif.Title,
                Body = notif.Body,
                OtpCode = notif.OtpCode,
                AccentHex = string.IsNullOrWhiteSpace(notif.AccentHex) ? cleanAccent : notif.AccentHex,
                CanReply = false,
                TimestampUtc = DateTimeOffset.UtcNow
            };
            NotificationSoundService.PlayNotification(_settings);
            EnsureToastHostWindow().ShowNotification(
                payload,
                string.Empty,
                "ПК",
                localFilePath: null,
                iconFilePath: notif.AppIconPath,
                onCardClick: () => WindowsNotificationService.TryOpenOrFocusApp(notif.AppId, cleanAppName));
        }

        private void ShowIslandNotificationBanner(LocalWindowsNotification notif, string? actionLabel, Action? customAction, string? iconBase64 = null)
        {
            if (_isExpanded || _isHiddenForCapture || _isCaptureInProgress || PillBorder == null || IslandNotifView == null) return;
            if (_hideTimer != null && _hideTimer.IsEnabled) return;

            _currentIslandNotif = notif;
            _currentIslandNotifCustomAction = customAction;
            _isIslandNotifActive = true;
            _trackToastTimer.Stop();
            _isToastActive = false;

            Color accent = NiobeSettingsService.ParseHexColor(notif.AccentHex, _userAccentColor);

            if (IslandNotifAppName != null)
            {
                IslandNotifAppName.Text = notif.AppName;
                IslandNotifAppName.Foreground = UiBrushes.Get(accent);
            }
            if (IslandNotifAppPill != null)
            {
                IslandNotifAppPill.Background = UiBrushes.Get(Color.FromArgb(42, accent.R, accent.G, accent.B));
            }
            if (IslandNotifTitle != null) IslandNotifTitle.Text = notif.Title;
            if (IslandNotifBody != null) IslandNotifBody.Text = notif.Body;

            if (IslandNotifIconBadge != null)
            {
                IslandNotifIconBadge.Background = UiBrushes.Get(Color.FromArgb(48, accent.R, accent.G, accent.B));
                IslandNotifIconBadge.BorderBrush = UiBrushes.Get(Color.FromArgb(120, accent.R, accent.G, accent.B));
            }

            bool loadedIcon = false;
            if (!string.IsNullOrWhiteSpace(iconBase64) && IslandNotifIconImage != null)
            {
                try
                {
                    byte[] iconBytes = Convert.FromBase64String(iconBase64);
                    using var ms = new MemoryStream(iconBytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    IslandNotifIconImage.Source = bmp;
                    IslandNotifIconImage.Visibility = Visibility.Visible;
                    if (IslandNotifIconGlyph != null) IslandNotifIconGlyph.Visibility = Visibility.Collapsed;
                    loadedIcon = true;
                }
                catch { }
            }
            if (!loadedIcon && !string.IsNullOrWhiteSpace(notif.AppIconPath) && File.Exists(notif.AppIconPath) && IslandNotifIconImage != null)
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.UriSource = new Uri(notif.AppIconPath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    IslandNotifIconImage.Source = bmp;
                    IslandNotifIconImage.Visibility = Visibility.Visible;
                    if (IslandNotifIconGlyph != null) IslandNotifIconGlyph.Visibility = Visibility.Collapsed;
                    loadedIcon = true;
                }
                catch { }
            }
            if (!loadedIcon)
            {
                if (IslandNotifIconImage != null) IslandNotifIconImage.Visibility = Visibility.Collapsed;
                if (IslandNotifIconGlyph != null)
                {
                    IslandNotifIconGlyph.Visibility = Visibility.Visible;
                    IslandNotifIconGlyph.Text = notif.AppId == "Niobe.Timer" ? "\uED5A" : "\uEA8F";
                    IslandNotifIconGlyph.Foreground = UiBrushes.Get(accent);
                }
            }

            if (IslandNotifActionBtn != null && IslandNotifActionText != null)
            {
                if (!string.IsNullOrEmpty(actionLabel) && customAction != null)
                {
                    IslandNotifActionText.Text = actionLabel;
                    IslandNotifActionText.Foreground = GetContrastForeground(accent);
                    IslandNotifActionBtn.Background = UiBrushes.Get(accent);
                    IslandNotifActionBtn.BorderBrush = UiBrushes.Get(Color.FromArgb(190, 255, 255, 255));
                    IslandNotifActionBtn.Visibility = Visibility.Visible;
                }
                else
                {
                    IslandNotifActionBtn.Visibility = Visibility.Collapsed;
                }
            }

            if (CompactView != null)
            {
                CompactView.BeginAnimation(OpacityProperty, null);
                CompactView.Opacity = 0;
                CompactView.Visibility = Visibility.Collapsed;
            }

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            ApplyRootTopOffset();
            PillBorder.Background = theme.IsLiquidGlass ? CreateLiquidGlassPillBrush(theme) : UiBrushes.Get(theme.PillBg);
            PillBorder.BorderBrush = UiBrushes.Get(Color.FromArgb(165, accent.R, accent.G, accent.B));
            PillBorder.BorderThickness = new Thickness(1.3);
            PillBorder.CornerRadius = new CornerRadius(24);
            PillBorder.Cursor = Cursors.Hand;
            PillBorder.ToolTip = null;
            if (LiquidGlassSheenOverlay != null)
            {
                LiquidGlassSheenOverlay.CornerRadius = new CornerRadius(24);
                LiquidGlassSheenOverlay.Visibility = theme.IsLiquidGlass ? Visibility.Visible : Visibility.Collapsed;
            }

            double startW = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : 360;
            double startH = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : COMPACT_HEIGHT;
            var dur = TimeSpan.FromMilliseconds(280);
            PillBorder.BeginAnimation(WidthProperty, new DoubleAnimation(startW, 404, dur) { EasingFunction = SmoothDecelEase });
            PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(startH, 60, dur) { EasingFunction = SmoothDecelEase });

            IslandNotifView.Visibility = Visibility.Visible;
            IslandNotifView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));

            if (IslandNotifProgressFill != null)
            {
                IslandNotifProgressFill.Background = UiBrushes.Get(accent);
                IslandNotifProgressFill.BeginAnimation(WidthProperty, new DoubleAnimation(368, 0, TimeSpan.FromSeconds(5.5)));
            }

            Visibility = Visibility.Visible;
            EnsureTopmost();

            _islandNotifTimer.Stop();
            _islandNotifTimer.Interval = TimeSpan.FromSeconds(5.5);
            _islandNotifTimer.Start();
            UpdateRenderLoopState();
            UpdatePlaybackTimelineTimerState();
        }

        private void DismissIslandNotification(bool refreshCompact = true)
        {
            _islandNotifTimer.Stop();
            if (!_isIslandNotifActive) return;
            _isIslandNotifActive = false;
            _currentIslandNotif = null;
            _currentIslandNotifCustomAction = null;

            if (IslandNotifView != null)
            {
                IslandNotifView.BeginAnimation(OpacityProperty, null);
                IslandNotifView.Opacity = 0;
                IslandNotifView.Visibility = Visibility.Collapsed;
            }

            if (refreshCompact && !_isExpanded)
            {
                RefreshCompactVisualMode(animate: true);
            }
            UpdateRenderLoopState();
            UpdatePlaybackTimelineTimerState();
        }

        private void IslandNotif_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var notif = _currentIslandNotif;
            DismissIslandNotification(refreshCompact: true);

            if (notif != null)
            {
                if (notif.AppId == "Niobe.Timer")
                {
                    SwitchTab(4);
                    ExpandNiobe();
                }
                else
                {
                    WindowsNotificationService.TryOpenOrFocusApp(notif.AppId, notif.AppName);
                }
            }
        }

        private void IslandNotifAction_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _currentIslandNotifCustomAction?.Invoke();
            if (_currentIslandNotif?.AppId == "Niobe.Timer")
            {
                DismissIslandNotification(refreshCompact: true);
            }
        }

        private void IslandNotifClose_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            DismissIslandNotification(refreshCompact: true);
        }

        private void IslandNotif_MouseEnter(object sender, MouseEventArgs e)
        {
            if (_isIslandNotifActive)
            {
                _islandNotifTimer.Stop();
                if (IslandNotifProgressFill != null)
                {
                    double curW = IslandNotifProgressFill.ActualWidth;
                    IslandNotifProgressFill.BeginAnimation(WidthProperty, null);
                    IslandNotifProgressFill.Width = curW;
                }
            }
        }

        private void IslandNotif_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_isIslandNotifActive)
            {
                _islandNotifTimer.Stop();
                _islandNotifTimer.Interval = TimeSpan.FromSeconds(3.0);
                _islandNotifTimer.Start();
                if (IslandNotifProgressFill != null)
                {
                    IslandNotifProgressFill.BeginAnimation(WidthProperty, new DoubleAnimation(IslandNotifProgressFill.Width, 0, TimeSpan.FromSeconds(3.0)));
                }
            }
        }

        #endregion
    }
}
