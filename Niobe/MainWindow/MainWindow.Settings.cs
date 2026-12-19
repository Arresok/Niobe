using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;
using Niobe.Sync.Protocol;
using Niobe.Windows;
using QRCoder;

namespace Niobe
{
    public partial class MainWindow
    {
        #region Settings & Customization

        private const int SETTINGS_CAT_APPEARANCE = 0;
        private const int SETTINGS_CAT_PILL = 1;
        private const int SETTINGS_CAT_CONSTRUCTOR = 2;
        private const int SETTINGS_CAT_WEATHER = 3;
        private const int SETTINGS_CAT_TIMER = 4;
        private const int SETTINGS_CAT_CAPTURE = 5;
        private const int SETTINGS_CAT_NOTIFS = 6;
        private const int SETTINGS_CAT_VPN = 7;
        private const int SETTINGS_CAT_SYNC = 8;
        private const int SETTINGS_CAT_SYSTEM = 9;

        private SettingsWindow? _settingsWindow;
        private StackPanel? SettingsContentContainer => _settingsWindow?.ContentContainerPanel;

        private Action? _refreshBlockPreviewVisuals;
        private bool _syncingLayoutSliders;
        private bool _suppressSyncUnloadPersist;
        private Border? _syncLiveDot;
        private TextBlock? _syncLiveStatusText;
        private TextBlock? _syncLiveUrlText;
        private WrapPanel? _syncLiveDevicesPanel;

        private Brush CreateLiquidGlassPillBrush(ThemePalette theme)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            g.GradientStops.Add(new GradientStop(theme.PillBg, 0.0));
            g.GradientStops.Add(new GradientStop(theme.PillBgSecondary, 0.52));
            g.GradientStops.Add(new GradientStop(theme.PillBg, 1.0));
            g.Freeze();
            return g;
        }

        private Brush CreateLiquidGlassBorderBrush()
        {
            byte rimA = (byte)Math.Clamp((int)Math.Round(135 + _settings.BorderBrightness * 105), 115, 240);
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(rimA, 255, 255, 255), 0.0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(rimA * 0.55), _userAccentColor.R, _userAccentColor.G, _userAccentColor.B), 0.48));
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(rimA * 0.42), 210, 228, 255), 1.0));
            g.Freeze();
            return g;
        }

        private void ApplyPillThemeAppearance(bool isExpanded)
        {
            if (PillBorder == null) return;
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var corner = isExpanded
                ? new CornerRadius(_settings.CornerRadius)
                : new CornerRadius(Math.Clamp(_settings.CornerRadius, 14.0, 23.0));

            PillBorder.CornerRadius = corner;
            if (theme.IsLiquidGlass)
            {
                PillBorder.Background = CreateLiquidGlassPillBrush(theme);
                PillBorder.BorderBrush = CreateLiquidGlassBorderBrush();
                if (LiquidGlassSheenOverlay != null)
                {
                    LiquidGlassSheenOverlay.CornerRadius = corner;
                    LiquidGlassSheenOverlay.Visibility = Visibility.Visible;
                }
            }
            else
            {
                PillBorder.Background = UiBrushes.Get(theme.PillBg);
                PillBorder.BorderBrush = UiBrushes.Get(theme.PillBorder);
                if (LiquidGlassSheenOverlay != null)
                {
                    LiquidGlassSheenOverlay.Visibility = Visibility.Collapsed;
                }
            }
        }

        private static Color GetReadableAccent(ThemePalette theme, Color accent)
        {
            double luma = accent.R * 0.299 + accent.G * 0.587 + accent.B * 0.114;
            if (theme.IsLight)
            {
                return luma > 135.0 ? DarkenForLightBg(accent) : accent;
            }
            if (luma < 85.0)
            {
                return Color.FromRgb(
                    (byte)Math.Min(255, accent.R + 75),
                    (byte)Math.Min(255, accent.G + 75),
                    (byte)Math.Min(255, accent.B + 85));
            }
            return accent;
        }

        private static void SetDynamicThemeBrush(string key, Color color)
        {
            var res = Application.Current?.Resources;
            if (res != null)
            {
                res[key] = UiBrushes.Get(color);
            }
        }

        private void ApplySettingsToUI()
        {
            _shimmerStaticApplied = false;
            _waveStaticApplied = false;
            _userAccentColor = NiobeSettingsService.ParseHexColor(_settings.AccentHex, Color.FromRgb(142, 162, 255));
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);

            SetDynamicThemeBrush("ThemeTextPrimary", theme.TextPrimary);
            SetDynamicThemeBrush("ThemeTextSecondary", theme.TextSecondary);
            SetDynamicThemeBrush("ThemeTextMuted", theme.TextMuted);
            SetDynamicThemeBrush("ThemeCardBg", theme.CardBg);
            SetDynamicThemeBrush("ThemeInnerBg", theme.InnerBg);
            SetDynamicThemeBrush("ThemeCardBorder", theme.CardBorder);
            SetDynamicThemeBrush("ThemeTileBg", theme.TileBg);
            SetDynamicThemeBrush("ThemeTileBorder", theme.TileBorder);
            SetDynamicThemeBrush("ThemeTileHoverBg", theme.TileHoverBg);
            SetDynamicThemeBrush("ThemeNavBtnFg", theme.TextSecondary);
            SetDynamicThemeBrush("ThemeNavHoverBg", theme.TileHoverBg);
            SetDynamicThemeBrush("ThemeNavActiveBg", theme.NavActiveBg);
            SetDynamicThemeBrush("ThemeStatusChipBg", theme.IsLight ? theme.InnerBg : (theme.IsLiquidGlass ? theme.TileBg : Color.FromRgb(12, 12, 12)));
            SetDynamicThemeBrush("ThemeStatusChipBorder", theme.IsLight ? theme.CardBorder : (theme.IsLiquidGlass ? theme.CardBorder : Color.FromRgb(28, 28, 28)));
            SetDynamicThemeBrush("ThemeModalBackdrop", theme.IsLight ? Color.FromArgb(170, 224, 228, 240) : (theme.IsLiquidGlass ? Color.FromArgb(165, 10, 16, 28) : Color.FromArgb(222, 10, 10, 13)));
            SetDynamicThemeBrush("ThemeModalBg", theme.IsLight ? theme.PillBg : (theme.IsLiquidGlass ? Color.FromArgb(222, 19, 28, 45) : Color.FromRgb(17, 17, 21)));
            SetDynamicThemeBrush("ThemeRailBg", theme.IsLight ? theme.InnerBg : (theme.IsLiquidGlass ? Color.FromArgb(150, 14, 21, 36) : Color.FromRgb(13, 13, 17)));
            SetDynamicThemeBrush("ThemeSliderFill", theme.IsLight ? DarkenForLightBg(_userAccentColor) : Colors.White);
            SetDynamicThemeBrush("ThemeSliderTrack", theme.IsLight ? Color.FromArgb(52, 24, 28, 42) : (theme.IsLiquidGlass ? Color.FromArgb(72, 255, 255, 255) : Color.FromRgb(43, 43, 48)));
            SetDynamicThemeBrush("ThemeScrollThumb", theme.IsLight ? Color.FromArgb(80, 24, 28, 42) : (theme.IsLiquidGlass ? Color.FromArgb(95, 210, 228, 255) : Color.FromRgb(46, 46, 58)));
            SetDynamicThemeBrush("ThemeScrollThumbHover", theme.IsLight ? Color.FromArgb(130, 24, 28, 42) : (theme.IsLiquidGlass ? Color.FromArgb(145, 210, 228, 255) : Color.FromRgb(74, 74, 94)));
            SetDynamicThemeBrush("ThemeInputBg", theme.IsLight ? theme.CardBg : (theme.IsLiquidGlass ? theme.InnerBg : Color.FromRgb(20, 20, 26)));
            SetDynamicThemeBrush("ThemeInputBorder", theme.IsLight ? theme.TileBorder : theme.CardBorder);
            SetDynamicThemeBrush("ThemeTooltipBg", theme.IsLight
                ? Color.FromArgb(248, theme.CardBg.R, theme.CardBg.G, theme.CardBg.B)
                : (theme.IsLiquidGlass ? Color.FromArgb(236, 19, 28, 45) : Color.FromArgb(246, theme.CardBg.R, theme.CardBg.G, theme.CardBg.B)));
            SetDynamicThemeBrush("ThemeTooltipBorder", theme.IsLight ? theme.TileBorder : theme.CardBorder);
            SetDynamicThemeBrush("ThemeTooltipFg", theme.TextPrimary);

            Color readableAccent = GetReadableAccent(theme, _userAccentColor);
            SetDynamicThemeBrush("ThemeAccentText", readableAccent);

            if (theme.IsLight)
            {
                SetDynamicThemeBrush("ThemePlayBtnBg", Color.FromRgb(22, 24, 34));
                SetDynamicThemeBrush("ThemePlayBtnHoverBg", Color.FromRgb(36, 40, 56));
                SetDynamicThemeBrush("ThemePlayBtnPressedBg", Color.FromRgb(14, 16, 23));
                SetDynamicThemeBrush("ThemePlayBtnBorder", Color.FromArgb(80, 0, 0, 0));
                SetDynamicThemeBrush("ThemePlayBtnFg", Colors.White);

                SetDynamicThemeBrush("ThemePlayerSkipBg", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayerSkipHoverBg", Color.FromArgb(26, 20, 24, 38));
                SetDynamicThemeBrush("ThemePlayerSkipPressedBg", Color.FromArgb(46, 20, 24, 38));
                SetDynamicThemeBrush("ThemePlayerSkipBorder", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayerSkipFg", Color.FromRgb(22, 24, 36));
                SetDynamicThemeBrush("ThemePlayerKnobFill", readableAccent);
            }
            else if (theme.IsLiquidGlass)
            {
                SetDynamicThemeBrush("ThemePlayBtnBg", Color.FromArgb(245, 255, 255, 255));
                SetDynamicThemeBrush("ThemePlayBtnHoverBg", Colors.White);
                SetDynamicThemeBrush("ThemePlayBtnPressedBg", Color.FromRgb(218, 230, 248));
                SetDynamicThemeBrush("ThemePlayBtnBorder", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayBtnFg", Color.FromRgb(17, 21, 34));

                SetDynamicThemeBrush("ThemePlayerSkipBg", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayerSkipHoverBg", Color.FromArgb(42, 255, 255, 255));
                SetDynamicThemeBrush("ThemePlayerSkipPressedBg", Color.FromArgb(68, 255, 255, 255));
                SetDynamicThemeBrush("ThemePlayerSkipBorder", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayerSkipFg", Color.FromRgb(246, 248, 255));
                SetDynamicThemeBrush("ThemePlayerKnobFill", Colors.White);
            }
            else
            {
                SetDynamicThemeBrush("ThemePlayBtnBg", Color.FromRgb(244, 245, 250));
                SetDynamicThemeBrush("ThemePlayBtnHoverBg", Colors.White);
                SetDynamicThemeBrush("ThemePlayBtnPressedBg", Color.FromRgb(214, 218, 230));
                SetDynamicThemeBrush("ThemePlayBtnBorder", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayBtnFg", Color.FromRgb(16, 18, 24));

                SetDynamicThemeBrush("ThemePlayerSkipBg", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayerSkipHoverBg", Color.FromArgb(30, 255, 255, 255));
                SetDynamicThemeBrush("ThemePlayerSkipPressedBg", Color.FromArgb(52, 255, 255, 255));
                SetDynamicThemeBrush("ThemePlayerSkipBorder", Colors.Transparent);
                SetDynamicThemeBrush("ThemePlayerSkipFg", Color.FromRgb(244, 244, 250));
                SetDynamicThemeBrush("ThemePlayerKnobFill", Colors.White);
            }

            if (IslandScaleTransform != null)
            {
                double scale = Math.Clamp(_settings.IslandScale, 0.80, 1.30);
                IslandScaleTransform.ScaleX = scale;
                IslandScaleTransform.ScaleY = scale;
            }

            if (PillBorder != null)
            {
                bool preserveIphoneBar = IsIphoneBarActive && !_isExpanded && !_isIslandNotifActive;
                if (!preserveIphoneBar)
                {
                    ApplyPillThemeAppearance(_isExpanded);
                }
                else if (LiquidGlassSheenOverlay != null)
                {
                    LiquidGlassSheenOverlay.Visibility = Visibility.Collapsed;
                }
            }

            var cardBgBrush = UiBrushes.Get(theme.CardBg);
            var cardBorderBrush = UiBrushes.Get(theme.CardBorder);

            if (VolumeCardBorder != null)
            {
                VolumeCardBorder.Background = cardBgBrush;
                VolumeCardBorder.BorderBrush = cardBorderBrush;
            }
            if (HappVpnCard != null)
            {
                HappVpnCard.Background = cardBgBrush;
                HappVpnCard.BorderBrush = cardBorderBrush;
            }
            if (ClipboardCardBorder != null)
            {
                ClipboardCardBorder.Background = cardBgBrush;
                ClipboardCardBorder.BorderBrush = cardBorderBrush;
            }
            if (ShelfCardBorder != null)
            {
                ShelfCardBorder.Background = cardBgBrush;
                ShelfCardBorder.BorderBrush = cardBorderBrush;
            }
            if (TimerCardBorder != null)
            {
                TimerCardBorder.Background = cardBgBrush;
                TimerCardBorder.BorderBrush = cardBorderBrush;
            }
            if (_settingsWindow != null)
            {
                _settingsWindow.ApplyWindowTheme(
                    theme,
                    theme.IsLiquidGlass ? CreateLiquidGlassPillBrush(theme) : null,
                    theme.IsLiquidGlass ? CreateLiquidGlassBorderBrush() : null,
                    cardBorderBrush);
            }
            if (SourcesMixerModalBorder != null)
            {
                SourcesMixerModalBorder.Background = theme.IsLiquidGlass ? CreateLiquidGlassPillBrush(theme) : UiBrushes.Get(theme.IsLight ? theme.PillBg : Color.FromRgb(17, 17, 21));
                SourcesMixerModalBorder.BorderBrush = theme.IsLiquidGlass ? CreateLiquidGlassBorderBrush() : cardBorderBrush;
            }
            if (WaveVisualizerBorder != null)
            {
                WaveVisualizerBorder.Background = theme.IsLight || theme.IsLiquidGlass ? UiBrushes.Get(theme.InnerBg) : UiBrushes.Get(20, 20, 20);
                WaveVisualizerBorder.BorderBrush = theme.IsLight || theme.IsLiquidGlass ? cardBorderBrush : UiBrushes.Get(34, 34, 34);
            }
            if (_activeTabIndex == 3)
            {
                RenderControlsTabUI();
            }

            var accentTextBrush = UiBrushes.Get(readableAccent);
            if (CompactTag != null)
            {
                CompactTag.Foreground = accentTextBrush;
            }
            if (PinButton != null)
            {
                PinButton.Foreground = _isPinned ? accentTextBrush : (Brush)FindResource("ThemeNavBtnFg");
            }
            _shimmerStaticApplied = false;
            ApplyPlayerPalette(_targetAccentColor, animate: false);
            UpdatePlayerCardShimmer(_animStopwatch.Elapsed.TotalSeconds, _mediaService.IsPlaying);

            HighlightTabButton(TabMainBtn, _activeTabIndex == 0);
            HighlightTabButton(TabClipboardBtn, _activeTabIndex == 1);
            HighlightTabButton(TabShelfBtn, _activeTabIndex == 2);
            HighlightTabButton(TabControlsBtn, _activeTabIndex == 3);
            if (TabTimerBtn != null) HighlightTabButton(TabTimerBtn, _activeTabIndex == 4);
            if (TabWeatherBtn != null) HighlightTabButton(TabWeatherBtn, _activeTabIndex == 5);
            if (TabToolsBtn != null) HighlightTabButton(TabToolsBtn, _activeTabIndex == 6);
            if (TabActionsBtn != null)
            {
                TabActionsBtn.Visibility = _settings.ShowActionsTab ? Visibility.Visible : Visibility.Collapsed;
                HighlightTabButton(TabActionsBtn, _activeTabIndex == 7);
            }
            if (!_settings.ShowActionsTab && _activeTabIndex == 7) SwitchTab(0);
            RefreshToolsTabTheme();
            RenderActionsTabUI();
            ConfigureWeatherRefreshTimer();
            if (_lastWeatherSnapshot != null && WeatherTabView != null)
            {
                RenderWeatherUI();
            }

            ApplyRootTopOffset();
            bool isWinBar = IsIphoneBarActive && !_isExpanded;
            if (!isWinBar && !_isIslandNotifActive)
            {
                if (ClockText != null) ClockText.Visibility = _settings.ShowCompactClock ? Visibility.Visible : Visibility.Collapsed;
                if (WaveVisualizerBorder != null) WaveVisualizerBorder.Visibility = _settings.ShowCompactWave ? Visibility.Visible : Visibility.Collapsed;
                if (CompactStatusPanel != null) CompactStatusPanel.Visibility = _settings.ShowCompactStatus ? Visibility.Visible : Visibility.Collapsed;
                if (TrackCoverBorder != null)
                {
                    TrackCoverBorder.Visibility = (_hasTrackCover && _settings.ShowCompactCover) ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            _collapseDebounceTimer.Interval = TimeSpan.FromMilliseconds(_settings.CollapseDelayMs);
            if (TimerHideButton != null)
            {
                TimerHideButton.ToolTip = $"Скрыть Niobe на {_settings.HideTimerSeconds} сек.";
            }

            _timerService.Configure(_settings.TimerDefaultMinutes, _settings.PomodoroFocusMinutes, _settings.PomodoroBreakMinutes);
            _discordCallService.SetEnabled(_settings.ShowDiscordCallIsland);
            _winNotifService.SetEnabled(_settings.ShowWindowsNotificationsInIsland);
            _winNotifService.SetSuppressDefaultWindowsToasts(_settings.SuppressDefaultWindowsToasts);
            RenderTimerPresets();
            UpdateTimerTabUI();
            UpdateDiscordUI();
            RefreshCompactActivityUI(animateWidth: false);
            UpdateSettingsNavVisuals();

            RenderShelfDeviceTargets();
            RenderShelfItems();
            UpdateVpnUI(HappVpnService.Instance.IsConnected, HappVpnService.Instance.SelectedServer);
            UpdateVpnServersUI(HappVpnService.Instance.Servers);
            if (_isExpanded && _activeTabIndex == 1)
            {
                RenderClipboardHistory();
            }
            else
            {
                _clipboardDirty = true;
            }
            if (SourcesMixerOverlay != null && SourcesMixerOverlay.Visibility == Visibility.Visible)
            {
                PopulateSourcesDialog();
            }
            _toastHostWindow?.SetTheme(theme);

            ApplyWindowAndPanelDimensions();
            ApplyMainLayoutToUI();
            ApplyMainFooterClockStyle(theme, readableAccent);
            UpdateCompactIndicator(force: true);

            _isFullscreenMode = CheckIsForegroundFullscreen();
            _isWindowBarMode = _settings.DesktopOnlyPillMode && CheckHasOpenWindowsOnMonitor();

            if (!_isHiddenForCapture && !_isExpanded && !_isIslandNotifActive)
            {
                RefreshCompactVisualMode(animate: false);
            }

            PositionWindowOnSelectedMonitor();
            UpdateRenderLoopState();
            UpdatePlaybackTimelineTimerState();
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenSettingsDialog(_activeSettingsCategory);
        }

        private void OpenSettingsDialog(int category = 0)
        {
            if (SourcesMixerOverlay != null && SourcesMixerOverlay.Visibility == Visibility.Visible)
            {
                SourcesMixerOverlay.BeginAnimation(OpacityProperty, null);
                SourcesMixerOverlay.Visibility = Visibility.Collapsed;
                SourcesMixerOverlay.Opacity = 0.0;
            }

            _activeSettingsCategory = Math.Clamp(category, 0, 9);

            if (_settingsWindow != null && _settingsWindow.IsLoaded)
            {
                UpdateSettingsNavVisuals();
                RenderSettingsCategory(_activeSettingsCategory);
                _settingsWindow.ContentScroll.ScrollToTop();
                _settingsWindow.Show();
                _settingsWindow.Activate();
                return;
            }

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var cardBorderBrush = theme.IsLiquidGlass ? CreateLiquidGlassBorderBrush() : UiBrushes.Get(theme.CardBorder);

            var win = new SettingsWindow();
            win.SetVersionText(_appVersionLabel);
            win.CategorySelected += cat =>
            {
                _activeSettingsCategory = Math.Clamp(cat, 0, 9);
                UpdateSettingsNavVisuals();
                RenderSettingsCategory(_activeSettingsCategory);
                win.ContentScroll.ScrollToTop();
            };
            win.ResetRequested += ResetAllSettingsToDefaults;
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_settingsWindow, win))
                    _settingsWindow = null;
                _refreshBlockPreviewVisuals = null;
                _syncLiveDot = null;
                _syncLiveStatusText = null;
                _syncLiveUrlText = null;
                _syncLiveDevicesPanel = null;
                if (!_isPinned && _isExpanded && !PillBorder.IsMouseOver)
                {
                    _collapseDebounceTimer.Stop();
                    _collapseDebounceTimer.Start();
                }
            };

            _settingsWindow = win;
            win.ApplyWindowTheme(
                theme,
                theme.IsLiquidGlass ? CreateLiquidGlassPillBrush(theme) : null,
                theme.IsLiquidGlass ? CreateLiquidGlassBorderBrush() : null,
                cardBorderBrush);
            UpdateSettingsNavVisuals();
            RenderSettingsCategory(_activeSettingsCategory);
            win.CenterOnMonitor(_settings.MonitorIndex);
            win.Show();
            win.Activate();
        }

        private void CloseSettingsDialog()
        {
            if (_settingsWindow != null && _settingsWindow.IsLoaded)
            {
                _settingsWindow.Close();
            }
        }

        private void ResetAllSettingsToDefaults()
        {
            _suppressSyncUnloadPersist = true;
            try
            {
                _settingsService.ResetToDefaults();
                _clipboardService.SetMaxEntries(_settings.ClipboardHistoryLimit);
                HappVpnService.Instance.Configure(_settings.HappExePath, _settings.HappSubscriptionUrl, _settings.HappServers);
                ApplySyncSettingsAndReconnect();
                ApplySettingsToUI();
                if (_isExpanded && _activeTabIndex == 1)
                    RenderClipboardHistory();
                else
                    _clipboardDirty = true;
                RenderSettingsCategory(_activeSettingsCategory);
                ShowTemporaryStatus("Настройки сброшены по умолчанию", 2.5);
            }
            finally
            {
                _suppressSyncUnloadPersist = false;
            }
        }

        private void UpdateSettingsNavVisuals()
        {
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            _settingsWindow?.UpdateNavVisuals(_activeSettingsCategory, theme, _userAccentColor);
        }

        private void RenderSettingsCategory(int category)
        {
            if (SettingsContentContainer == null) return;
            _refreshBlockPreviewVisuals = null;
            _syncLiveDot = null;
            _syncLiveStatusText = null;
            _syncLiveUrlText = null;
            _syncLiveDevicesPanel = null;
            SettingsContentContainer.Children.Clear();

            switch (category)
            {
                case SETTINGS_CAT_APPEARANCE: // 0: Внешний вид
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ТЕМА ОФОРМЛЕНИЯ"));
                    SettingsContentContainer.Children.Add(CreateThemePresetGrid());

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("АКЦЕНТНЫЙ ЦВЕТ"));
                    SettingsContentContainer.Children.Add(CreateAccentSwatchGrid());

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ОФОРМЛЕНИЕ ПЛЕЕРА И ВОЛНЫ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Градиент плеера от обложки",
                        "Окрашивать фон и рамку плеера в цвета обложки (выкл. — чистый стиль темы)",
                        _settings.AdaptivePlayerGlow,
                        val => { _settings.AdaptivePlayerGlow = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Стиль аудио-волны",
                        "Цветовая схема анимации полосок",
                        new[]
                        {
                            ("Радуга", "Rainbow"),
                            ("Обложка", "Cover"),
                            ("Акцент", "Accent"),
                            ("Выкл", "Off")
                        },
                        _settings.WaveStyle,
                        val => { _settings.WaveStyle = val; _waveStaticApplied = false; _settingsService.Save(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ГЕОМЕТРИЯ И ПРОЗРАЧНОСТЬ"));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Масштаб острова",
                        "Пропорциональное увеличение или уменьшение всей пилюли (80% – 130%)",
                        80, 130, Math.Round(Math.Clamp(_settings.IslandScale, 0.80, 1.30) * 100.0),
                        v => $"{Math.Round(v / 5.0) * 5:0}%",
                        v =>
                        {
                            _settings.IslandScale = Math.Round(v / 5.0) * 5.0 / 100.0;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Прозрачность панели",
                        "Непрозрачность фона острова и карточек",
                        70, 100, Math.Round(_settings.PanelOpacity * 100.0),
                        v => $"{Math.Round(v)}%",
                        v =>
                        {
                            _settings.PanelOpacity = Math.Round(v) / 100.0;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Скругление углов",
                        "Радиус скругления краёв окна",
                        14, 30, _settings.CornerRadius,
                        v => $"{Math.Round(v)} px",
                        v =>
                        {
                            _settings.CornerRadius = Math.Round(v);
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Яркость контура",
                        "Контрастность обводки вокруг Niobe и карточек",
                        0, 100, Math.Round(_settings.BorderBrightness * 100.0),
                        v => $"{Math.Round(v)}%",
                        v =>
                        {
                            _settings.BorderBrightness = Math.Round(v) / 100.0;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    break;

                case SETTINGS_CAT_PILL: // 1: Пилюля и поведение
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ЭЛЕМЕНТЫ КОМПАКТНОЙ ПИЛЮЛИ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Показывать часы", "Отображение системного времени слева",
                        _settings.ShowCompactClock,
                        val => { _settings.ShowCompactClock = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Аудио-волна", "Анимированная спектральная капсула рядом с треком",
                        _settings.ShowCompactWave,
                        val => { _settings.ShowCompactWave = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Обложка трека", "Иконка приложения или обложка альбома в свёрнутом виде",
                        _settings.ShowCompactCover,
                        val => { _settings.ShowCompactCover = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Статус воспроизведения", "Зелёный индикатор и плашка Play / Pause справа",
                        _settings.ShowCompactStatus,
                        val => { _settings.ShowCompactStatus = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Мини-индикатор у часов",
                        "Что отображать рядом с часами в пилюле и мини-режиме",
                        new[]
                        {
                            ("Раскладка", "Keyboard"),
                            ("VPN", "Vpn"),
                            ("CPU/RAM", "System"),
                            ("Выкл", "Off")
                        },
                        _settings.CompactIndicatorMode,
                        val => { _settings.CompactIndicatorMode = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Отступ от верхнего края",
                        "Смещение компактной пилюли сверху экрана",
                        0, 24, _settings.TopOffset,
                        v => $"{Math.Round(v)} px",
                        v =>
                        {
                            _settings.TopOffset = Math.Round(v);
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("РАСКРЫТИЕ И АВТОСКРЫТИЕ"));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Способ раскрытия",
                        "Как открывается панель с компактной пилюли",
                        new[]
                        {
                            ("Наведение", "Hover"),
                            ("Клик", "Click")
                        },
                        _settings.ExpandTrigger,
                        val => { _settings.ExpandTrigger = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Задержка сворачивания",
                        "Пауза после ухода курсора (если панель не закреплена)",
                        150, 1000, _settings.CollapseDelayMs,
                        v => $"{Math.Round(v)} мс",
                        v =>
                        {
                            _settings.CollapseDelayMs = (int)Math.Round(v / 10.0) * 10;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Таймер временного скрытия",
                        "Длительность скрытия при нажатии кнопки с часами",
                        new[]
                        {
                            ("5с", 5),
                            ("10с", 10),
                            ("15с", 15),
                            ("30с", 30),
                            ("60с", 60)
                        },
                        _settings.HideTimerSeconds,
                        val => { _settings.HideTimerSeconds = val; _settingsService.Save(); ApplySettingsToUI(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("РЕЖИМ ПОЛОСКИ И ПОЛНОЭКРАННЫЕ ПРИЛОЖЕНИЯ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Пилюля только на рабочем столе",
                        "При открытых окнах сворачивать в чёрную полоску как на iPhone (Ctrl+Shift+I открывает полную панель)",
                        _settings.DesktopOnlyPillMode,
                        val => { _settings.DesktopOnlyPillMode = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Ширина полоски",
                        "Ширина чёрной полоски при открытых окнах и в полноэкранном режиме",
                        60, 360, Math.Clamp(_settings.WindowBarWidth, 60, 360),
                        v => $"{Math.Round(v)} px",
                        v =>
                        {
                            _settings.WindowBarWidth = Math.Round(v);
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Вид в полноэкранном режиме",
                        "Поведение при играх или видео на весь экран",
                        new[]
                        {
                            ("Полоска", "Mini"),
                            ("Скрывать", "Hide"),
                            ("Обычная", "Normal")
                        },
                        _settings.FullscreenMode,
                        val => { _settings.FullscreenMode = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    break;

                case SETTINGS_CAT_CONSTRUCTOR: // 2: Конструктор главной
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ВИДИМОСТЬ БЛОКОВ НА ГЛАВНОЙ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Блок HAPP VPN", "Переключатель VPN и быстрый выбор страны",
                        _settings.ShowHappVpn,
                        val => { _settings.ShowHappVpn = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Быстрые действия", "Плитки скриншотов, записи экрана, QR и распознавания текста",
                        _settings.ShowQuickTiles,
                        val => { _settings.ShowQuickTiles = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Вкладка «Мои действия»", "2FA-коды (Google Auth) и настраиваемые быстрые кнопки",
                        _settings.ShowActionsTab,
                        val => { _settings.ShowActionsTab = val; _settingsService.Save(); ApplySettingsToUI(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ЧАСЫ НА ГЛАВНОЙ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Показывать часы внизу", "Компактные часы по центру нижней панели на главной вкладке",
                        _settings.ShowMainClock,
                        val => { _settings.ShowMainClock = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Формат времени", "24-часовой или 12-часовой формат",
                        new[] { ("24 часа", true), ("12 часов", false) },
                        _settings.MainClock24Hour,
                        val => { _settings.MainClock24Hour = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Секунды", "Отображать секунды рядом с минутами",
                        _settings.MainClockShowSeconds,
                        val => { _settings.MainClockShowSeconds = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Дата и день недели", "Показывать дату рядом со временем (например, «Сб, 19 дек»)",
                        _settings.MainClockShowDate,
                        val => { _settings.MainClockShowDate = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Стиль часов", "Оформление часов на главной",
                        new[] { ("В рамке", "Pill"), ("Обычный", "Plain"), ("Акцентный", "Accent") },
                        _settings.MainClockStyle,
                        val => { _settings.MainClockStyle = val; _settingsService.Save(); ApplySettingsToUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Размер шрифта часов", "Размер текста часов (10 – 15 px)",
                        10, 15, _settings.MainClockFontSize,
                        v => $"{v:0.#} px",
                        v =>
                        {
                            _settings.MainClockFontSize = Math.Round(v * 2.0) / 2.0;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ПОЗИЦИОНИРОВАНИЕ И ПРОПОРЦИИ БЛОКОВ (ПЕРЕТАЩИТЕ БЛОК ИЛИ ГРАНИЦУ)"));
                    SettingsContentContainer.Children.Add(CreateBlockLayoutBuilderCard(
                        out var updateColSlider, out var updateLeftSlider, out var updateRightSlider));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("РАЗМЕРЫ ПАНЕЛИ И БЛОКОВ"));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Ширина раскрытой панели",
                        "Общая ширина окна Niobe в развёрнутом виде",
                        640, 900, _settings.ExpandedWidth,
                        v => $"{Math.Round(v / 5.0) * 5:0} px",
                        v =>
                        {
                            _settings.ExpandedWidth = Math.Round(v / 5.0) * 5.0;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Высота раскрытой панели",
                        "Общая высота окна Niobe в развёрнутом виде",
                        360, 540, _settings.ExpandedHeight,
                        v => $"{Math.Round(v / 4.0) * 4:0} px",
                        v =>
                        {
                            _settings.ExpandedHeight = Math.Round(v / 4.0) * 4.0;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));
                    var colSliderRow = CreateSettingsSliderRowWithRef(
                        "Ширина левой колонки",
                        "Пропорция между левой и правой колонкой",
                        35, 70, Math.Round(_settings.MainColumnSplit * 100.0),
                        v => $"{Math.Round(v)}% / {100 - Math.Round(v)}%",
                        v =>
                        {
                            if (_syncingLayoutSliders) return;
                            _settings.MainColumnSplit = Math.Clamp(Math.Round(v) / 100.0, 0.35, 0.70);
                            _settingsService.Save();
                            ApplySettingsToUI();
                            _refreshBlockPreviewVisuals?.Invoke();
                        },
                        out var colSlider, out var colBadge);
                    updateColSlider(colSlider, colBadge);
                    SettingsContentContainer.Children.Add(colSliderRow);

                    var leftSliderRow = CreateSettingsSliderRowWithRef(
                        "Высота верхнего блока (слева)",
                        "Соотношение высоты верхнего и нижнего блока в левой колонке",
                        30, 75, Math.Round(_settings.LeftRowSplit * 100.0),
                        v => $"{Math.Round(v)}% / {100 - Math.Round(v)}%",
                        v =>
                        {
                            if (_syncingLayoutSliders) return;
                            _settings.LeftRowSplit = Math.Clamp(Math.Round(v) / 100.0, 0.30, 0.75);
                            _settingsService.Save();
                            ApplySettingsToUI();
                            _refreshBlockPreviewVisuals?.Invoke();
                        },
                        out var leftSlider, out var leftBadge);
                    updateLeftSlider(leftSlider, leftBadge);
                    SettingsContentContainer.Children.Add(leftSliderRow);

                    var rightSliderRow = CreateSettingsSliderRowWithRef(
                        "Высота верхнего блока (справа)",
                        "Соотношение высоты верхнего и нижнего блока в правой колонке",
                        30, 75, Math.Round(_settings.RightRowSplit * 100.0),
                        v => $"{Math.Round(v)}% / {100 - Math.Round(v)}%",
                        v =>
                        {
                            if (_syncingLayoutSliders) return;
                            _settings.RightRowSplit = Math.Clamp(Math.Round(v) / 100.0, 0.30, 0.75);
                            _settingsService.Save();
                            ApplySettingsToUI();
                            _refreshBlockPreviewVisuals?.Invoke();
                        },
                        out var rightSlider, out var rightBadge);
                    updateRightSlider(rightSlider, rightBadge);
                    SettingsContentContainer.Children.Add(rightSliderRow);

                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Максимальная высота плиток",
                        "Высота кнопок быстрых действий внутри блока «Плитки»",
                        36, 68, _settings.QuickTileHeight,
                        v => $"{Math.Round(v)} px",
                        v =>
                        {
                            _settings.QuickTileHeight = Math.Round(v);
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("БЫСТРЫЕ ПЛИТКИ (ПЕРЕТАЩИТЕ ИЛИ ИЗМЕНИТЕ ПОРЯДОК)"));
                    SettingsContentContainer.Children.Add(CreateQuickTileBuilderGrid());
                    break;

                case SETTINGS_CAT_WEATHER: // 3: Погода
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("МЕСТОПОЛОЖЕНИЕ (OPEN-METEO)"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Автоопределение города по IP",
                        "Определять ваш город автоматически без API-ключей",
                        _settings.WeatherAutoLocation,
                        val =>
                        {
                            _settings.WeatherAutoLocation = val;
                            _settingsService.Save();
                            _cachedIpLocation = null;
                            _ = RefreshWeatherAsync(force: true);
                        }));
                    SettingsContentContainer.Children.Add(CreateWeatherCitySearchCard());

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ЕДИНИЦЫ И ОБНОВЛЕНИЕ"));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Единицы температуры",
                        "Шкала отображения температуры в прогнозе",
                        new[]
                        {
                            ("Цельсий (°C)", "C"),
                            ("Фаренгейт (°F)", "F")
                        },
                        _settings.WeatherTempUnit,
                        val => { _settings.WeatherTempUnit = val; _settingsService.Save(); RenderWeatherUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Единицы скорости ветра",
                        "Формат отображения скорости ветра",
                        new[]
                        {
                            ("м/с", "ms"),
                            ("км/ч", "kmh")
                        },
                        _settings.WeatherWindUnit,
                        val => { _settings.WeatherWindUnit = val; _settingsService.Save(); RenderWeatherUI(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Автообновление прогноза",
                        "Как часто загружать свежие данные погоды",
                        new[]
                        {
                            ("15 мин", 15),
                            ("30 мин", 30),
                            ("60 мин", 60)
                        },
                        _settings.WeatherRefreshMinutes,
                        val => { _settings.WeatherRefreshMinutes = val; _settingsService.Save(); ConfigureWeatherRefreshTimer(); }));
                    break;

                case SETTINGS_CAT_TIMER: // 4: Таймер и звуки
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ЗВУКОВОЙ СИГНАЛ ТАЙМЕРА"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Звук окончания таймера",
                        "Проигрывать мелодичный сигнал при завершении таймера или Помодоро",
                        _settings.TimerSoundEnabled,
                        val => { _settings.TimerSoundEnabled = val; _settingsService.Save(); UpdateTimerTabUI(); }));
                    SettingsContentContainer.Children.Add(CreateTimerSoundControlsCard());

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ДЛИТЕЛЬНОСТЬ ПО УМОЛЧАНИЮ"));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Таймер по умолчанию",
                        "Начальное значение при открытии вкладки таймера",
                        1, 120, Math.Clamp(_settings.TimerDefaultMinutes, 1, 120),
                        v => $"{Math.Round(v):0} мин",
                        v =>
                        {
                            _settings.TimerDefaultMinutes = (int)Math.Round(v);
                            _settingsService.Save();
                            _timerService.Configure(_settings.TimerDefaultMinutes, _settings.PomodoroFocusMinutes, _settings.PomodoroBreakMinutes);
                            UpdateTimerTabUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Помодоро: фокус",
                        "Длительность рабочей сессии Помодоро",
                        5, 90, Math.Clamp(_settings.PomodoroFocusMinutes, 5, 90),
                        v => $"{Math.Round(v):0} мин",
                        v =>
                        {
                            _settings.PomodoroFocusMinutes = (int)Math.Round(v);
                            _settingsService.Save();
                            _timerService.Configure(_settings.TimerDefaultMinutes, _settings.PomodoroFocusMinutes, _settings.PomodoroBreakMinutes);
                            UpdateTimerTabUI();
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Помодоро: перерыв",
                        "Длительность отдыха между фокус-сессиями",
                        1, 30, Math.Clamp(_settings.PomodoroBreakMinutes, 1, 30),
                        v => $"{Math.Round(v):0} мин",
                        v =>
                        {
                            _settings.PomodoroBreakMinutes = (int)Math.Round(v);
                            _settingsService.Save();
                            _timerService.Configure(_settings.TimerDefaultMinutes, _settings.PomodoroFocusMinutes, _settings.PomodoroBreakMinutes);
                            UpdateTimerTabUI();
                        }));
                    break;

                case SETTINGS_CAT_CAPTURE: // 5: Захват и буфер
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ПУТИ СОХРАНЕНИЯ"));
                    SettingsContentContainer.Children.Add(CreateSettingsFolderRow(
                        "Папка скриншотов",
                        NiobeSettingsService.GetEffectiveScreenshotsFolder(_settings),
                        path => { _settings.ScreenshotsFolder = path; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsFolderRow(
                        "Папка записей видео",
                        NiobeSettingsService.GetEffectiveRecordingsFolder(_settings),
                        path => { _settings.RecordingsFolder = path; _settingsService.Save(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("СКРИНШОТЫ"));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Инструмент захвата",
                        "Встроенный быстрый оверлей Niobe или системные Ножницы",
                        new[]
                        {
                            ("Niobe", "Niobe"),
                            ("Ножницы", "Windows")
                        },
                        _settings.CaptureProvider,
                        val => { _settings.CaptureProvider = val; _settingsService.Save(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("БУФЕР ОБМЕНА"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Перехват Win+V", "Открывать встроенный буфер Niobe вместо системного",
                        _settings.InterceptWinV,
                        val => { _settings.InterceptWinV = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Лимит истории",
                        "Максимум хранимых элементов буфера",
                        new[]
                        {
                            ("10", 10),
                            ("20", 20),
                            ("30", 30),
                            ("50", 50)
                        },
                        _settings.ClipboardHistoryLimit,
                        val =>
                        {
                            _settings.ClipboardHistoryLimit = val;
                            _settingsService.Save();
                            _clipboardService.SetMaxEntries(val);
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Предпросмотр по ПКМ", "Просмотр фото и длинного текста при зажатии правой кнопки мыши",
                        _settings.ClipboardRmbPreview,
                        val =>
                        {
                            _settings.ClipboardRmbPreview = val;
                            _settingsService.Save();
                            _clipboardDirty = true;
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ЗАПИСЬ ЭКРАНА (FFMPEG GPU)"));
                    SettingsContentContainer.Children.Add(CreateFfmpegStatusRow());
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Режим плитки «Запись»",
                        "Что делать при нажатии на плитку записи экрана",
                        new[]
                        {
                            ("Область", "Region"),
                            ("Весь экран", "FullScreen")
                        },
                        _settings.RecordDefaultMode,
                        val => { _settings.RecordDefaultMode = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Частота кадров (FPS)",
                        "Плавность записываемого видео",
                        new[]
                        {
                            ("30 FPS", 30),
                            ("60 FPS", 60)
                        },
                        _settings.RecordFps,
                        val => { _settings.RecordFps = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Качество видео",
                        "Баланс чёткости и размера файла MP4",
                        new[]
                        {
                            ("Высокое", "High"),
                            ("Среднее", "Medium"),
                            ("Сжатое", "Compact")
                        },
                        _settings.RecordQuality,
                        val => { _settings.RecordQuality = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Показывать курсор", "Записывать указатель мыши на видео",
                        _settings.RecordShowCursor,
                        val => { _settings.RecordShowCursor = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Системный звук (WASAPI)", "Захватывать аудио рабочего стола в итоговый MP4",
                        _settings.RecordSystemAudio,
                        val => { _settings.RecordSystemAudio = val; _settingsService.Save(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("МИКРОФОН ДЛЯ ЗАПИСИ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Записывать микрофон", "Накладывать голос с микрофона на видеозапись",
                        _settings.RecordMicrophone,
                        val => { _settings.RecordMicrophone = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateMicDeviceSelectorRow());
                    SettingsContentContainer.Children.Add(CreateSettingsSliderRow(
                        "Усиление микрофона",
                        "Громкость голоса на итоговой записи (50% – 200%)",
                        50, 200, Math.Round(_settings.RecordMicGain * 100.0),
                        v => $"{Math.Round(v)}%",
                        v =>
                        {
                            _settings.RecordMicGain = Math.Round(v) / 100.0;
                            _settingsService.Save();
                        }));
                    break;

                case SETTINGS_CAT_NOTIFS: // 6: Уведомления и Discord
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ЖИВЫЕ АКТИВНОСТИ И МЕДИА"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Тост при смене трека", "Краткое расширение пилюли с названием нового трека",
                        _settings.ShowTrackToasts,
                        val => { _settings.ShowTrackToasts = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Звонки Discord в пилюле",
                        "Живой индикатор голосового канала с длительностью и кнопкой мута микрофона",
                        _settings.ShowDiscordCallIsland,
                        val =>
                        {
                            _settings.ShowDiscordCallIsland = val;
                            _settingsService.Save();
                            _discordCallService.SetEnabled(val);
                            UpdateDiscordUI();
                            RefreshCompactActivityUI(animateWidth: false);
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("УВЕДОМЛЕНИЯ (СПРАВА СВЕРХУ)"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Перехват уведомлений Windows",
                        "Все уведомления ПК, телефона и таймера выводятся в единый стек справа сверху",
                        _settings.ShowWindowsNotificationsInIsland,
                        val =>
                        {
                            _settings.ShowWindowsNotificationsInIsland = val;
                            _settingsService.Save();
                            _winNotifService.SetEnabled(val);
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Скрывать стандартные уведомления Windows",
                        "Включает тихий режим Windows, чтобы не было двойных баннеров и звуков — при закрытии Niobe всё возвращается",
                        _settings.SuppressDefaultWindowsToasts,
                        val =>
                        {
                            _settings.SuppressDefaultWindowsToasts = val;
                            _settingsService.Save();
                            _winNotifService.SetSuppressDefaultWindowsToasts(val);
                        }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Не показывать в полноэкранном режиме",
                        "Не выводить уведомления поверх игр и полноэкранного видео",
                        _settings.SuppressIslandNotifsInFullscreen,
                        val => { _settings.SuppressIslandNotifsInFullscreen = val; _settingsService.Save(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ЗВУК УВЕДОМЛЕНИЙ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Звук уведомлений",
                        "Проигрывать выбранную мелодию при новых уведомлениях",
                        _settings.NotificationSoundEnabled,
                        val => { _settings.NotificationSoundEnabled = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateNotificationSoundControlsCard());
                    break;

                case SETTINGS_CAT_VPN: // 7: HAPP VPN
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ОФОРМЛЕНИЕ VPN"));
                    SettingsContentContainer.Children.Add(CreateSettingsDropdownRow(
                        "Цвет интерфейса VPN",
                        "Подсветка кнопки подключения и выбранного сервера",
                        new[]
                        {
                            ("Акцентный цвет", "Accent"),
                            ("Стандартный зелёный", "Green")
                        },
                        _settings.HappVpnColorMode,
                        val =>
                        {
                            _settings.HappVpnColorMode = val;
                            _settingsService.Save();
                            ApplySettingsToUI();
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("КЛИЕНТ HAPP"));
                    SettingsContentContainer.Children.Add(CreateHappClientStatusCard());

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ПОДПИСКА (URL)"));
                    SettingsContentContainer.Children.Add(CreateHappSubscriptionCard());

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("СЕРВЕРЫ В БЛОКЕ VPN"));
                    SettingsContentContainer.Children.Add(CreateHappServersEditorCard());
                    break;

                case SETTINGS_CAT_SYNC: // 8: Синхронизация
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("СТАТУС СИНХРОНИЗАЦИИ"));
                    SettingsContentContainer.Children.Add(CreateSyncStatusCard());

                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Включить синхронизацию",
                        "Подключать телефон и другие ПК к Niobe",
                        _settings.SyncEnabled,
                        val =>
                        {
                            _settings.SyncEnabled = val;
                            _settingsService.Save();
                            ApplySyncSettingsAndReconnect();
                            RenderSettingsCategory(SETTINGS_CAT_SYNC);
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Режим работы",
                        "«Напрямую с ПК» работает без внешнего сервера в домашней сети (кабель/Wi-Fi)",
                        new[]
                        {
                            ("Напрямую с ПК (Wi-Fi)", "Direct"),
                            ("Свой / Relay сервер", "Server")
                        },
                        _settings.SyncMode,
                        val =>
                        {
                            _settings.SyncMode = val;
                            _settingsService.Save();
                            ApplySyncSettingsAndReconnect();
                            RenderSettingsCategory(SETTINGS_CAT_SYNC);
                        }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("СЕРВЕР И ПОДКЛЮЧЕНИЕ"));
                    var qrHostContainer = new StackPanel();
                    SettingsContentContainer.Children.Add(CreateSyncConnectionCard(() => RefreshSyncQrCard(qrHostContainer)));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ПРИВЯЗКА УСТРОЙСТВА (QR)"));
                    SettingsContentContainer.Children.Add(qrHostContainer);
                    RefreshSyncQrCard(qrHostContainer);

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("МОДУЛИ СИНХРОНИЗАЦИИ"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Общий буфер обмена",
                        "Автоматический обмен текстом между устройствами",
                        _settings.SyncClipboard,
                        val => { _settings.SyncClipboard = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Синхронизация картинок в буфере",
                        "Передавать скопированные изображения (до 6 МБ)",
                        _settings.SyncClipboardImages,
                        val => { _settings.SyncClipboardImages = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Плавающие уведомления справа сверху",
                        "Показывать уведомления с телефона и входящие файлы",
                        _settings.SyncNotifications,
                        val => { _settings.SyncNotifications = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Автокопирование кодов (OTP)",
                        "Сразу копировать одноразовые коды из уведомлений в буфер ПК",
                        _settings.SyncAutoCopyOtp,
                        val => { _settings.SyncAutoCopyOtp = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Приём файлов в DropTray",
                        "Автоматически скачивать входящие файлы и добавлять их на полку",
                        _settings.SyncFiles,
                        val => { _settings.SyncFiles = val; _settingsService.Save(); }));
                    SettingsContentContainer.Children.Add(CreateSettingsFolderRow(
                        "Папка входящих файлов",
                        NiobeSettingsService.GetEffectiveSyncDownloadsFolder(_settings),
                        path => { _settings.SyncDownloadsFolder = path; _settingsService.Save(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("IPHONE · УВЕДОМЛЕНИЯ (BLUETOOTH ANCS)"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Уведомления с iPhone (Bluetooth)",
                        "Приём уведомлений и OTP-кодов с iPhone без установки приложения на iOS",
                        _settings.IphoneAncsEnabled,
                        val =>
                        {
                            _settings.IphoneAncsEnabled = val;
                            _settingsService.Save();
                            ApplyIphoneAncsSettings();
                            RenderSettingsCategory(SETTINGS_CAT_SYNC);
                        }));
                    SettingsContentContainer.Children.Add(CreateIphoneAncsCard());
                    break;

                case SETTINGS_CAT_SYSTEM: // 9: Система и обновления
                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("СИСТЕМА И ЭКРАН"));
                    SettingsContentContainer.Children.Add(CreateSettingsToggleRow(
                        "Автозапуск с Windows", "Запускать Niobe автоматически при входе в систему",
                        _settings.LaunchAtStartup,
                        val => { _settingsService.ApplyStartupRegistry(val); _settingsService.Save(); }));

                    var monitors = Win32.GetMonitors();
                    var monitorChoices = new List<(string Label, int Value)> { ("Основной", 0) };
                    for (int i = 0; i < monitors.Count; i++)
                    {
                        monitorChoices.Add(($"Экран {monitors[i].Index}", monitors[i].Index));
                    }
                    SettingsContentContainer.Children.Add(CreateSettingsChipSelectorRow(
                        "Монитор отображения",
                        "На каком дисплее закреплять Niobe",
                        monitorChoices.ToArray(),
                        _settings.MonitorIndex,
                        val => { _settings.MonitorIndex = val; _settingsService.Save(); ApplySettingsToUI(); }));

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("КОНФИГУРАЦИЯ (ЭКСПОРТ / ИМПОРТ)"));
                    SettingsContentContainer.Children.Add(CreateConfigExportImportCard());

                    SettingsContentContainer.Children.Add(CreateSettingsSectionHeader("ОБНОВЛЕНИЯ NIOBE"));
                    SettingsContentContainer.Children.Add(CreateUpdateSettingsCard());
                    break;
            }
        }

        private UIElement CreateConfigExportImportCard()
        {
            var card = CreateSettingsCardContainer();
            card.Padding = new Thickness(12, 10, 12, 10);
            card.Margin = new Thickness(0, 0, 0, 8);

            var root = new StackPanel();
            root.Children.Add(new TextBlock
            {
                Text = "Перенесите оформление, вкладки, настройки и быстрые кнопки в один JSON-файл. При «Экспорте (поделиться)» ключи Sync, подписка VPN, локальные пути и город автоматически очищаются. 2FA-коды никогда не экспортируются.",
                FontSize = 11,
                Foreground = UiBrushes.Get(Color.FromRgb(160, 160, 174)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 16,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var statusText = new TextBlock
            {
                Text = "",
                FontSize = 10.5,
                Foreground = UiBrushes.Get(Color.FromRgb(48, 209, 88)),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 8, 0, 0)
            };

            void ShowStatus(string msg, bool isError = false)
            {
                statusText.Text = msg;
                statusText.Foreground = UiBrushes.Get(isError ? Color.FromRgb(255, 105, 97) : Color.FromRgb(48, 209, 88));
                statusText.Visibility = Visibility.Visible;
            }

            var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };

            Border MakeBtn(string label, bool primary, Action onClick)
            {
                var btn = new Border
                {
                    Height = 30,
                    Padding = new Thickness(12, 0, 12, 0),
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 8, 4),
                    Background = primary ? UiBrushes.Get(Color.FromRgb(142, 162, 255)) : UiBrushes.Get(Color.FromRgb(24, 24, 30)),
                    BorderBrush = primary ? UiBrushes.Get(Color.FromRgb(142, 162, 255)) : UiBrushes.Get(Color.FromRgb(44, 44, 54)),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = label,
                        FontSize = 11,
                        FontWeight = primary ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = primary ? UiBrushes.Get(Color.FromRgb(10, 10, 13)) : UiBrushes.Get(Color.FromRgb(244, 244, 247)),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                btn.MouseLeftButtonDown += (s, e) => { e.Handled = true; onClick(); };
                return btn;
            }

            btnRow.Children.Add(MakeBtn("Экспорт (поделиться)", false, () =>
            {
                _isFolderDialogOpen = true;
                try
                {
                    var dlg = new SaveFileDialog
                    {
                        Title = "Экспорт пресета Niobe (без личных данных)",
                        Filter = "Конфиг Niobe (*.json)|*.json",
                        FileName = $"niobe-preset-{DateTime.Now:yyyy-MM-dd}.json",
                        DefaultExt = ".json"
                    };
                    bool? res = _settingsWindow != null ? dlg.ShowDialog(_settingsWindow) : dlg.ShowDialog();
                    if (res != true) return;
                    var (ok, msg) = _settingsService.ExportConfigToFile(dlg.FileName, sanitizeForSharing: true, _quickActionsService.Items);
                    ShowStatus(msg, !ok);
                }
                finally { _isFolderDialogOpen = false; }
            }));

            btnRow.Children.Add(MakeBtn("Полный бэкап", false, () =>
            {
                _isFolderDialogOpen = true;
                try
                {
                    var dlg = new SaveFileDialog
                    {
                        Title = "Сохранить полный бэкап Niobe",
                        Filter = "Конфиг Niobe (*.json)|*.json",
                        FileName = $"niobe-backup-{DateTime.Now:yyyy-MM-dd}.json",
                        DefaultExt = ".json"
                    };
                    bool? res = _settingsWindow != null ? dlg.ShowDialog(_settingsWindow) : dlg.ShowDialog();
                    if (res != true) return;
                    var (ok, msg) = _settingsService.ExportConfigToFile(dlg.FileName, sanitizeForSharing: false, _quickActionsService.Items);
                    ShowStatus(msg, !ok);
                }
                finally { _isFolderDialogOpen = false; }
            }));

            btnRow.Children.Add(MakeBtn("Импорт конфига", true, () =>
            {
                _isFolderDialogOpen = true;
                try
                {
                    var dlg = new OpenFileDialog
                    {
                        Title = "Импорт конфигурации Niobe",
                        Filter = "Конфиг Niobe (*.json)|*.json|Все файлы (*.*)|*.*"
                    };
                    bool? res = _settingsWindow != null ? dlg.ShowDialog(_settingsWindow) : dlg.ShowDialog();
                    if (res != true) return;

                    var (ok, msg, importedActions) = _settingsService.ImportConfigFromFile(dlg.FileName);
                    if (!ok)
                    {
                        ShowStatus(msg, true);
                        return;
                    }

                    int addedActions = 0;
                    if (importedActions != null && importedActions.Count > 0)
                    {
                        addedActions = _quickActionsService.ImportItems(importedActions);
                    }

                    _clipboardService.SetMaxEntries(_settings.ClipboardHistoryLimit);
                    HappVpnService.Instance.Configure(_settings.HappExePath, _settings.HappSubscriptionUrl, _settings.HappServers);
                    _musicAutoPauseService.Configure(_settings.EnableMusicAutoPause, _settings.MusicAutoPauseVideoCooldownMs, _settings.MusicAutoPauseSilenceCooldownMs);
                    ApplySyncSettingsAndReconnect();
                    ApplySettingsToUI();
                    RenderActionsTabUI();

                    string finalMsg = addedActions > 0 ? $"{msg} · кнопок: +{addedActions}" : msg;
                    RenderSettingsCategory(_activeSettingsCategory);
                    ShowTemporaryStatus(finalMsg);
                }
                finally { _isFolderDialogOpen = false; }
            }));

            root.Children.Add(btnRow);
            root.Children.Add(statusText);
            card.Child = root;
            return card;
        }

        private UIElement CreateWeatherCitySearchCard()
        {
            var card = CreateSettingsCardContainer();
            card.Padding = new Thickness(12, 10, 12, 10);
            card.Margin = new Thickness(0, 0, 0, 8);

            var root = new StackPanel();
            var currentLabel = new TextBlock
            {
                Text = !string.IsNullOrWhiteSpace(_settings.WeatherCityName)
                    ? $"Выбранный город: {_settings.WeatherCityName}"
                    : "Город не задан вручную (используется автоопределение)",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            currentLabel.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            root.Children.Add(currentLabel);

            var searchRow = new Grid();
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var inputBox = new TextBox
            {
                BorderThickness = new Thickness(1),
                FontSize = 11.5,
                Padding = new Thickness(9, 5, 9, 5),
                Text = _settings.WeatherCityName
            };
            inputBox.SetResourceReference(Control.BackgroundProperty, "ThemeInputBg");
            inputBox.SetResourceReference(Control.BorderBrushProperty, "ThemeInputBorder");
            inputBox.SetResourceReference(Control.ForegroundProperty, "ThemeTextPrimary");
            inputBox.SetResourceReference(TextBox.CaretBrushProperty, "ThemeTextPrimary");
            Grid.SetColumn(inputBox, 0);
            searchRow.Children.Add(inputBox);

            var findBtn = CreateActionChipButton(
                "Найти",
                _userAccentColor,
                Color.FromArgb(40, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                Color.FromArgb(125, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                "Поиск города через Open-Meteo");
            findBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(findBtn, 1);
            searchRow.Children.Add(findBtn);

            var refreshNowBtn = CreateActionChipButton(
                "Обновить",
                Color.FromRgb(244, 244, 248),
                Color.FromRgb(26, 26, 32),
                Color.FromRgb(42, 42, 52),
                "Обновить прогноз сейчас");
            refreshNowBtn.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(refreshNowBtn, 2);
            searchRow.Children.Add(refreshNowBtn);

            root.Children.Add(searchRow);

            var resultsPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            root.Children.Add(resultsPanel);

            async System.Threading.Tasks.Task DoSearch()
            {
                string q = inputBox.Text.Trim();
                resultsPanel.Children.Clear();
                if (q.Length < 2)
                {
                    var minTb = new TextBlock
                    {
                        Text = "Введите минимум 2 символа названия города.",
                        FontSize = 10
                    };
                    minTb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
                    resultsPanel.Children.Add(minTb);
                    return;
                }

                var searchingTb = new TextBlock
                {
                    Text = "Поиск...",
                    FontSize = 10
                };
                searchingTb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
                resultsPanel.Children.Add(searchingTb);

                try
                {
                    var matches = await _weatherService.SearchCitiesAsync(q);
                    resultsPanel.Children.Clear();
                    if (matches.Count == 0)
                    {
                        var emptyTb = new TextBlock
                        {
                            Text = "Города не найдены.",
                            FontSize = 10
                        };
                        emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
                        resultsPanel.Children.Add(emptyTb);
                        return;
                    }

                    foreach (var city in matches)
                    {
                        var capturedCity = city;
                        var itemLabel = new TextBlock
                        {
                            Text = capturedCity.DisplayLabel,
                            FontSize = 11
                        };
                        itemLabel.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
                        var itemBorder = new Border
                        {
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(9, 5, 9, 5),
                            Margin = new Thickness(0, 0, 0, 4),
                            Cursor = Cursors.Hand,
                            Child = itemLabel
                        };
                        itemBorder.SetResourceReference(Border.BackgroundProperty, "ThemeInputBg");
                        itemBorder.SetResourceReference(Border.BorderBrushProperty, "ThemeInputBorder");
                        itemBorder.MouseLeftButtonDown += (s, e) =>
                        {
                            e.Handled = true;
                            _settings.WeatherAutoLocation = false;
                            _settings.WeatherCityName = capturedCity.Name;
                            _settings.WeatherLatitude = capturedCity.Latitude;
                            _settings.WeatherLongitude = capturedCity.Longitude;
                            _settingsService.Save();
                            currentLabel.Text = $"Выбранный город: {capturedCity.Name}";
                            resultsPanel.Children.Clear();
                            RenderSettingsCategory(SETTINGS_CAT_WEATHER);
                            _ = RefreshWeatherAsync(force: true);
                        };
                        resultsPanel.Children.Add(itemBorder);
                    }
                }
                catch (Exception ex)
                {
                    resultsPanel.Children.Clear();
                    resultsPanel.Children.Add(new TextBlock
                    {
                        Text = $"Ошибка поиска: {ex.Message}",
                        FontSize = 10,
                        Foreground = UiBrushes.Get(255, 102, 102)
                    });
                }
            }

            findBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; _ = DoSearch(); };
            inputBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = DoSearch(); } };
            refreshNowBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; _ = RefreshWeatherAsync(force: true); };

            card.Child = root;
            return card;
        }

        private UIElement CreateNotificationSoundControlsCard()
        {
            var stack = new StackPanel();
            string activeKey = NotificationSoundService.NormalizePresetKey(_settings.NotificationSoundPreset);

            var pickerCard = CreateSettingsCardContainer();
            pickerCard.Padding = new Thickness(12, 10, 12, 10);
            var pickerRoot = new StackPanel();

            var titleTb = new TextBlock
            {
                Text = "Мелодия уведомления",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            pickerRoot.Children.Add(titleTb);

            var subTb = new TextBlock
            {
                Text = "Нажмите на любой звук, чтобы сразу послушать и выбрать (системный звук Windows — первый)",
                FontSize = 9.5,
                Margin = new Thickness(0, 1, 0, 8)
            };
            subTb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            pickerRoot.Children.Add(subTb);

            var soundGrid = new System.Windows.Controls.Primitives.UniformGrid
            {
                Columns = 3,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var tiles = new List<(Border Tile, System.Windows.Shapes.Ellipse Dot, TextBlock Label, string Key)>();
            var selBg = UiBrushes.Get(Color.FromArgb(44, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B));
            var selBorder = UiBrushes.Get(_userAccentColor);
            var selDot = UiBrushes.Get(_userAccentColor);

            void ApplyTileVisual(Border tile, System.Windows.Shapes.Ellipse dot, TextBlock lbl, bool isSelected)
            {
                if (isSelected)
                {
                    tile.Background = selBg;
                    tile.BorderBrush = selBorder;
                    dot.Fill = selDot;
                    lbl.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    tile.SetResourceReference(Border.BackgroundProperty, "ThemeInputBg");
                    tile.SetResourceReference(Border.BorderBrushProperty, "ThemeInputBorder");
                    dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ThemeTextMuted");
                    lbl.FontWeight = FontWeights.Normal;
                }
            }

            foreach (var preset in NotificationSoundService.Presets)
            {
                string capturedKey = preset.Key;
                bool isSel = string.Equals(activeKey, capturedKey, StringComparison.OrdinalIgnoreCase);

                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var lbl = new TextBlock
                {
                    Text = preset.Label,
                    FontSize = 10.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");

                var inner = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                inner.Children.Add(dot);
                inner.Children.Add(lbl);

                var tile = new Border
                {
                    Height = 30,
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 5, 5),
                    Cursor = Cursors.Hand,
                    Child = inner
                };
                ApplyTileVisual(tile, dot, lbl, isSel);

                tile.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    activeKey = capturedKey;
                    _settings.NotificationSoundPreset = capturedKey;
                    _settingsService.Save();
                    foreach (var t in tiles)
                    {
                        ApplyTileVisual(t.Tile, t.Dot, t.Label, string.Equals(t.Key, capturedKey, StringComparison.OrdinalIgnoreCase));
                    }
                    NotificationSoundService.PlayPreview(capturedKey, _settings.NotificationSoundVolume, _settings.NotificationCustomSoundPath);
                };

                tiles.Add((tile, dot, lbl, capturedKey));
                soundGrid.Children.Add(tile);
            }

            pickerRoot.Children.Add(soundGrid);
            pickerCard.Child = pickerRoot;
            stack.Children.Add(pickerCard);

            stack.Children.Add(CreateSettingsSliderRow(
                "Громкость уведомлений",
                "Уровень громкости звука уведомлений (10% – 100%)",
                10, 100, Math.Round(Math.Clamp(_settings.NotificationSoundVolume, 0.1, 1.0) * 100.0),
                v => $"{Math.Round(v):0}%",
                v =>
                {
                    _settings.NotificationSoundVolume = Math.Round(v) / 100.0;
                    _settingsService.Save();
                }));

            var actionRow = CreateSettingsCardContainer();
            actionRow.Margin = new Thickness(0, 0, 0, 8);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string customName = !string.IsNullOrWhiteSpace(_settings.NotificationCustomSoundPath) && File.Exists(_settings.NotificationCustomSoundPath)
                ? Path.GetFileName(_settings.NotificationCustomSoundPath)
                : "Файл MP3/WAV не выбран";
            var pathInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var soundTitleTb = new TextBlock
            {
                Text = "Свой файл и тест",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            soundTitleTb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            pathInfo.Children.Add(soundTitleTb);
            var customFileText = new TextBlock
            {
                Text = customName,
                FontSize = 9.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            customFileText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            pathInfo.Children.Add(customFileText);
            Grid.SetColumn(pathInfo, 0);
            grid.Children.Add(pathInfo);

            var pickBtn = CreateActionChipButton(
                "Выбрать файл",
                Color.FromRgb(244, 244, 248),
                Color.FromRgb(26, 26, 32),
                Color.FromRgb(42, 42, 52),
                "Выбрать свой файл .mp3 или .wav");
            pickBtn.Margin = new Thickness(8, 0, 0, 0);
            pickBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                var dlg = new OpenFileDialog
                {
                    Title = "Выберите звук уведомления (MP3 / WAV)",
                    Filter = "Аудио (*.mp3;*.wav)|*.mp3;*.wav|Все файлы (*.*)|*.*",
                    Multiselect = false
                };
                if ((_settingsWindow != null && _settingsWindow.IsLoaded ? dlg.ShowDialog(_settingsWindow) : dlg.ShowDialog()) == true)
                {
                    _settings.NotificationCustomSoundPath = dlg.FileName;
                    _settings.NotificationSoundPreset = "Custom";
                    _settingsService.Save();
                    customFileText.Text = Path.GetFileName(dlg.FileName);
                    RenderSettingsCategory(SETTINGS_CAT_NOTIFS);
                    NotificationSoundService.PlayPreview("Custom", _settings.NotificationSoundVolume, dlg.FileName);
                }
            };
            Grid.SetColumn(pickBtn, 1);
            grid.Children.Add(pickBtn);

            var testBtn = CreateActionChipButton(
                "Прослушать",
                _userAccentColor,
                Color.FromArgb(40, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                Color.FromArgb(125, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                "Проиграть выбранный звук уведомления");
            testBtn.Margin = new Thickness(6, 0, 0, 0);
            testBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                NotificationSoundService.PlayPreview(_settings.NotificationSoundPreset, _settings.NotificationSoundVolume, _settings.NotificationCustomSoundPath);
            };
            Grid.SetColumn(testBtn, 2);
            grid.Children.Add(testBtn);

            actionRow.Child = grid;
            stack.Children.Add(actionRow);
            return stack;
        }

        private UIElement CreateTimerSoundControlsCard()
        {
            var stack = new StackPanel();
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);

            stack.Children.Add(CreateSettingsChipSelectorRow(
                "Мелодия сигнала",
                "Выберите пресет или свой WAV-файл",
                TimerSoundService.Presets,
                _settings.TimerSoundPreset,
                val =>
                {
                    _settings.TimerSoundPreset = val;
                    _settingsService.Save();
                    TimerSoundService.PlayPreview(val, _settings.TimerSoundVolume, 1, _settings.TimerCustomSoundPath);
                }));

            stack.Children.Add(CreateSettingsSliderRow(
                "Громкость сигнала",
                "Уровень громкости звонка таймера (10% – 100%)",
                10, 100, Math.Round(Math.Clamp(_settings.TimerSoundVolume, 0.1, 1.0) * 100.0),
                v => $"{Math.Round(v):0}%",
                v =>
                {
                    _settings.TimerSoundVolume = Math.Round(v) / 100.0;
                    _settingsService.Save();
                }));

            stack.Children.Add(CreateSettingsChipSelectorRow(
                "Повторы сигнала",
                "Сколько раз проиграть мелодию по окончании таймера",
                new[]
                {
                    ("1×", 1),
                    ("2×", 2),
                    ("3×", 3)
                },
                Math.Clamp(_settings.TimerSoundRepeat, 1, 3),
                val => { _settings.TimerSoundRepeat = val; _settingsService.Save(); }));

            var actionRow = CreateSettingsCardContainer();
            actionRow.Margin = new Thickness(0, 0, 0, 8);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string customName = !string.IsNullOrWhiteSpace(_settings.TimerCustomSoundPath) && File.Exists(_settings.TimerCustomSoundPath)
                ? Path.GetFileName(_settings.TimerCustomSoundPath)
                : "Файл WAV не выбран";
            var pathInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var soundTitleTb = new TextBlock
            {
                Text = "Свой WAV и тест",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            soundTitleTb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            pathInfo.Children.Add(soundTitleTb);
            var customFileText = new TextBlock
            {
                Text = customName,
                FontSize = 9.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            customFileText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            pathInfo.Children.Add(customFileText);
            Grid.SetColumn(pathInfo, 0);
            grid.Children.Add(pathInfo);

            var pickBtn = CreateActionChipButton(
                "Выбрать WAV",
                Color.FromRgb(244, 244, 248),
                Color.FromRgb(26, 26, 32),
                Color.FromRgb(42, 42, 52),
                "Выбрать свой файл .wav");
            pickBtn.Margin = new Thickness(8, 0, 0, 0);
            pickBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                var dlg = new OpenFileDialog
                {
                    Title = "Выберите звуковой файл WAV",
                    Filter = "Аудио WAV (*.wav)|*.wav",
                    Multiselect = false
                };
                if ((_settingsWindow != null && _settingsWindow.IsLoaded ? dlg.ShowDialog(_settingsWindow) : dlg.ShowDialog()) == true)
                {
                    _settings.TimerCustomSoundPath = dlg.FileName;
                    _settings.TimerSoundPreset = "Custom";
                    _settingsService.Save();
                    customFileText.Text = Path.GetFileName(dlg.FileName);
                    RenderSettingsCategory(SETTINGS_CAT_TIMER);
                    TimerSoundService.PlayPreview("Custom", _settings.TimerSoundVolume, 1, dlg.FileName);
                }
            };
            Grid.SetColumn(pickBtn, 1);
            grid.Children.Add(pickBtn);

            var testBtn = CreateActionChipButton(
                "Прослушать",
                _userAccentColor,
                Color.FromArgb(40, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                Color.FromArgb(125, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                "Проиграть выбранный сигнал таймера");
            testBtn.Margin = new Thickness(6, 0, 0, 0);
            testBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                TimerSoundService.PlayPreview(_settings.TimerSoundPreset, _settings.TimerSoundVolume, _settings.TimerSoundRepeat, _settings.TimerCustomSoundPath);
            };
            Grid.SetColumn(testBtn, 2);
            grid.Children.Add(testBtn);

            actionRow.Child = grid;
            stack.Children.Add(actionRow);
            return stack;
        }

        private void ApplyMainFooterClockStyle(ThemePalette theme, Color readableAccent)
        {
            _clockTimer.Interval = TimeSpan.FromSeconds((_settings.MainClockShowSeconds || _pcShutdownTargetUtc.HasValue) ? 1 : 2);
            if (MainFooterClockBorder == null || MainFooterClockTimeText == null || MainFooterClockDateText == null)
                return;

            MainFooterClockBorder.Visibility = _settings.ShowMainClock ? Visibility.Visible : Visibility.Collapsed;
            MainFooterClockDateText.Visibility = _settings.MainClockShowDate ? Visibility.Visible : Visibility.Collapsed;

            double fontSize = Math.Clamp(_settings.MainClockFontSize, 10.0, 15.0);
            MainFooterClockTimeText.FontSize = fontSize;
            MainFooterClockDateText.FontSize = Math.Max(9.5, fontSize - 1.0);

            string style = string.IsNullOrWhiteSpace(_settings.MainClockStyle) ? "Pill" : _settings.MainClockStyle;
            if (string.Equals(style, "Plain", StringComparison.OrdinalIgnoreCase))
            {
                MainFooterClockBorder.Background = Brushes.Transparent;
                MainFooterClockBorder.BorderBrush = Brushes.Transparent;
                MainFooterClockBorder.Padding = new Thickness(4, 0, 4, 0);
                MainFooterClockTimeText.Foreground = UiBrushes.Get(theme.TextPrimary);
            }
            else if (string.Equals(style, "Accent", StringComparison.OrdinalIgnoreCase))
            {
                MainFooterClockBorder.Background = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)28 : (byte)36, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B));
                MainFooterClockBorder.BorderBrush = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)95 : (byte)115, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B));
                MainFooterClockBorder.Padding = new Thickness(9, 2, 9, 2);
                MainFooterClockTimeText.Foreground = UiBrushes.Get(readableAccent);
            }
            else
            {
                MainFooterClockBorder.SetResourceReference(Border.BackgroundProperty, "ThemeInnerBg");
                MainFooterClockBorder.SetResourceReference(Border.BorderBrushProperty, "ThemeCardBorder");
                MainFooterClockBorder.Padding = new Thickness(8, 2, 8, 2);
                MainFooterClockTimeText.Foreground = UiBrushes.Get(theme.TextPrimary);
            }

            _lastMainClockTime = "";
            _lastMainClockDate = "";
            UpdateClock();
        }

        private void ApplyWindowAndPanelDimensions()
        {
            double scale = Math.Clamp(_settings.IslandScale, 0.80, 1.30);
            double panelW = _settings.ExpandedWidth;
            double panelH = _settings.ExpandedHeight;

            double targetWinW = Math.Max(780, Math.Ceiling((panelW + 50) * scale) + 30);
            double targetWinH = Math.Max(460, Math.Ceiling((panelH + 46) * scale) + 30);

            if (Math.Abs(Width - targetWinW) > 0.5) Width = targetWinW;
            if (Math.Abs(Height - targetWinH) > 0.5) Height = targetWinH;

            if (_isExpanded && PillBorder != null)
            {
                PillBorder.BeginAnimation(WidthProperty, null);
                PillBorder.BeginAnimation(HeightProperty, null);
                PillBorder.Width = panelW;
                PillBorder.Height = panelH;
            }

            if (SourcesMixerModalBorder != null)
            {
                SourcesMixerModalBorder.Width = Math.Min(640, _settings.ExpandedWidth - 44);
                SourcesMixerModalBorder.Height = Math.Min(360, _settings.ExpandedHeight - 28);
            }
        }

        private FrameworkElement? ResolveMainBlockElement(string id) => id switch
        {
            "player" => PlayerCardBorder,
            "volume" => VolumeCardBorder,
            "tiles" => QuickTilesGrid,
            "vpn" => HappVpnCard,
            _ => null
        };

        private static void PlaceBlockInColumn(FrameworkElement el, Grid targetCol, int row)
        {
            if (el.Parent is Panel oldParent && oldParent != targetCol)
            {
                oldParent.Children.Remove(el);
            }
            if (!targetCol.Children.Contains(el))
            {
                targetCol.Children.Add(el);
            }
            Grid.SetRow(el, row);
            Grid.SetColumn(el, 0);
            el.HorizontalAlignment = HorizontalAlignment.Stretch;
            el.VerticalAlignment = VerticalAlignment.Stretch;
        }

        private static double GetBlockMinHeight(string id) => id switch
        {
            "player" => 106.0,
            "volume" => 84.0,
            "tiles" => 92.0,
            "vpn" => 90.0,
            _ => 80.0
        };

        private static bool ApplyColumnRowSizing(
            string topId,
            FrameworkElement? topEl,
            string botId,
            FrameworkElement? botEl,
            RowDefinition? row0,
            RowDefinition? row1,
            double topSplit)
        {
            bool topVis = topEl != null && topEl.Visibility == Visibility.Visible;
            bool botVis = botEl != null && botEl.Visibility == Visibility.Visible;

            if (row0 != null && row1 != null)
            {
                if (topVis && botVis)
                {
                    row0.MinHeight = GetBlockMinHeight(topId);
                    row1.MinHeight = GetBlockMinHeight(botId);
                    row0.Height = new GridLength(topSplit, GridUnitType.Star);
                    row1.Height = new GridLength(1.0 - topSplit, GridUnitType.Star);
                    topEl!.Margin = new Thickness(0);
                    botEl!.Margin = new Thickness(0, 8, 0, 0);
                }
                else if (topVis)
                {
                    row0.MinHeight = 0;
                    row1.MinHeight = 0;
                    row0.Height = new GridLength(1.0, GridUnitType.Star);
                    row1.Height = new GridLength(0);
                    topEl!.Margin = new Thickness(0);
                }
                else if (botVis)
                {
                    row0.MinHeight = 0;
                    row1.MinHeight = 0;
                    row0.Height = new GridLength(0);
                    row1.Height = new GridLength(1.0, GridUnitType.Star);
                    botEl!.Margin = new Thickness(0);
                }
                else
                {
                    row0.MinHeight = 0;
                    row1.MinHeight = 0;
                }
            }

            return topVis || botVis;
        }

        private void ApplyMainLayoutToUI()
        {
            if (QuickTilesGrid == null || HappVpnCard == null || RightColumnGrid == null || LeftColumnGrid == null ||
                PlayerCardBorder == null || VolumeCardBorder == null)
                return;

            PlayerCardBorder.Visibility = Visibility.Visible;
            VolumeCardBorder.Visibility = Visibility.Visible;
            QuickTilesGrid.Visibility = _settings.ShowQuickTiles ? Visibility.Visible : Visibility.Collapsed;
            HappVpnCard.Visibility = _settings.ShowHappVpn ? Visibility.Visible : Visibility.Collapsed;

            var order = _settings.MainBlockOrder;
            string ltId = order.Count > 0 ? order[0] : "player";
            string rtId = order.Count > 1 ? order[1] : "tiles";
            string lbId = order.Count > 2 ? order[2] : "volume";
            string rbId = order.Count > 3 ? order[3] : "vpn";

            var leftTop = ResolveMainBlockElement(ltId) ?? PlayerCardBorder;
            var rightTop = ResolveMainBlockElement(rtId) ?? QuickTilesGrid;
            var leftBot = ResolveMainBlockElement(lbId) ?? VolumeCardBorder;
            var rightBot = ResolveMainBlockElement(rbId) ?? HappVpnCard;

            PlaceBlockInColumn(leftTop, LeftColumnGrid, 0);
            PlaceBlockInColumn(leftBot, LeftColumnGrid, 1);
            PlaceBlockInColumn(rightTop, RightColumnGrid, 0);
            PlaceBlockInColumn(rightBot, RightColumnGrid, 1);

            bool hasLeft = ApplyColumnRowSizing(ltId, leftTop, lbId, leftBot, LeftRow0, LeftRow1, _settings.LeftRowSplit);
            bool hasRight = ApplyColumnRowSizing(rtId, rightTop, rbId, rightBot, RightRow0, RightRow1, _settings.RightRowSplit);

            if (hasLeft && hasRight)
            {
                if (MainCol0 != null)
                {
                    MainCol0.MinWidth = 210;
                    MainCol0.Width = new GridLength(_settings.MainColumnSplit, GridUnitType.Star);
                }
                if (MainCol1 != null)
                {
                    MainCol1.MinWidth = 210;
                    MainCol1.Width = new GridLength(1.0 - _settings.MainColumnSplit, GridUnitType.Star);
                }
                LeftColumnGrid.Visibility = Visibility.Visible;
                RightColumnGrid.Visibility = Visibility.Visible;
                Grid.SetColumn(LeftColumnGrid, 0);
                Grid.SetColumn(RightColumnGrid, 1);
                LeftColumnGrid.Margin = new Thickness(0, 0, 10, 0);
                RightColumnGrid.Margin = new Thickness(0);
            }
            else if (hasLeft)
            {
                if (MainCol0 != null) { MainCol0.MinWidth = 0; MainCol0.Width = new GridLength(1.0, GridUnitType.Star); }
                if (MainCol1 != null) { MainCol1.MinWidth = 0; MainCol1.Width = new GridLength(0); }
                LeftColumnGrid.Visibility = Visibility.Visible;
                RightColumnGrid.Visibility = Visibility.Collapsed;
                Grid.SetColumn(LeftColumnGrid, 0);
                LeftColumnGrid.Margin = new Thickness(0);
            }
            else if (hasRight)
            {
                if (MainCol0 != null) { MainCol0.MinWidth = 0; MainCol0.Width = new GridLength(0); }
                if (MainCol1 != null) { MainCol1.MinWidth = 0; MainCol1.Width = new GridLength(1.0, GridUnitType.Star); }
                LeftColumnGrid.Visibility = Visibility.Collapsed;
                RightColumnGrid.Visibility = Visibility.Visible;
                Grid.SetColumn(RightColumnGrid, 1);
                RightColumnGrid.Margin = new Thickness(0);
            }

            ApplyQuickTilesLayout();
            _expandedTitleMarqueeDebounceTimer.Start();
        }

        private void PlayerCardBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double h = e.NewSize.Height;
            double w = e.NewSize.Width;
            if (h <= 0 || w <= 0 || PlayerCoverBox == null || PlayPauseButton == null) return;

            if (h >= 174)
            {
                PlayerCardBorder.Padding = new Thickness(14, 10, 14, 12);
                PlayerCoverBox.Width = 76;
                PlayerCoverBox.Height = 76;
                PlayerCoverBox.CornerRadius = new CornerRadius(13);
                ExpandedAppSource.Visibility = Visibility.Visible;
                ExpandedTitle.FontSize = w < 260 ? 13.5 : 15.5;
                ExpandedArtist.FontSize = w < 260 ? 11.5 : 12.5;
                PlayerMetaStack.Margin = new Thickness(14, 0, 0, 0);
                PlayerTimelineGrid.Margin = new Thickness(0, 8, 0, 0);
                PlayerProgressContainer.Height = 16;
                CurrentTimeText.FontSize = 10;
                RemainingTimeText.FontSize = 10;
                PlayerControlsPanel.Margin = new Thickness(0, 6, 0, 0);
                PlayPauseButton.Width = 38;
                PlayPauseButton.Height = 38;
                PlayPauseIconBox.Width = 15;
                PlayPauseIconBox.Height = 15;
                PrevTrackBtn.Width = PrevTrackBtn.Height = 32;
                NextTrackBtn.Width = NextTrackBtn.Height = 32;
                PrevTrackBtn.Margin = new Thickness(0, 0, 16, 0);
                NextTrackBtn.Margin = new Thickness(16, 0, 0, 0);
            }
            else if (h >= 132)
            {
                double coverSize = Math.Clamp(h - 96, 44, 64);
                PlayerCardBorder.Padding = new Thickness(12, 6, 12, 6);
                PlayerCoverBox.Width = coverSize;
                PlayerCoverBox.Height = coverSize;
                PlayerCoverBox.CornerRadius = new CornerRadius(10);
                ExpandedAppSource.Visibility = h >= 150 ? Visibility.Visible : Visibility.Collapsed;
                ExpandedTitle.FontSize = w < 250 ? 12.5 : 14.0;
                ExpandedArtist.FontSize = 11.0;
                PlayerMetaStack.Margin = new Thickness(10, 0, 0, 0);
                PlayerTimelineGrid.Margin = new Thickness(0, 4, 0, 0);
                PlayerProgressContainer.Height = 11;
                CurrentTimeText.FontSize = 9.5;
                RemainingTimeText.FontSize = 9.5;
                PlayerControlsPanel.Margin = new Thickness(0, 4, 0, 0);
                PlayPauseButton.Width = 32;
                PlayPauseButton.Height = 32;
                PlayPauseIconBox.Width = 13;
                PlayPauseIconBox.Height = 13;
                PrevTrackBtn.Width = PrevTrackBtn.Height = 28;
                NextTrackBtn.Width = NextTrackBtn.Height = 28;
                PrevTrackBtn.Margin = new Thickness(0, 0, 12, 0);
                NextTrackBtn.Margin = new Thickness(12, 0, 0, 0);
            }
            else
            {
                PlayerCardBorder.Padding = new Thickness(10, 4, 10, 4);
                PlayerCoverBox.Width = 36;
                PlayerCoverBox.Height = 36;
                PlayerCoverBox.CornerRadius = new CornerRadius(9);
                ExpandedAppSource.Visibility = Visibility.Collapsed;
                ExpandedTitle.FontSize = 12.5;
                ExpandedArtist.FontSize = 10.5;
                PlayerMetaStack.Margin = new Thickness(9, 0, 0, 0);
                PlayerTimelineGrid.Margin = new Thickness(0, 2, 0, 0);
                PlayerProgressContainer.Height = 8;
                CurrentTimeText.FontSize = 9;
                RemainingTimeText.FontSize = 9;
                PlayerControlsPanel.Margin = new Thickness(0, 2, 0, 0);
                PlayPauseButton.Width = 26;
                PlayPauseButton.Height = 26;
                PlayPauseIconBox.Width = 11;
                PlayPauseIconBox.Height = 11;
                PrevTrackBtn.Width = PrevTrackBtn.Height = 24;
                NextTrackBtn.Width = NextTrackBtn.Height = 24;
                PrevTrackBtn.Margin = new Thickness(0, 0, 10, 0);
                NextTrackBtn.Margin = new Thickness(10, 0, 0, 0);
            }

            _expandedTitleMarqueeDebounceTimer.Start();
        }

        private void VolumeCardBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = e.NewSize.Width;
            double h = e.NewSize.Height;
            if (w <= 0 || h <= 0 || Vol0ColLabel == null) return;

            double labelW, pctW, btnW;
            bool showMuteText;
            string sourcesLabel;

            if (w < 265)
            {
                labelW = 64; pctW = 30; btnW = 74;
                showMuteText = false;
                sourcesLabel = "МИКШЕР";
            }
            else if (w < 325)
            {
                labelW = 78; pctW = 34; btnW = 86;
                showMuteText = true;
                sourcesLabel = "МИКШЕР";
            }
            else
            {
                labelW = 96; pctW = 38; btnW = 102;
                showMuteText = true;
                sourcesLabel = "ИСТОЧНИКИ";
            }

            Vol0ColLabel.Width = Vol1ColLabel.Width = Vol2ColLabel.Width = new GridLength(labelW);
            Vol0ColPct.Width = Vol1ColPct.Width = Vol2ColPct.Width = new GridLength(pctW);
            Vol0ColBtn.Width = Vol1ColBtn.Width = Vol2ColBtn.Width = new GridLength(btnW);

            MusicVolumeMuteLabel.Visibility = showMuteText ? Visibility.Visible : Visibility.Collapsed;
            PinnedVolumeMuteLabel.Visibility = showMuteText ? Visibility.Visible : Visibility.Collapsed;
            AudioDeviceText.Text = sourcesLabel;

            bool compactH = h < 104;
            double rowGap = compactH ? 3 : 7;
            double pillH = compactH ? 20 : 24;
            VolumeCardBorder.Padding = compactH ? new Thickness(10, 5, 10, 5) : new Thickness(12, 8, 12, 8);
            VolRow1.Margin = new Thickness(0, rowGap, 0, 0);
            PinnedVolumeRow.Margin = new Thickness(0, rowGap, 0, 0);
            PinnedVolumePlaceholder.Margin = new Thickness(0, rowGap, 0, 0);
            MusicVolumeMuteBorder.Height = pillH;
            SourcesButtonBorder.Height = pillH;
            PinnedVolumeMuteBorder.Height = pillH;
            PinnedVolumeUnpinBorder.Height = pillH;
            PinnedVolumePlaceholder.Height = pillH;
        }

        private void QuickTilesGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = e.NewSize.Width;
            double h = e.NewSize.Height;
            if (w <= 0 || h <= 0) return;

            bool compactFont = w < 260 || h < 120;
            double fs = compactFont ? 10.5 : 11.5;
            double minH = h < 110 ? 25 : 28;

            var tileTexts = new[] { TileCropText, TileFullScreenText, TileOcrText, TileQrText, RecordTileText, TileCommandText };
            foreach (var tb in tileTexts)
            {
                if (tb != null) tb.FontSize = fs;
            }

            var tileBtns = new[] { TileCropBtn, TileFullScreenBtn, TileOcrBtn, TileQrBtn, RecordTileButton, TileCommandBtn };
            foreach (var btn in tileBtns)
            {
                if (btn != null) btn.MinHeight = minH;
            }
        }

        private void HappVpnCard_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = e.NewSize.Width;
            double h = e.NewSize.Height;
            if (w <= 0 || h <= 0 || VpnToggleCol == null || VpnToggleButton == null) return;

            bool compact = h < 110 || w < 250;
            double btnSize = compact ? 44 : 56;
            HappVpnCard.Padding = compact ? new Thickness(8, 5, 8, 5) : new Thickness(10, 8, 10, 8);
            VpnToggleCol.Width = new GridLength(compact ? 58 : 74);
            VpnToggleButton.Width = btnSize;
            VpnToggleButton.Height = btnSize;
            VpnButtonGlowRing.Width = btnSize;
            VpnButtonGlowRing.Height = btnSize;
            VpnButtonGlowRing.CornerRadius = new CornerRadius(btnSize / 2.0);
            if (VpnPowerIconBox != null)
            {
                double iconSize = compact ? 19 : 24;
                VpnPowerIconBox.Width = iconSize;
                VpnPowerIconBox.Height = iconSize;
            }
        }

        private void ApplyQuickTilesLayout()
        {
            var tileMap = new Dictionary<string, Button?>(StringComparer.OrdinalIgnoreCase)
            {
                ["crop"] = TileCropBtn,
                ["fullscreen"] = TileFullScreenBtn,
                ["ocr"] = TileOcrBtn,
                ["qr"] = TileQrBtn,
                ["record"] = RecordTileButton,
                ["command"] = TileCommandBtn
            };

            var visibleTiles = new List<Button>();
            var hiddenSet = new HashSet<string>(_settings.HiddenQuickTiles, StringComparer.OrdinalIgnoreCase);

            foreach (string id in _settings.QuickTileOrder)
            {
                if (!tileMap.TryGetValue(id, out var btn) || btn == null) continue;
                if (hiddenSet.Contains(id))
                {
                    btn.Visibility = Visibility.Collapsed;
                    Grid.SetColumnSpan(btn, 1);
                }
                else
                {
                    btn.Visibility = Visibility.Visible;
                    visibleTiles.Add(btn);
                }
            }

            int count = visibleTiles.Count;
            int totalRows = (count + 1) / 2;
            var rowDefs = new[] { TileRow0, TileRow1, TileRow2 };
            for (int r = 0; r < rowDefs.Length; r++)
            {
                if (rowDefs[r] != null)
                {
                    rowDefs[r]!.Height = r < totalRows ? new GridLength(1.0, GridUnitType.Star) : new GridLength(0);
                }
            }
            if (TileGap0 != null) TileGap0.Height = totalRows >= 2 ? new GridLength(6) : new GridLength(0);
            if (TileGap1 != null) TileGap1.Height = totalRows >= 3 ? new GridLength(6) : new GridLength(0);

            for (int i = 0; i < count; i++)
            {
                var btn = visibleTiles[i];
                int row = i / 2;
                int col = i % 2;
                bool isLastOdd = (i == count - 1) && (count % 2 == 1);

                btn.Height = double.NaN;
                btn.MinHeight = (QuickTilesGrid != null && QuickTilesGrid.ActualHeight > 0 && QuickTilesGrid.ActualHeight < 110) ? 25 : 28;
                btn.MaxHeight = _settings.QuickTileHeight;

                Grid.SetRow(btn, row * 2);
                Grid.SetColumn(btn, col);
                Grid.SetColumnSpan(btn, isLastOdd ? 2 : 1);

                double left = col == 0 ? 0 : 3;
                double right = (col == 1 || isLastOdd) ? 0 : 3;
                btn.Margin = new Thickness(left, 0, right, 0);
            }
        }

        private UIElement CreateMicDeviceSelectorRow()
        {
            var card = CreateSettingsCardContainer();
            var devices = ScreenRecorderService.GetCaptureDevices();

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Устройство ввода (микрофон)",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            stack.Children.Add(new TextBlock
            {
                Text = "Выберите микрофон, который будет записываться вместе с видео",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(126, 126, 142),
                Margin = new Thickness(0, 0, 0, 7)
            });

            var optionsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
            var items = new List<(string Id, string Label)> { ("", "По умолчанию") };
            foreach (var d in devices)
            {
                string shortName = d.Name.Length > 26 ? d.Name.Substring(0, 26).TrimEnd() + "…" : d.Name;
                items.Add((d.Id, shortName));
            }

            var selBg = UiBrushes.Get(38, 42, 62);
            var unselBg = UiBrushes.Get(26, 26, 34);
            var selBorder = UiBrushes.Get(_userAccentColor);
            var unselBorder = UiBrushes.Get(42, 42, 54);
            var unselFg = UiBrushes.Get(166, 166, 182);

            var chipRefs = new List<(Border Border, TextBlock Label, string Id)>();

            foreach (var item in items)
            {
                bool active = string.Equals(_settings.RecordMicDeviceId ?? "", item.Id, StringComparison.OrdinalIgnoreCase);
                var b = new Border
                {
                    Height = 24,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 5, 5),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Background = active ? selBg : unselBg,
                    BorderBrush = active ? selBorder : unselBorder,
                    ToolTip = item.Id == "" ? "Системный микрофон по умолчанию" : devices.Find(d => d.Id == item.Id).Name
                };
                var lbl = new TextBlock
                {
                    Text = item.Label,
                    FontSize = 10,
                    Foreground = active ? Brushes.White : unselFg,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                b.Child = lbl;
                chipRefs.Add((b, lbl, item.Id));

                string capturedId = item.Id;
                b.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _settings.RecordMicDeviceId = capturedId;
                    _settingsService.Save();
                    foreach (var c in chipRefs)
                    {
                        bool isSel = string.Equals(c.Id, capturedId, StringComparison.OrdinalIgnoreCase);
                        c.Border.Background = isSel ? selBg : unselBg;
                        c.Border.BorderBrush = isSel ? selBorder : unselBorder;
                        c.Label.Foreground = isSel ? Brushes.White : unselFg;
                        c.Label.FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal;
                    }
                };
                optionsPanel.Children.Add(b);
            }

            stack.Children.Add(optionsPanel);
            card.Child = stack;
            return card;
        }

        private UIElement CreateBlockLayoutBuilderCard(
            out Action<Slider, TextBlock> bindColSlider,
            out Action<Slider, TextBlock> bindLeftSlider,
            out Action<Slider, TextBlock> bindRightSlider)
        {
            Slider? colSliderRef = null; TextBlock? colBadgeRef = null;
            Slider? leftSliderRef = null; TextBlock? leftBadgeRef = null;
            Slider? rightSliderRef = null; TextBlock? rightBadgeRef = null;

            bindColSlider = (s, b) => { colSliderRef = s; colBadgeRef = b; };
            bindLeftSlider = (s, b) => { leftSliderRef = s; leftBadgeRef = b; };
            bindRightSlider = (s, b) => { rightSliderRef = s; rightBadgeRef = b; };

            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();

            // 3x3 interactive stage: Col0 (left blocks) | Col1 (vertical splitter) | Col2 (right blocks)
            var stage = new Grid { Height = 152, Margin = new Thickness(0, 0, 0, 8), Background = Brushes.Transparent };
            var col0Def = new ColumnDefinition { Width = new GridLength(_settings.MainColumnSplit, GridUnitType.Star) };
            var colSplitDef = new ColumnDefinition { Width = new GridLength(10) };
            var col1Def = new ColumnDefinition { Width = new GridLength(1.0 - _settings.MainColumnSplit, GridUnitType.Star) };
            stage.ColumnDefinitions.Add(col0Def);
            stage.ColumnDefinitions.Add(colSplitDef);
            stage.ColumnDefinitions.Add(col1Def);

            var leftGrid = new Grid();
            var lRow0Def = new RowDefinition { Height = new GridLength(_settings.LeftRowSplit, GridUnitType.Star) };
            var lSplitDef = new RowDefinition { Height = new GridLength(10) };
            var lRow1Def = new RowDefinition { Height = new GridLength(1.0 - _settings.LeftRowSplit, GridUnitType.Star) };
            leftGrid.RowDefinitions.Add(lRow0Def);
            leftGrid.RowDefinitions.Add(lSplitDef);
            leftGrid.RowDefinitions.Add(lRow1Def);
            Grid.SetColumn(leftGrid, 0);
            stage.Children.Add(leftGrid);

            var rightGrid = new Grid();
            var rRow0Def = new RowDefinition { Height = new GridLength(_settings.RightRowSplit, GridUnitType.Star) };
            var rSplitDef = new RowDefinition { Height = new GridLength(10) };
            var rRow1Def = new RowDefinition { Height = new GridLength(1.0 - _settings.RightRowSplit, GridUnitType.Star) };
            rightGrid.RowDefinitions.Add(rRow0Def);
            rightGrid.RowDefinitions.Add(rSplitDef);
            rightGrid.RowDefinitions.Add(rRow1Def);
            Grid.SetColumn(rightGrid, 2);
            stage.Children.Add(rightGrid);

            (string Icon, string Label, Color Tint, bool Visible) DescribeBlock(string id) => id switch
            {
                "player" => ("\uEC4F", "Медиаплеер", Color.FromRgb(142, 162, 255), true),
                "volume" => ("\uE995", "Громкость", Color.FromRgb(90, 200, 250), true),
                "tiles" => ("\uE80A", "Плитки", Color.FromRgb(191, 90, 242), _settings.ShowQuickTiles),
                "vpn" => ("\uE83D", "HAPP VPN", Color.FromRgb(48, 209, 88), _settings.ShowHappVpn),
                _ => ("\uE80A", id, Colors.White, true)
            };

            var normalSlotBg = UiBrushes.Get(14, 14, 19);
            var normalSlotBorder = UiBrushes.Get(40, 40, 56);
            var activeSlotBorder = UiBrushes.Get(_userAccentColor);
            var splitIdleBrush = UiBrushes.Get(52, 52, 70);
            var splitHotBrush = UiBrushes.Get(_userAccentColor);

            var slots = new List<(int Index, Border Card, TextBlock SizeBadge, bool Visible)>(4);

            for (int i = 0; i < 4; i++)
            {
                string id = i < _settings.MainBlockOrder.Count ? _settings.MainBlockOrder[i] : NiobeSettingsService.DefaultMainBlockOrder[i];
                var info = DescribeBlock(id);

                var sizeBadge = new TextBlock
                {
                    FontSize = 9,
                    Foreground = UiBrushes.Get(134, 134, 152),
                    HorizontalAlignment = HorizontalAlignment.Center
                };

                var labelStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                titleRow.Children.Add(new TextBlock
                {
                    Text = info.Icon,
                    FontFamily = UiBrushes.FluentIconFont,
                    FontSize = 11.5,
                    Foreground = UiBrushes.Get(info.Tint),
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                titleRow.Children.Add(new TextBlock
                {
                    Text = info.Visible ? info.Label : $"{info.Label} (скрыт)",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = info.Visible ? UiBrushes.Get(228, 228, 240) : UiBrushes.Get(120, 120, 138),
                    VerticalAlignment = VerticalAlignment.Center
                });
                labelStack.Children.Add(titleRow);
                labelStack.Children.Add(sizeBadge);

                var miniCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = normalSlotBg,
                    BorderBrush = normalSlotBorder,
                    BorderThickness = new Thickness(1),
                    Opacity = info.Visible ? 1.0 : 0.45,
                    Padding = new Thickness(6, 4, 6, 4),
                    Cursor = Cursors.SizeAll,
                    ToolTip = "Перетащите на другой блок, чтобы поменять местами",
                    Child = labelStack
                };

                Grid parentCol = (i % 2 == 0) ? leftGrid : rightGrid;
                int targetRow = (i < 2) ? 0 : 2;
                Grid.SetRow(miniCard, targetRow);
                parentCol.Children.Add(miniCard);
                slots.Add((i, miniCard, sizeBadge, info.Visible));
            }

            void RefreshPreviewVisuals()
            {
                col0Def.Width = new GridLength(_settings.MainColumnSplit, GridUnitType.Star);
                col1Def.Width = new GridLength(1.0 - _settings.MainColumnSplit, GridUnitType.Star);
                lRow0Def.Height = new GridLength(_settings.LeftRowSplit, GridUnitType.Star);
                lRow1Def.Height = new GridLength(1.0 - _settings.LeftRowSplit, GridUnitType.Star);
                rRow0Def.Height = new GridLength(_settings.RightRowSplit, GridUnitType.Star);
                rRow1Def.Height = new GridLength(1.0 - _settings.RightRowSplit, GridUnitType.Star);

                int lw = (int)Math.Round(_settings.MainColumnSplit * 100);
                int rw = 100 - lw;
                int lt = (int)Math.Round(_settings.LeftRowSplit * 100);
                int lb = 100 - lt;
                int rt = (int)Math.Round(_settings.RightRowSplit * 100);
                int rb = 100 - rt;

                if (slots.Count == 4)
                {
                    slots[0].SizeBadge.Text = $"{lw}% × {lt}%";
                    slots[1].SizeBadge.Text = $"{rw}% × {rt}%";
                    slots[2].SizeBadge.Text = $"{lw}% × {lb}%";
                    slots[3].SizeBadge.Text = $"{rw}% × {rb}%";
                }
            }
            _refreshBlockPreviewVisuals = RefreshPreviewVisuals;
            RefreshPreviewVisuals();

            void SyncBoundSliders()
            {
                _syncingLayoutSliders = true;
                try
                {
                    if (colSliderRef != null && colBadgeRef != null)
                    {
                        double pct = Math.Round(_settings.MainColumnSplit * 100);
                        colSliderRef.Value = pct;
                        colBadgeRef.Text = $"{pct:0}% / {100 - pct:0}%";
                    }
                    if (leftSliderRef != null && leftBadgeRef != null)
                    {
                        double pct = Math.Round(_settings.LeftRowSplit * 100);
                        leftSliderRef.Value = pct;
                        leftBadgeRef.Text = $"{pct:0}% / {100 - pct:0}%";
                    }
                    if (rightSliderRef != null && rightBadgeRef != null)
                    {
                        double pct = Math.Round(_settings.RightRowSplit * 100);
                        rightSliderRef.Value = pct;
                        rightBadgeRef.Text = $"{pct:0}% / {100 - pct:0}%";
                    }
                }
                finally
                {
                    _syncingLayoutSliders = false;
                }
            }

            // Draggable Vertical Column Splitter
            var colPill = new Border { Width = 3, Height = 36, CornerRadius = new CornerRadius(1.5), Background = splitIdleBrush };
            var colThumb = new Border
            {
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeWE,
                ToolTip = "Потяните влево / вправо для изменения ширины колонок",
                Child = colPill
            };
            Grid.SetColumn(colThumb, 1);
            stage.Children.Add(colThumb);

            bool draggingColSplit = false;
            colThumb.MouseEnter += (s, e) => colPill.Background = splitHotBrush;
            colThumb.MouseLeave += (s, e) => { if (!draggingColSplit) colPill.Background = splitIdleBrush; };
            colThumb.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                draggingColSplit = true;
                colPill.Background = splitHotBrush;
                Mouse.Capture(colThumb);
            };
            colThumb.MouseMove += (s, e) =>
            {
                if (!draggingColSplit || e.LeftButton != MouseButtonState.Pressed) return;
                double w = Math.Max(1.0, stage.ActualWidth - 10.0);
                double x = e.GetPosition(stage).X - 5.0;
                _settings.MainColumnSplit = Math.Clamp(Math.Round((x / w) * 100.0) / 100.0, 0.35, 0.70);
                RefreshPreviewVisuals();
                SyncBoundSliders();
                ApplyMainLayoutToUI();
            };
            colThumb.MouseLeftButtonUp += (s, e) =>
            {
                if (!draggingColSplit) return;
                draggingColSplit = false;
                colPill.Background = colThumb.IsMouseOver ? splitHotBrush : splitIdleBrush;
                if (Mouse.Captured == colThumb) Mouse.Capture(null);
                _settingsService.Save();
                e.Handled = true;
            };

            void AttachRowSplitter(Grid targetCol, bool isLeftCol)
            {
                var rPill = new Border { Width = 36, Height = 3, CornerRadius = new CornerRadius(1.5), Background = splitIdleBrush };
                var rThumb = new Border
                {
                    Background = Brushes.Transparent,
                    Cursor = Cursors.SizeNS,
                    ToolTip = "Потяните вверх / вниз для изменения высоты блоков в колонке",
                    Child = rPill
                };
                Grid.SetRow(rThumb, 1);
                targetCol.Children.Add(rThumb);

                bool dragging = false;
                rThumb.MouseEnter += (s, e) => rPill.Background = splitHotBrush;
                rThumb.MouseLeave += (s, e) => { if (!dragging) rPill.Background = splitIdleBrush; };
                rThumb.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    dragging = true;
                    rPill.Background = splitHotBrush;
                    Mouse.Capture(rThumb);
                };
                rThumb.MouseMove += (s, e) =>
                {
                    if (!dragging || e.LeftButton != MouseButtonState.Pressed) return;
                    double h = Math.Max(1.0, targetCol.ActualHeight - 10.0);
                    double y = e.GetPosition(targetCol).Y - 5.0;
                    double split = Math.Clamp(Math.Round((y / h) * 100.0) / 100.0, 0.30, 0.75);
                    if (isLeftCol) _settings.LeftRowSplit = split;
                    else _settings.RightRowSplit = split;
                    RefreshPreviewVisuals();
                    SyncBoundSliders();
                    ApplyMainLayoutToUI();
                };
                rThumb.MouseLeftButtonUp += (s, e) =>
                {
                    if (!dragging) return;
                    dragging = false;
                    rPill.Background = rThumb.IsMouseOver ? splitHotBrush : splitIdleBrush;
                    if (Mouse.Captured == rThumb) Mouse.Capture(null);
                    _settingsService.Save();
                    e.Handled = true;
                };
            }

            AttachRowSplitter(leftGrid, true);
            AttachRowSplitter(rightGrid, false);

            // Drag-and-drop block swapper across all 4 slots
            int dragSrc = -1;
            int dragDst = -1;
            Point dragStart = default;
            bool isBlockDragging = false;

            int HitTestMainSlot(Point ptInStage)
            {
                foreach (var sl in slots)
                {
                    try
                    {
                        Point tl = sl.Card.TranslatePoint(new Point(0, 0), stage);
                        var rect = new Rect(tl, new Size(sl.Card.ActualWidth, sl.Card.ActualHeight));
                        if (rect.Contains(ptInStage)) return sl.Index;
                    }
                    catch { }
                }
                return -1;
            }

            void ResetBlockSlotBorders()
            {
                foreach (var sl in slots)
                {
                    sl.Card.BorderBrush = normalSlotBorder;
                    sl.Card.BorderThickness = new Thickness(1);
                    sl.Card.Opacity = sl.Visible ? 1.0 : 0.45;
                }
            }

            stage.PreviewMouseLeftButtonDown += (s, e) =>
            {
                int hit = HitTestMainSlot(e.GetPosition(stage));
                if (hit >= 0)
                {
                    dragSrc = hit;
                    dragDst = hit;
                    dragStart = e.GetPosition(stage);
                    isBlockDragging = false;
                }
            };

            stage.PreviewMouseMove += (s, e) =>
            {
                if (dragSrc < 0 || e.LeftButton != MouseButtonState.Pressed) return;
                Point pos = e.GetPosition(stage);
                if (!isBlockDragging && (pos - dragStart).Length > 6.0)
                {
                    isBlockDragging = true;
                    Mouse.Capture(stage, CaptureMode.SubTree);
                }
                if (!isBlockDragging) return;

                dragDst = HitTestMainSlot(pos);
                foreach (var sl in slots)
                {
                    bool src = sl.Index == dragSrc;
                    bool dst = sl.Index == dragDst && dragDst != dragSrc;
                    sl.Card.BorderBrush = (src || dst) ? activeSlotBorder : normalSlotBorder;
                    sl.Card.BorderThickness = new Thickness(dst ? 2.0 : 1.0);
                    sl.Card.Opacity = src ? 0.65 : (sl.Visible ? 1.0 : 0.45);
                }
            };

            stage.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (dragSrc < 0) return;
                int src = dragSrc;
                int dst = dragDst;
                bool wasDrag = isBlockDragging;
                dragSrc = -1;
                dragDst = -1;
                isBlockDragging = false;

                if (Mouse.Captured == stage) Mouse.Capture(null);
                ResetBlockSlotBorders();

                if (wasDrag && dst >= 0 && dst != src && _settings.MainBlockOrder.Count == 4)
                {
                    (_settings.MainBlockOrder[src], _settings.MainBlockOrder[dst]) =
                        (_settings.MainBlockOrder[dst], _settings.MainBlockOrder[src]);
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(SETTINGS_CAT_CONSTRUCTOR);
                    e.Handled = true;
                }
            };

            outer.Children.Add(stage);

            // Control Action Pills
            var controls = new WrapPanel { Orientation = Orientation.Horizontal };
            void AddActionPill(string icon, string text, bool active, Action onClick)
            {
                var b = new Border
                {
                    Height = 25,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 6, 2),
                    Background = UiBrushes.Get(active ? Color.FromRgb(38, 42, 62) : Color.FromRgb(26, 26, 34)),
                    BorderBrush = UiBrushes.Get(active ? _userAccentColor : Color.FromRgb(44, 44, 58)),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = icon,
                                FontFamily = UiBrushes.FluentIconFont,
                                FontSize = 10,
                                Foreground = UiBrushes.Get(_userAccentColor),
                                Margin = new Thickness(0, 0, 5, 0),
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = text,
                                FontSize = 10,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = Brushes.White,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    }
                };
                b.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    onClick();
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(SETTINGS_CAT_CONSTRUCTOR);
                };
                controls.Children.Add(b);
            }

            AddActionPill("\uE8AB", "Колонки (Л/П)", false, () =>
            {
                if (_settings.MainBlockOrder.Count == 4)
                {
                    (_settings.MainBlockOrder[0], _settings.MainBlockOrder[1]) = (_settings.MainBlockOrder[1], _settings.MainBlockOrder[0]);
                    (_settings.MainBlockOrder[2], _settings.MainBlockOrder[3]) = (_settings.MainBlockOrder[3], _settings.MainBlockOrder[2]);
                }
                _settings.MainColumnSplit = Math.Clamp(1.0 - _settings.MainColumnSplit, 0.35, 0.70);
                (_settings.LeftRowSplit, _settings.RightRowSplit) = (_settings.RightRowSplit, _settings.LeftRowSplit);
            });
            AddActionPill("\uE74A", "Слева (В/Н)", false, () =>
            {
                if (_settings.MainBlockOrder.Count == 4)
                    (_settings.MainBlockOrder[0], _settings.MainBlockOrder[2]) = (_settings.MainBlockOrder[2], _settings.MainBlockOrder[0]);
                _settings.LeftRowSplit = Math.Clamp(1.0 - _settings.LeftRowSplit, 0.30, 0.75);
            });
            AddActionPill("\uE74A", "Справа (В/Н)", false, () =>
            {
                if (_settings.MainBlockOrder.Count == 4)
                    (_settings.MainBlockOrder[1], _settings.MainBlockOrder[3]) = (_settings.MainBlockOrder[3], _settings.MainBlockOrder[1]);
                _settings.RightRowSplit = Math.Clamp(1.0 - _settings.RightRowSplit, 0.30, 0.75);
            });
            AddActionPill("\uE72C", "Сбросить макет и размеры", false, () =>
            {
                _settings.MainBlockOrder = new List<string>(NiobeSettingsService.DefaultMainBlockOrder);
                _settings.ExpandedWidth = 710.0;
                _settings.ExpandedHeight = 398.0;
                _settings.MainColumnSplit = 0.59;
                _settings.LeftRowSplit = 0.58;
                _settings.RightRowSplit = 0.54;
                _settings.QuickTileHeight = 48.0;
                _settings.SwapMainColumns = false;
                _settings.SwapLeftBlocks = false;
                _settings.SwapRightBlocks = false;
                _settings.QuickTileOrder = new List<string>(NiobeSettingsService.DefaultQuickTileOrder);
                _settings.HiddenQuickTiles.Clear();
            });

            outer.Children.Add(controls);
            card.Child = outer;
            return card;
        }

        private UIElement CreateQuickTileBuilderGrid()
        {
            var card = CreateSettingsCardContainer();
            var hostGrid = new Grid();
            hostGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hostGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int totalRows = (_settings.QuickTileOrder.Count + 1) / 2;
            for (int r = 0; r < totalRows; r++)
                hostGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var tileMeta = new Dictionary<string, (string Title, string Icon, Color Accent)>(StringComparer.OrdinalIgnoreCase)
            {
                ["crop"] = ("Область", "\uE7A8", Color.FromRgb(142, 162, 255)),
                ["fullscreen"] = ("Весь экран", "\uE7F4", Color.FromRgb(90, 200, 250)),
                ["ocr"] = ("Текст (OCR)", "\uE8C1", Color.FromRgb(191, 90, 242)),
                ["qr"] = ("QR-код", "\uED14", Color.FromRgb(48, 209, 88)),
                ["record"] = ("Запись экрана", "\uE7C8", Color.FromRgb(255, 69, 58)),
                ["command"] = ("Команда", "\uE721", Color.FromRgb(255, 100, 130))
            };

            var slotBorders = new List<(Border Card, int Index, string Id)>();
            var normalBg = UiBrushes.Get(24, 24, 31);
            var normalBorder = UiBrushes.Get(40, 40, 52);
            var hiddenBg = UiBrushes.Get(15, 15, 20);
            var dropHighlightBorder = UiBrushes.Get(_userAccentColor);

            int visibleCount = _settings.QuickTileOrder.Count - _settings.HiddenQuickTiles.Count;

            for (int i = 0; i < _settings.QuickTileOrder.Count; i++)
            {
                string id = _settings.QuickTileOrder[i];
                if (!tileMeta.TryGetValue(id, out var meta)) continue;

                bool isHidden = _settings.HiddenQuickTiles.Contains(id, StringComparer.OrdinalIgnoreCase);
                int row = i / 2;
                int col = i % 2;

                var tileCard = new Border
                {
                    Height = 38,
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(8, 0, 6, 0),
                    Margin = new Thickness(col == 0 ? 0 : 3, row == 0 ? 0 : 4, col == 1 ? 0 : 3, 0),
                    Background = isHidden ? hiddenBg : normalBg,
                    BorderBrush = normalBorder,
                    BorderThickness = new Thickness(1),
                    Opacity = isHidden ? 0.55 : 1.0,
                    Cursor = Cursors.SizeAll,
                    Tag = i,
                    ToolTip = "Перетащите для смены места"
                };

                var inner = new Grid { VerticalAlignment = VerticalAlignment.Center };
                inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftInfo.Children.Add(new TextBlock
                {
                    Text = meta.Icon,
                    FontFamily = UiBrushes.FluentIconFont,
                    FontSize = 12,
                    Foreground = UiBrushes.Get(meta.Accent),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                leftInfo.Children.Add(new TextBlock
                {
                    Text = meta.Title,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(leftInfo, 0);
                inner.Children.Add(leftInfo);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                int idxCaptured = i;
                string idCaptured = id;

                Border MakeMiniBtn(string glyph, string tip, bool enabled, Action onTap)
                {
                    var mb = new Border
                    {
                        Width = 20,
                        Height = 20,
                        CornerRadius = new CornerRadius(5),
                        Margin = new Thickness(2, 0, 0, 0),
                        Background = UiBrushes.Get(32, 32, 42),
                        Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
                        Opacity = enabled ? 1.0 : 0.35,
                        ToolTip = tip,
                        Child = new TextBlock
                        {
                            Text = glyph,
                            FontFamily = UiBrushes.FluentIconFont,
                            FontSize = 8.5,
                            Foreground = UiBrushes.Get(208, 208, 224),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    mb.PreviewMouseLeftButtonDown += (s, ev) =>
                    {
                        ev.Handled = true;
                        if (!enabled) return;
                        onTap();
                    };
                    return mb;
                }

                actions.Children.Add(MakeMiniBtn("\uE76B", "Переместить назад", idxCaptured > 0, () =>
                {
                    (_settings.QuickTileOrder[idxCaptured - 1], _settings.QuickTileOrder[idxCaptured]) =
                        (_settings.QuickTileOrder[idxCaptured], _settings.QuickTileOrder[idxCaptured - 1]);
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(SETTINGS_CAT_CONSTRUCTOR);
                }));

                actions.Children.Add(MakeMiniBtn("\uE76C", "Переместить вперёд", idxCaptured < _settings.QuickTileOrder.Count - 1, () =>
                {
                    (_settings.QuickTileOrder[idxCaptured + 1], _settings.QuickTileOrder[idxCaptured]) =
                        (_settings.QuickTileOrder[idxCaptured], _settings.QuickTileOrder[idxCaptured + 1]);
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(SETTINGS_CAT_CONSTRUCTOR);
                }));

                bool canToggleVis = isHidden || visibleCount > 1;
                actions.Children.Add(MakeMiniBtn(isHidden ? "\uED1A" : "\uE7B3", isHidden ? "Показать плитку" : "Скрыть плитку", canToggleVis, () =>
                {
                    if (isHidden)
                        _settings.HiddenQuickTiles.RemoveAll(x => string.Equals(x, idCaptured, StringComparison.OrdinalIgnoreCase));
                    else if (visibleCount > 1)
                        _settings.HiddenQuickTiles.Add(idCaptured);
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(SETTINGS_CAT_CONSTRUCTOR);
                }));

                Grid.SetColumn(actions, 1);
                inner.Children.Add(actions);

                tileCard.Child = inner;
                Grid.SetRow(tileCard, row);
                Grid.SetColumn(tileCard, col);
                hostGrid.Children.Add(tileCard);
                slotBorders.Add((tileCard, i, id));
            }

            // Pure WPF pointer-capture drag-and-drop swapper (safe under WS_EX_NOACTIVATE)
            int dragSourceIndex = -1;
            int dragTargetIndex = -1;
            Point dragOrigin = default;
            bool isDragging = false;

            int HitTestSlot(Point ptInHost)
            {
                foreach (var slot in slotBorders)
                {
                    try
                    {
                        Point topLeft = slot.Card.TranslatePoint(new Point(0, 0), hostGrid);
                        Rect rect = new(topLeft, new Size(slot.Card.ActualWidth, slot.Card.ActualHeight));
                        if (rect.Contains(ptInHost))
                            return slot.Index;
                    }
                    catch { }
                }
                return -1;
            }

            void ResetSlotBorders()
            {
                foreach (var slot in slotBorders)
                {
                    bool hidden = _settings.HiddenQuickTiles.Contains(slot.Id, StringComparer.OrdinalIgnoreCase);
                    slot.Card.BorderBrush = normalBorder;
                    slot.Card.BorderThickness = new Thickness(1);
                    slot.Card.Opacity = hidden ? 0.55 : 1.0;
                }
            }

            hostGrid.PreviewMouseLeftButtonDown += (s, e) =>
            {
                Point pos = e.GetPosition(hostGrid);
                int hit = HitTestSlot(pos);
                if (hit >= 0)
                {
                    dragSourceIndex = hit;
                    dragTargetIndex = hit;
                    dragOrigin = pos;
                    isDragging = false;
                }
            };

            hostGrid.PreviewMouseMove += (s, e) =>
            {
                if (dragSourceIndex < 0 || e.LeftButton != MouseButtonState.Pressed) return;
                Point pos = e.GetPosition(hostGrid);

                if (!isDragging && (pos - dragOrigin).Length > 6.0)
                {
                    isDragging = true;
                    Mouse.Capture(hostGrid, CaptureMode.SubTree);
                }

                if (!isDragging) return;

                int hit = HitTestSlot(pos);
                dragTargetIndex = hit;
                foreach (var slot in slotBorders)
                {
                    bool isSrc = slot.Index == dragSourceIndex;
                    bool isDst = slot.Index == dragTargetIndex && dragTargetIndex != dragSourceIndex;
                    slot.Card.BorderBrush = (isDst || isSrc) ? dropHighlightBorder : normalBorder;
                    slot.Card.BorderThickness = new Thickness(isDst ? 2.0 : 1.0);
                    slot.Card.Opacity = isSrc ? 0.65 : (_settings.HiddenQuickTiles.Contains(slot.Id, StringComparer.OrdinalIgnoreCase) ? 0.55 : 1.0);
                }
            };

            hostGrid.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (dragSourceIndex < 0) return;
                int src = dragSourceIndex;
                int dst = dragTargetIndex;
                bool wasDrag = isDragging;
                dragSourceIndex = -1;
                dragTargetIndex = -1;
                isDragging = false;

                if (Mouse.Captured == hostGrid)
                    Mouse.Capture(null);

                ResetSlotBorders();

                if (wasDrag && dst >= 0 && dst != src && dst < _settings.QuickTileOrder.Count && src < _settings.QuickTileOrder.Count)
                {
                    (_settings.QuickTileOrder[src], _settings.QuickTileOrder[dst]) =
                        (_settings.QuickTileOrder[dst], _settings.QuickTileOrder[src]);
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(SETTINGS_CAT_CONSTRUCTOR);
                    e.Handled = true;
                }
            };

            card.Child = hostGrid;
            return card;
        }

        private UIElement CreateSettingsFolderRow(string title, string initialPath, Action<string> onFolderSelected)
        {
            var card = CreateSettingsCardContainer();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string currentFolder = initialPath;

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            textStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            var pathBlock = new TextBlock
            {
                Text = currentFolder,
                ToolTip = currentFolder,
                FontSize = 9.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            pathBlock.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            textStack.Children.Add(pathBlock);
            Grid.SetColumn(textStack, 0);
            grid.Children.Add(textStack);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var browseBtn = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 5, 0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = "Выбрать другую папку"
            };
            browseBtn.SetResourceReference(Border.BackgroundProperty, "ThemeTileBg");
            browseBtn.SetResourceReference(Border.BorderBrushProperty, "ThemeTileBorder");
            var browseLbl = new TextBlock
            {
                Text = "Обзор",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            browseLbl.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccentText");
            browseBtn.Child = browseLbl;
            browseBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                _isFolderDialogOpen = true;
                bool wasTop = Topmost;
                Topmost = false;
                try
                {
                    var dlg = new OpenFolderDialog
                    {
                        Title = title,
                        Multiselect = false
                    };
                    if (Directory.Exists(currentFolder))
                    {
                        dlg.InitialDirectory = currentFolder;
                    }
                    if ((_settingsWindow != null && _settingsWindow.IsLoaded ? dlg.ShowDialog(_settingsWindow) : dlg.ShowDialog()) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
                    {
                        currentFolder = dlg.FolderName;
                        pathBlock.Text = currentFolder;
                        pathBlock.ToolTip = currentFolder;
                        onFolderSelected(currentFolder);
                    }
                }
                catch { }
                finally
                {
                    Topmost = wasTop;
                    EnsureTopmost();
                    _isFolderDialogOpen = false;
                }
            };
            btns.Children.Add(browseBtn);

            var openBtn = new Border
            {
                Width = 26,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = "Открыть папку в Проводнике"
            };
            openBtn.SetResourceReference(Border.BackgroundProperty, "ThemeTileBg");
            openBtn.SetResourceReference(Border.BorderBrushProperty, "ThemeTileBorder");
            var openIcon = new TextBlock
            {
                Text = "\uE838",
                FontFamily = UiBrushes.FluentIconFont,
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            openIcon.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            openBtn.Child = openIcon;
            openBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                try
                {
                    Directory.CreateDirectory(currentFolder);
                    Process.Start(new ProcessStartInfo("explorer.exe", currentFolder) { UseShellExecute = true });
                }
                catch { }
            };
            btns.Children.Add(openBtn);

            Grid.SetColumn(btns, 1);
            grid.Children.Add(btns);
            card.Child = grid;
            return card;
        }

        private static Border CreateActionChipButton(string text, Color fg, Color bg, Color border, string? toolTip = null)
        {
            return new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(4, 0, 0, 0),
                Background = UiBrushes.Get(bg),
                BorderBrush = UiBrushes.Get(border),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = toolTip,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiBrushes.Get(fg),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
        }

        private static TextBox CreateDarkInputBox(string initialText, double height = 28)
        {
            var tb = new TextBox
            {
                Text = initialText,
                Height = height,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            tb.SetResourceReference(TextBox.BackgroundProperty, "ThemeInputBg");
            tb.SetResourceReference(TextBox.ForegroundProperty, "ThemeTextPrimary");
            tb.SetResourceReference(TextBox.CaretBrushProperty, "ThemeTextPrimary");
            tb.SetResourceReference(TextBox.BorderBrushProperty, "ThemeInputBorder");
            return tb;
        }

        private UIElement CreateFfmpegStatusRow()
        {
            var card = CreateSettingsCardContainer();
            string? ffmpegPath = ScreenRecorderService.FindFfmpegPath();
            bool installed = !string.IsNullOrEmpty(ffmpegPath);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = UiBrushes.Get(installed ? Color.FromRgb(48, 209, 88) : Color.FromRgb(255, 159, 10)),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var statusLabel = new TextBlock
            {
                Text = installed ? "FFmpeg готов" : "FFmpeg не установлен",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(statusLabel);

            if (installed)
            {
                string enc = ScreenRecorderService.GetDetectedEncoderLabel();
                if (!string.IsNullOrEmpty(enc))
                {
                    titleRow.Children.Add(new Border
                    {
                        Background = UiBrushes.Get(22, 42, 30),
                        BorderBrush = UiBrushes.Get(38, 80, 52),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(5, 1, 5, 1),
                        Margin = new Thickness(7, 0, 0, 0),
                        Child = new TextBlock
                        {
                            Text = enc,
                            FontSize = 9,
                            FontWeight = FontWeights.Bold,
                            Foreground = UiBrushes.Get(48, 209, 88)
                        }
                    });
                }
            }

            left.Children.Add(titleRow);
            var subText = new TextBlock
            {
                Text = installed ? ffmpegPath! : "Нужен для записи экрана и звука в MP4",
                ToolTip = installed ? ffmpegPath : null,
                FontSize = 9.5,
                Foreground = UiBrushes.Get(126, 126, 142),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };
            left.Children.Add(subText);
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            if (!installed)
            {
                bool installing = false;
                var installBtn = CreateActionChipButton(
                    "Установить FFmpeg",
                    Color.FromRgb(48, 209, 88),
                    Color.FromRgb(18, 42, 26),
                    Color.FromRgb(38, 90, 56),
                    "Автоматически установить Gyan.FFmpeg.Essentials");
                installBtn.Margin = new Thickness(0);

                installBtn.MouseLeftButtonDown += async (s, e) =>
                {
                    e.Handled = true;
                    if (installing) return;
                    installing = true;
                    installBtn.Opacity = 0.55;
                    if (installBtn.Child is TextBlock tb) tb.Text = "Установка...";

                    var progress = new Progress<string>(msg =>
                    {
                        subText.Text = msg;
                    });
                    var (ok, message) = await ScreenRecorderService.InstallFfmpegAsync(progress);
                    installing = false;

                    if (ok)
                    {
                        if (_activeSettingsCategory == SETTINGS_CAT_CAPTURE)
                            RenderSettingsCategory(SETTINGS_CAT_CAPTURE);
                    }
                    else
                    {
                        subText.Text = message;
                        subText.Foreground = UiBrushes.Get(255, 120, 110);
                        installBtn.Opacity = 1.0;
                        if (installBtn.Child is TextBlock tb2) tb2.Text = "Повторить";
                    }
                };
                Grid.SetColumn(installBtn, 1);
                grid.Children.Add(installBtn);
            }

            card.Child = grid;
            return card;
        }

        private UIElement CreateHappClientStatusCard()
        {
            var card = CreateSettingsCardContainer();
            string? resolved = HappVpnService.Instance.ResolvedHappPath;
            bool installed = !string.IsNullOrEmpty(resolved);

            var outer = new StackPanel();
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = UiBrushes.Get(installed ? Color.FromRgb(48, 209, 88) : Color.FromRgb(255, 159, 10)),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = installed ? "Happ.exe найден" : "Happ.exe не найден",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            info.Children.Add(titleRow);
            info.Children.Add(new TextBlock
            {
                Text = installed ? resolved! : "Установите клиент или укажите путь к Happ.exe вручную",
                ToolTip = resolved,
                FontSize = 9.5,
                Foreground = UiBrushes.Get(126, 126, 142),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(info, 0);
            topGrid.Children.Add(info);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var browseBtn = CreateActionChipButton(
                "Выбрать Happ.exe",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(30, 34, 52),
                Color.FromRgb(54, 62, 92));
            browseBtn.Margin = new Thickness(0);
            browseBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                _isFolderDialogOpen = true;
                bool wasTop = Topmost;
                Topmost = false;
                try
                {
                    var dlg = new OpenFileDialog
                    {
                        Title = "Выберите Happ.exe",
                        Filter = "Happ (Happ.exe)|Happ.exe|Программы (*.exe)|*.exe"
                    };
                    if (!string.IsNullOrEmpty(resolved) && Directory.Exists(Path.GetDirectoryName(resolved)))
                        dlg.InitialDirectory = Path.GetDirectoryName(resolved);

                    if ((_settingsWindow != null && _settingsWindow.IsLoaded ? dlg.ShowDialog(_settingsWindow) : dlg.ShowDialog()) == true && File.Exists(dlg.FileName))
                    {
                        _settings.HappExePath = dlg.FileName;
                        _settingsService.Save();
                        HappVpnService.Instance.Configure(_settings.HappExePath, _settings.HappSubscriptionUrl, _settings.HappServers);
                        RenderSettingsCategory(SETTINGS_CAT_VPN);
                    }
                }
                catch { }
                finally
                {
                    Topmost = wasTop;
                    EnsureTopmost();
                    _isFolderDialogOpen = false;
                }
            };
            btns.Children.Add(browseBtn);

            var autoBtn = CreateActionChipButton(
                "Автопоиск",
                Color.FromRgb(200, 200, 214),
                Color.FromRgb(26, 26, 34),
                Color.FromRgb(42, 42, 54),
                "Сбросить путь вручную и найти HAPP через реестр Windows");
            autoBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                _settings.HappExePath = "";
                _settingsService.Save();
                HappVpnService.Instance.Configure(_settings.HappExePath, _settings.HappSubscriptionUrl, _settings.HappServers);
                RenderSettingsCategory(SETTINGS_CAT_VPN);
            };
            btns.Children.Add(autoBtn);

            var launchOrDownloadBtn = installed
                ? CreateActionChipButton("Открыть HAPP", Color.FromRgb(48, 209, 88), Color.FromRgb(18, 42, 26), Color.FromRgb(38, 90, 56))
                : CreateActionChipButton("Скачать HAPP", Color.FromRgb(48, 209, 88), Color.FromRgb(18, 42, 26), Color.FromRgb(38, 90, 56));
            launchOrDownloadBtn.MouseLeftButtonDown += async (s, e) =>
            {
                e.Handled = true;
                if (installed)
                {
                    await HappVpnService.Instance.OpenHappWindowAsync();
                }
                else
                {
                    try { Process.Start(new ProcessStartInfo(HappVpnService.OfficialDownloadUrl) { UseShellExecute = true }); }
                    catch { }
                }
            };
            btns.Children.Add(launchOrDownloadBtn);

            Grid.SetColumn(btns, 1);
            topGrid.Children.Add(btns);
            outer.Children.Add(topGrid);

            card.Child = outer;
            return card;
        }

        private UIElement CreateHappSubscriptionCard()
        {
            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();

            outer.Children.Add(new TextBlock
            {
                Text = "Вставьте ссылку подписки (http/https), чтобы автоматически заполнить список серверов",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(126, 126, 142),
                Margin = new Thickness(0, 0, 0, 6)
            });

            var urlBox = CreateDarkInputBox(_settings.HappSubscriptionUrl);
            urlBox.Margin = new Thickness(0, 0, 0, 7);
            outer.Children.Add(urlBox);

            var footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var statusText = new TextBlock
            {
                Text = _settings.HappServers.Count > 0 ? $"Серверов сохранено: {_settings.HappServers.Count}" : "Подписка ещё не импортирована",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(136, 136, 152),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(statusText, 0);
            footerGrid.Children.Add(statusText);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pasteBtn = CreateActionChipButton(
                "Вставить",
                Color.FromRgb(200, 200, 214),
                Color.FromRgb(26, 26, 34),
                Color.FromRgb(42, 42, 54));
            pasteBtn.Margin = new Thickness(0);
            pasteBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                try
                {
                    if (Clipboard.ContainsText())
                        urlBox.Text = Clipboard.GetText().Trim();
                }
                catch { }
            };
            btns.Children.Add(pasteBtn);

            bool importing = false;
            var importBtn = CreateActionChipButton(
                "Импортировать",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(30, 34, 52),
                Color.FromRgb(54, 62, 92));
            importBtn.MouseLeftButtonDown += async (s, e) =>
            {
                e.Handled = true;
                if (importing) return;
                importing = true;
                importBtn.Opacity = 0.55;
                statusText.Text = "Загрузка подписки...";
                statusText.Foreground = UiBrushes.Get(142, 162, 255);

                string url = urlBox.Text.Trim();
                var (servers, err) = await HappVpnService.ImportSubscriptionAsync(url);
                importing = false;
                importBtn.Opacity = 1.0;

                if (!string.IsNullOrEmpty(err))
                {
                    statusText.Text = err;
                    statusText.ToolTip = err;
                    statusText.Foreground = UiBrushes.Get(255, 110, 100);
                    return;
                }

                _settings.HappSubscriptionUrl = url;
                _settings.HappServers = servers;
                _settingsService.Save();
                HappVpnService.Instance.Configure(_settings.HappExePath, _settings.HappSubscriptionUrl, _settings.HappServers);
                RenderSettingsCategory(SETTINGS_CAT_VPN);
            };
            btns.Children.Add(importBtn);

            var sendToHappBtn = CreateActionChipButton(
                "В HAPP",
                Color.FromRgb(48, 209, 88),
                Color.FromRgb(18, 42, 26),
                Color.FromRgb(38, 90, 56),
                "Добавить эту подписку в приложение HAPP (happ://add/...)");
            sendToHappBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                string url = urlBox.Text.Trim();
                if (string.IsNullOrEmpty(url))
                {
                    statusText.Text = "Сначала вставьте ссылку подписки";
                    statusText.ToolTip = statusText.Text;
                    statusText.Foreground = UiBrushes.Get(255, 159, 10);
                    return;
                }
                _settings.HappSubscriptionUrl = url;
                _settingsService.Save();
                if (HappVpnService.OpenSubscriptionInHapp(url))
                {
                    statusText.Text = "Подписка отправлена в HAPP";
                    statusText.ToolTip = statusText.Text;
                    statusText.Foreground = UiBrushes.Get(48, 209, 88);
                }
                else
                {
                    statusText.Text = "Не удалось открыть happ:// протокол";
                    statusText.ToolTip = statusText.Text;
                    statusText.Foreground = UiBrushes.Get(255, 110, 100);
                }
            };
            btns.Children.Add(sendToHappBtn);

            Grid.SetColumn(btns, 1);
            footerGrid.Children.Add(btns);
            outer.Children.Add(footerGrid);

            card.Child = outer;
            return card;
        }

        private UIElement CreateHappServersEditorCard()
        {
            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();

            void ApplyServersChange()
            {
                _settingsService.Save();
                HappVpnService.Instance.Configure(_settings.HappExePath, _settings.HappSubscriptionUrl, _settings.HappServers);
                RenderSettingsCategory(SETTINGS_CAT_VPN);
            }

            if (_settings.HappServers.Count == 0)
            {
                outer.Children.Add(new TextBlock
                {
                    Text = "Список серверов пуст. Импортируйте подписку выше или добавьте серверы в том же порядке, как в HAPP.",
                    FontSize = 9.5,
                    Foreground = UiBrushes.Get(126, 126, 142),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8)
                });
            }
            else
            {
                for (int i = 0; i < _settings.HappServers.Count; i++)
                {
                    var srv = _settings.HappServers[i];
                    int idx = i;
                    var rowBorder = new Border
                    {
                        Background = UiBrushes.Get(15, 15, 21),
                        BorderBrush = UiBrushes.Get(34, 34, 46),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(8, 5, 6, 5),
                        Margin = new Thickness(0, 0, 0, 4)
                    };

                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var numText = new TextBlock
                    {
                        Text = $"#{idx + 1}",
                        FontSize = 9.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = UiBrushes.Get(110, 110, 128),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(numText, 0);
                    rowGrid.Children.Add(numText);

                    var flagText = new TextBlock
                    {
                        Text = HappVpnService.DetectCountryCode(srv.Name, srv.Flag),
                        FontSize = 9.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = UiBrushes.Get(158, 164, 188),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(flagText, 1);
                    rowGrid.Children.Add(flagText);

                    var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    nameStack.Children.Add(new TextBlock
                    {
                        Text = srv.Name,
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.White,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    if (!string.IsNullOrWhiteSpace(srv.Host))
                    {
                        nameStack.Children.Add(new TextBlock
                        {
                            Text = $"{srv.Host}:{srv.Port}",
                            FontSize = 9,
                            Foreground = UiBrushes.Get(116, 116, 134),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                    }
                    Grid.SetColumn(nameStack, 2);
                    rowGrid.Children.Add(nameStack);

                    var ctrlBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                    var upBtn = CreateActionChipButton("▲", Color.FromRgb(186, 186, 204), Color.FromRgb(26, 26, 34), Color.FromRgb(42, 42, 54), "Выше");
                    upBtn.Padding = new Thickness(6, 0, 6, 0);
                    upBtn.Margin = new Thickness(0);
                    if (idx == 0) upBtn.Opacity = 0.35;
                    upBtn.MouseLeftButtonDown += (s, e) =>
                    {
                        e.Handled = true;
                        if (idx <= 0) return;
                        (_settings.HappServers[idx - 1], _settings.HappServers[idx]) = (_settings.HappServers[idx], _settings.HappServers[idx - 1]);
                        ApplyServersChange();
                    };
                    ctrlBtns.Children.Add(upBtn);

                    var downBtn = CreateActionChipButton("▼", Color.FromRgb(186, 186, 204), Color.FromRgb(26, 26, 34), Color.FromRgb(42, 42, 54), "Ниже");
                    downBtn.Padding = new Thickness(6, 0, 6, 0);
                    if (idx == _settings.HappServers.Count - 1) downBtn.Opacity = 0.35;
                    downBtn.MouseLeftButtonDown += (s, e) =>
                    {
                        e.Handled = true;
                        if (idx >= _settings.HappServers.Count - 1) return;
                        (_settings.HappServers[idx + 1], _settings.HappServers[idx]) = (_settings.HappServers[idx], _settings.HappServers[idx + 1]);
                        ApplyServersChange();
                    };
                    ctrlBtns.Children.Add(downBtn);

                    var delBtn = CreateActionChipButton("✕", Color.FromRgb(255, 110, 100), Color.FromRgb(40, 20, 24), Color.FromRgb(74, 34, 40), "Удалить");
                    delBtn.Padding = new Thickness(7, 0, 7, 0);
                    delBtn.MouseLeftButtonDown += (s, e) =>
                    {
                        e.Handled = true;
                        _settings.HappServers.RemoveAt(idx);
                        ApplyServersChange();
                    };
                    ctrlBtns.Children.Add(delBtn);

                    Grid.SetColumn(ctrlBtns, 3);
                    rowGrid.Children.Add(ctrlBtns);
                    rowBorder.Child = rowGrid;
                    outer.Children.Add(rowBorder);
                }
            }

            // Inline manual add row
            var addLabel = new TextBlock
            {
                Text = "Добавить вручную (имя, хост для пинга, порт):",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(126, 126, 142),
                Margin = new Thickness(0, 6, 0, 5)
            };
            outer.Children.Add(addLabel);

            var addGrid = new Grid();
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = CreateDarkInputBox("", 26);
            nameBox.ToolTip = "Название страны или сервера";
            nameBox.Margin = new Thickness(0, 0, 5, 0);
            Grid.SetColumn(nameBox, 0);
            addGrid.Children.Add(nameBox);

            var hostBox = CreateDarkInputBox("", 26);
            hostBox.ToolTip = "Хост / IP для пинга (необязательно)";
            hostBox.Margin = new Thickness(0, 0, 5, 0);
            Grid.SetColumn(hostBox, 1);
            addGrid.Children.Add(hostBox);

            var portBox = CreateDarkInputBox("443", 26);
            portBox.ToolTip = "Порт (по умолчанию 443)";
            portBox.Margin = new Thickness(0, 0, 5, 0);
            Grid.SetColumn(portBox, 2);
            addGrid.Children.Add(portBox);

            var addBtn = CreateActionChipButton(
                "+ Добавить",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(30, 34, 52),
                Color.FromRgb(54, 62, 92));
            addBtn.Height = 26;
            addBtn.Margin = new Thickness(0);
            addBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                string rawName = nameBox.Text.Trim();
                string rawHost = hostBox.Text.Trim();
                if (string.IsNullOrEmpty(rawName) && string.IsNullOrEmpty(rawHost)) return;
                if (string.IsNullOrEmpty(rawName)) rawName = rawHost;

                int port = int.TryParse(portBox.Text.Trim(), out int p) && p >= 1 && p <= 65535 ? p : 443;
                _settings.HappServers.Add(new HappServerConfig
                {
                    Name = HappVpnService.CleanServerDisplayName(rawName),
                    Flag = HappVpnService.DetectCountryCode(rawName, null),
                    Host = rawHost,
                    Port = port
                });
                ApplyServersChange();
            };
            Grid.SetColumn(addBtn, 3);
            addGrid.Children.Add(addBtn);

            outer.Children.Add(addGrid);
            card.Child = outer;
            return card;
        }

        private static UIElement CreateSettingsSectionHeader(string title)
        {
            var tb = new TextBlock
            {
                Text = title,
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 6, 0, 6)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            return tb;
        }

        private static Border CreateSettingsCardContainer()
        {
            var b = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 6)
            };
            b.SetResourceReference(Border.BackgroundProperty, "ThemeTileBg");
            b.SetResourceReference(Border.BorderBrushProperty, "ThemeTileBorder");
            return b;
        }

        private UIElement CreateThemePresetGrid()
        {
            var card = CreateSettingsCardContainer();
            var grid = new System.Windows.Controls.Primitives.UniformGrid
            {
                Columns = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var accentBrush = UiBrushes.Get(_userAccentColor);
            var idleDarkBorder = UiBrushes.Get(48, 50, 66);
            var idleLightBorder = UiBrushes.Get(190, 194, 210);

            for (int i = 0; i < NiobeSettingsService.ThemePresets.Length; i++)
            {
                var preset = NiobeSettingsService.ThemePresets[i];
                bool selected = string.Equals(_settings.ThemePreset, preset.Key, StringComparison.OrdinalIgnoreCase)
                                || (string.Equals(_settings.ThemePreset, "Glass", StringComparison.OrdinalIgnoreCase) && preset.Key == "LiquidGlass");

                Brush tileBg;
                if (preset.IsGlass)
                {
                    var glassGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                    glassGrad.GradientStops.Add(new GradientStop(Color.FromRgb(48, 72, 110), 0.0));
                    glassGrad.GradientStops.Add(new GradientStop(Color.FromRgb(26, 40, 64), 0.55));
                    glassGrad.GradientStops.Add(new GradientStop(Color.FromRgb(42, 62, 92), 1.0));
                    glassGrad.Freeze();
                    tileBg = glassGrad;
                }
                else
                {
                    tileBg = UiBrushes.Get(preset.Swatch);
                }

                var tile = new Border
                {
                    Background = tileBg,
                    BorderBrush = selected ? accentBrush : (preset.IsLight ? idleLightBorder : (preset.IsGlass ? UiBrushes.Get(125, 165, 225) : idleDarkBorder)),
                    BorderThickness = new Thickness(selected ? 2.0 : 1.0),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(4, 7, 4, 7),
                    Margin = new Thickness(3),
                    Cursor = Cursors.Hand
                };

                var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                sp.Children.Add(new Border
                {
                    Width = 22,
                    Height = 6,
                    CornerRadius = new CornerRadius(3),
                    Background = selected ? accentBrush : (preset.IsLight ? UiBrushes.Get(140, 145, 165) : (preset.IsGlass ? UiBrushes.Get(190, 220, 255) : UiBrushes.Get(92, 96, 116))),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 5)
                });
                sp.Children.Add(new TextBlock
                {
                    Text = preset.Label,
                    FontSize = 9.5,
                    FontWeight = selected ? FontWeights.Bold : FontWeights.Medium,
                    Foreground = preset.IsLight
                        ? UiBrushes.Get(24, 26, 36)
                        : (selected ? Brushes.White : UiBrushes.Get(220, 222, 234)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                tile.Child = sp;

                string capturedKey = preset.Key;
                tile.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _settings.ThemePreset = capturedKey;
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(_activeSettingsCategory);
                };

                grid.Children.Add(tile);
            }

            card.Child = grid;
            return card;
        }

        private UIElement CreateAccentSwatchGrid()
        {
            var card = CreateSettingsCardContainer();
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var accentTitle = new TextBlock
            {
                Text = "Цвет акцентов",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            accentTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            labelStack.Children.Add(accentTitle);
            var accentSub = new TextBlock
            {
                Text = "Статус-тег, пин-иконка, активные элементы",
                FontSize = 9.5
            };
            accentSub.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            labelStack.Children.Add(accentSub);
            Grid.SetColumn(labelStack, 0);
            row.Children.Add(labelStack);

            var swatches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var selectedBg = UiBrushes.Get(42, 42, 56);

            foreach (string hex in NiobeSettingsService.AccentPaletteHexes)
            {
                Color c = NiobeSettingsService.ParseHexColor(hex, Colors.White);
                bool selected = string.Equals(_settings.AccentHex, hex, StringComparison.OrdinalIgnoreCase);

                var outer = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = selected ? selectedBg : Brushes.Transparent,
                    BorderBrush = selected ? UiBrushes.Get(c) : Brushes.Transparent,
                    BorderThickness = new Thickness(1.5),
                    Margin = new Thickness(4, 0, 0, 0),
                    Cursor = Cursors.Hand,
                    Child = new Border
                    {
                        Width = 14,
                        Height = 14,
                        CornerRadius = new CornerRadius(7),
                        Background = UiBrushes.Get(c),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

                string capturedHex = hex;
                outer.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _settings.AccentHex = capturedHex;
                    _settingsService.Save();
                    ApplySettingsToUI();
                    RenderSettingsCategory(_activeSettingsCategory);
                };
                swatches.Children.Add(outer);
            }
            Grid.SetColumn(swatches, 1);
            row.Children.Add(swatches);

            card.Child = row;
            return card;
        }

        private UIElement CreateSettingsToggleRow(string title, string subtitle, bool initialValue, Action<bool> onChanged)
        {
            var card = CreateSettingsCardContainer();
            card.Cursor = Cursors.Hand;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var toggleTitle = new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            toggleTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            textStack.Children.Add(toggleTitle);
            var toggleSub = new TextBlock
            {
                Text = subtitle,
                FontSize = 9.5
            };
            toggleSub.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            textStack.Children.Add(toggleSub);
            Grid.SetColumn(textStack, 0);
            grid.Children.Add(textStack);

            bool state = initialValue;
            var track = new Border
            {
                Width = 38,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            var knob = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = Brushes.White,
                BorderBrush = UiBrushes.Get(Color.FromArgb(60, 0, 0, 0)),
                BorderThickness = new Thickness(0.8),
                VerticalAlignment = VerticalAlignment.Center
            };
            track.Child = knob;

            var onBg = UiBrushes.Get(48, 209, 88);
            var onBorder = UiBrushes.Get(64, 224, 104);

            void RefreshToggleVisual()
            {
                if (state)
                {
                    track.Background = onBg;
                    track.BorderBrush = onBorder;
                }
                else
                {
                    track.SetResourceReference(Border.BackgroundProperty, "ThemeInnerBg");
                    track.SetResourceReference(Border.BorderBrushProperty, "ThemeTileBorder");
                }
                knob.HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                knob.Margin = state ? new Thickness(0, 0, 2, 0) : new Thickness(2, 0, 0, 0);
            }
            RefreshToggleVisual();

            Grid.SetColumn(track, 1);
            grid.Children.Add(track);

            card.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                state = !state;
                RefreshToggleVisual();
                onChanged(state);
            };

            card.Child = grid;
            return card;
        }

        private UIElement CreateSettingsSliderRow(
            string title,
            string subtitle,
            double min,
            double max,
            double current,
            Func<double, string> formatter,
            Action<double> onChanged) =>
            CreateSettingsSliderRowWithRef(title, subtitle, min, max, current, formatter, onChanged, out _, out _);

        private UIElement CreateSettingsSliderRowWithRef(
            string title,
            string subtitle,
            double min,
            double max,
            double current,
            Func<double, string> formatter,
            Action<double> onChanged,
            out Slider sliderOut,
            out TextBlock valueBadgeOut)
        {
            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();

            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel();
            var sTitle = new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            sTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            titleStack.Children.Add(sTitle);
            var sSub = new TextBlock
            {
                Text = subtitle,
                FontSize = 9.5
            };
            sSub.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            titleStack.Children.Add(sSub);
            Grid.SetColumn(titleStack, 0);
            topGrid.Children.Add(titleStack);

            var valueBadge = new TextBlock
            {
                Text = formatter(current),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            valueBadge.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccentText");
            Grid.SetColumn(valueBadge, 1);
            topGrid.Children.Add(valueBadge);
            outer.Children.Add(topGrid);

            var slider = new Slider
            {
                Style = (Style)FindResource("ModernVolumeSliderStyle"),
                Minimum = min,
                Maximum = max,
                Value = Math.Clamp(current, min, max),
                VerticalAlignment = VerticalAlignment.Center
            };
            slider.ValueChanged += (s, e) =>
            {
                valueBadge.Text = formatter(e.NewValue);
                onChanged(e.NewValue);
            };
            outer.Children.Add(slider);

            sliderOut = slider;
            valueBadgeOut = valueBadge;
            card.Child = outer;
            return card;
        }

        private ContextMenu CreateThemedContextMenu(ThemePalette theme)
        {
            Color bg = theme.IsLight ? theme.PillBg : (theme.IsLiquidGlass ? Color.FromArgb(238, 20, 30, 48) : Color.FromRgb(22, 22, 28));
            Color borderCol = theme.IsLight ? theme.TileBorder : theme.CardBorder;

            var menu = new ContextMenu
            {
                HasDropShadow = false,
                Background = UiBrushes.Get(bg),
                BorderBrush = UiBrushes.Get(borderCol),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4)
            };

            var tmpl = new ControlTemplate(typeof(ContextMenu));
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            root.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            root.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            root.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            root.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            root.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
            presenter.SetValue(KeyboardNavigation.DirectionalNavigationProperty, KeyboardNavigationMode.Cycle);
            root.AppendChild(presenter);
            tmpl.VisualTree = root;
            menu.Template = tmpl;

            menu.Opened += (s, e) =>
            {
                _isContextMenuOpen = true;
                _collapseDebounceTimer.Stop();
            };
            menu.Closed += (s, e) =>
            {
                _isContextMenuOpen = false;
            };

            return menu;
        }

        private MenuItem CreateThemedMenuItem(string label, bool isSelected, ThemePalette theme, Color accentColor, Action onClick)
        {
            Color hoverBg = theme.IsLight ? theme.TileHoverBg : Color.FromRgb(38, 38, 48);
            Color fgCol = isSelected ? accentColor : theme.TextPrimary;

            var mi = new MenuItem
            {
                Header = label,
                Foreground = UiBrushes.Get(fgCol),
                FontSize = 11.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Cursor = Cursors.Hand
            };

            var tmpl = new ControlTemplate(typeof(MenuItem));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.Name = "ItemBg";
            borderFactory.SetValue(Border.BackgroundProperty, isSelected
                ? UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)28 : (byte)36, accentColor.R, accentColor.G, accentColor.B))
                : Brushes.Transparent);
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            borderFactory.SetValue(Border.PaddingProperty, new Thickness(8, 6, 12, 6));
            borderFactory.SetValue(Border.MarginProperty, new Thickness(0, 1, 0, 1));

            var rowFactory = new FrameworkElementFactory(typeof(StackPanel));
            rowFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            rowFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var checkFactory = new FrameworkElementFactory(typeof(TextBlock));
            checkFactory.SetValue(TextBlock.TextProperty, isSelected ? "\uE73E" : "");
            checkFactory.SetValue(TextBlock.FontFamilyProperty, UiBrushes.FluentIconFont);
            checkFactory.SetValue(TextBlock.FontSizeProperty, 10.5);
            checkFactory.SetValue(TextBlock.WidthProperty, 16.0);
            checkFactory.SetValue(TextBlock.ForegroundProperty, UiBrushes.Get(accentColor));
            checkFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            rowFactory.AppendChild(checkFactory);

            var textFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            textFactory.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            textFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            rowFactory.AppendChild(textFactory);

            borderFactory.AppendChild(rowFactory);
            tmpl.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, UiBrushes.Get(hoverBg), "ItemBg"));
            tmpl.Triggers.Add(hoverTrigger);

            mi.Template = tmpl;
            mi.Click += (s, e) => onClick();
            return mi;
        }

        private UIElement CreateSettingsDropdownRow<T>(
            string title,
            string subtitle,
            (string Label, T Value)[] options,
            T currentValue,
            Action<T> onSelected)
        {
            var card = CreateSettingsCardContainer();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var cTitle = new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            cTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            textStack.Children.Add(cTitle);
            var cSub = new TextBlock
            {
                Text = subtitle,
                FontSize = 9.5
            };
            cSub.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            textStack.Children.Add(cSub);
            Grid.SetColumn(textStack, 0);
            grid.Children.Add(textStack);

            T selectedVal = currentValue;
            string GetLabel(T val)
            {
                foreach (var opt in options)
                {
                    if (EqualityComparer<T>.Default.Equals(opt.Value, val))
                        return opt.Label;
                }
                return options.Length > 0 ? options[0].Label : "";
            }

            var triggerBtn = new Border
            {
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Right,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 0, 9, 0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            triggerBtn.SetResourceReference(Border.BackgroundProperty, "ThemeTileBg");
            triggerBtn.SetResourceReference(Border.BorderBrushProperty, "ThemeTileBorder");

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var valueText = new TextBlock
            {
                Text = GetLabel(selectedVal),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            valueText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            btnRow.Children.Add(valueText);

            var chevron = new TextBlock
            {
                Text = "\uE70D",
                FontFamily = UiBrushes.FluentIconFont,
                FontSize = 8.5,
                Margin = new Thickness(7, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            chevron.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondary");
            btnRow.Children.Add(chevron);

            triggerBtn.Child = btnRow;

            triggerBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                var darkTheme = NiobeSettingsService.GetThemeColors("OLED", 1.0, 0.25);
                var menu = CreateThemedContextMenu(darkTheme);

                foreach (var opt in options)
                {
                    bool isSel = EqualityComparer<T>.Default.Equals(opt.Value, selectedVal);
                    T capturedVal = opt.Value;
                    string capturedLabel = opt.Label;
                    menu.Items.Add(CreateThemedMenuItem(capturedLabel, isSel, darkTheme, _userAccentColor, () =>
                    {
                        selectedVal = capturedVal;
                        valueText.Text = capturedLabel;
                        onSelected(capturedVal);
                    }));
                }

                menu.PlacementTarget = triggerBtn;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };

            Grid.SetColumn(triggerBtn, 1);
            grid.Children.Add(triggerBtn);
            card.Child = grid;
            return card;
        }

        private UIElement CreateSettingsChipSelectorRow<T>(
            string title,
            string subtitle,
            (string Label, T Value)[] options,
            T currentValue,
            Action<T> onSelected)
        {
            if (options.Length >= 3)
            {
                return CreateSettingsDropdownRow(title, subtitle, options, currentValue, onSelected);
            }

            var card = CreateSettingsCardContainer();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var cTitle = new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            };
            cTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
            textStack.Children.Add(cTitle);
            var cSub = new TextBlock
            {
                Text = subtitle,
                FontSize = 9.5
            };
            cSub.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            textStack.Children.Add(cSub);
            Grid.SetColumn(textStack, 0);
            grid.Children.Add(textStack);

            var chipsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var chipBorders = new List<(Border Border, TextBlock Label, T Value)>();

            Color chipAccent = _userAccentColor;
            var selBg = UiBrushes.Get(Color.FromArgb(46, chipAccent.R, chipAccent.G, chipAccent.B));
            var selBorder = UiBrushes.Get(chipAccent);

            void ApplyChipState(Border chipBorder, TextBlock chipLabel, bool isSelected)
            {
                if (isSelected)
                {
                    chipBorder.Background = selBg;
                    chipBorder.BorderBrush = selBorder;
                    chipLabel.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
                    chipLabel.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    chipBorder.SetResourceReference(Border.BackgroundProperty, "ThemeTileBg");
                    chipBorder.SetResourceReference(Border.BorderBrushProperty, "ThemeTileBorder");
                    chipLabel.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimary");
                    chipLabel.FontWeight = FontWeights.Normal;
                }
            }

            foreach (var opt in options)
            {
                bool active = EqualityComparer<T>.Default.Equals(opt.Value, currentValue);
                var b = new Border
                {
                    Height = 24,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(4, 0, 0, 0),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                var lbl = new TextBlock
                {
                    Text = opt.Label,
                    FontSize = 10,
                    VerticalAlignment = VerticalAlignment.Center
                };
                b.Child = lbl;
                ApplyChipState(b, lbl, active);
                chipBorders.Add((b, lbl, opt.Value));

                T capturedVal = opt.Value;
                b.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    foreach (var item in chipBorders)
                    {
                        bool isSel = EqualityComparer<T>.Default.Equals(item.Value, capturedVal);
                        ApplyChipState(item.Border, item.Label, isSel);
                    }
                    onSelected(capturedVal);
                };

                chipsPanel.Children.Add(b);
            }

            Grid.SetColumn(chipsPanel, 1);
            grid.Children.Add(chipsPanel);
            card.Child = grid;
            return card;
        }

        #region Sync Settings UI

        private Border? _iphoneAncsDot;
        private TextBlock? _iphoneAncsStatusText;

        private void OnIphoneAncsStatusUpdated(bool connected, string status, string? deviceName)
        {
            if (_iphoneAncsDot != null)
            {
                _iphoneAncsDot.Background = UiBrushes.Get(connected
                    ? Color.FromRgb(48, 209, 88)
                    : (_settings.IphoneAncsEnabled ? Color.FromRgb(255, 159, 10) : Color.FromRgb(110, 110, 128)));
            }
            if (_iphoneAncsStatusText != null)
            {
                _iphoneAncsStatusText.Text = status;
                _iphoneAncsStatusText.Foreground = UiBrushes.Get(connected
                    ? Color.FromRgb(126, 224, 152)
                    : Color.FromRgb(218, 218, 230));
            }
        }

        private UIElement CreateIphoneAncsCard()
        {
            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();

            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _iphoneAncsDot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(_iphoneAncsDot);

            _iphoneAncsStatusText = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            statusRow.Children.Add(_iphoneAncsStatusText);
            Grid.SetColumn(statusRow, 0);
            topGrid.Children.Add(statusRow);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var devicesHost = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };

            var scanBtn = CreateActionChipButton(
                "Найти iPhone",
                Color.FromRgb(48, 209, 88),
                Color.FromRgb(20, 34, 28),
                Color.FromRgb(42, 74, 58));
            scanBtn.Margin = new Thickness(0, 0, 6, 0);
            scanBtn.MouseLeftButtonDown += async (s, e) =>
            {
                e.Handled = true;
                devicesHost.Children.Clear();
                devicesHost.Visibility = Visibility.Visible;
                devicesHost.Children.Add(new TextBlock
                {
                    Text = "Поиск сопряжённых Bluetooth LE устройств...",
                    FontSize = 10,
                    Foreground = UiBrushes.Get(170, 170, 190)
                });

                var list = await _iphoneAncsService.ScanPairedDevicesAsync();
                devicesHost.Children.Clear();
                if (list.Count == 0)
                {
                    devicesHost.Children.Add(new TextBlock
                    {
                        Text = "Сопряжённых BLE-устройств нет. Сначала подключите iPhone в Bluetooth Windows.",
                        FontSize = 10,
                        Foreground = UiBrushes.Get(255, 179, 64),
                        TextWrapping = TextWrapping.Wrap
                    });
                    return;
                }

                foreach (var dev in list)
                {
                    var captured = dev;
                    bool isSelected = string.Equals(_settings.IphoneAncsDeviceId, dev.DeviceId, StringComparison.OrdinalIgnoreCase);
                    var row = new Border
                    {
                        Background = UiBrushes.Get(22, 24, 34),
                        BorderBrush = UiBrushes.Get(isSelected ? Color.FromRgb(48, 209, 88) : Color.FromRgb(46, 50, 68)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(9, 6, 9, 6),
                        Margin = new Thickness(0, 0, 0, 4),
                        Cursor = Cursors.Hand,
                        Child = new Grid
                        {
                            Children =
                            {
                                new StackPanel
                                {
                                    Orientation = Orientation.Horizontal,
                                    VerticalAlignment = VerticalAlignment.Center,
                                    Children =
                                    {
                                        new TextBlock
                                        {
                                            Text = dev.Name,
                                            Foreground = Brushes.White,
                                            FontSize = 11,
                                            FontWeight = FontWeights.SemiBold
                                        },
                                        new TextBlock
                                        {
                                            Text = dev.SupportsAncs ? " · ANCS доступен" : " · ANCS не найден",
                                            Foreground = UiBrushes.Get(dev.SupportsAncs ? Color.FromRgb(126, 224, 152) : Color.FromRgb(150, 150, 168)),
                                            FontSize = 10,
                                            Margin = new Thickness(4, 0, 0, 0),
                                            VerticalAlignment = VerticalAlignment.Center
                                        }
                                    }
                                }
                            }
                        }
                    };
                    row.MouseLeftButtonDown += (rs, re) =>
                    {
                        re.Handled = true;
                        _settings.IphoneAncsDeviceId = captured.DeviceId;
                        _settings.IphoneAncsEnabled = true;
                        _settingsService.Save();
                        ApplyIphoneAncsSettings();
                        RenderSettingsCategory(SETTINGS_CAT_SYNC);
                    };
                    devicesHost.Children.Add(row);
                }
            };
            btnRow.Children.Add(scanBtn);

            var reconnBtn = CreateActionChipButton(
                "Переподключить",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(28, 30, 44),
                Color.FromRgb(48, 52, 76));
            reconnBtn.Margin = new Thickness(0, 0, 6, 0);
            reconnBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (!_settings.IphoneAncsEnabled)
                {
                    _settings.IphoneAncsEnabled = true;
                    _settingsService.Save();
                }
                _iphoneAncsService.Reconnect(_settings.IphoneAncsDeviceId);
            };
            btnRow.Children.Add(reconnBtn);

            var btSettingsBtn = CreateActionChipButton(
                "Bluetooth Windows",
                Color.FromRgb(200, 200, 214),
                Color.FromRgb(26, 26, 34),
                Color.FromRgb(42, 42, 54));
            btSettingsBtn.Margin = new Thickness(0);
            btSettingsBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                try
                {
                    Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
                }
                catch { }
            };
            btnRow.Children.Add(btSettingsBtn);

            Grid.SetColumn(btnRow, 1);
            topGrid.Children.Add(btnRow);
            outer.Children.Add(topGrid);

            outer.Children.Add(new TextBlock
            {
                Text = "1. Подключите iPhone к ПК в параметрах Bluetooth Windows.  2. На iPhone в Настройки → Bluetooth → (i) рядом с этим ПК включите «Уведомления системы».  3. Нажмите «Переподключить».",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(136, 136, 154),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 7, 0, 0)
            });

            outer.Children.Add(devicesHost);
            OnIphoneAncsStatusUpdated(_iphoneAncsService.IsConnected, _iphoneAncsService.StatusText, _iphoneAncsService.ConnectedDeviceName);

            card.Child = outer;
            return card;
        }

        private void OnSyncConnectionStateUpdated(bool connected, string status, string? activeUrl)
        {
            if (_syncLiveDot != null)
            {
                _syncLiveDot.Background = UiBrushes.Get(connected
                    ? Color.FromRgb(48, 209, 88)
                    : Color.FromRgb(255, 159, 10));
            }
            if (_syncLiveStatusText != null)
            {
                _syncLiveStatusText.Text = status;
                _syncLiveStatusText.Foreground = UiBrushes.Get(connected
                    ? Color.FromRgb(126, 224, 152)
                    : Color.FromRgb(224, 224, 234));
            }
            if (_syncLiveUrlText != null)
            {
                _syncLiveUrlText.Text = !string.IsNullOrWhiteSpace(activeUrl)
                    ? $"Активный узел: {activeUrl}"
                    : "Укажите адрес сервера Linux-ноутбука и общий секретный ключ";
            }
        }

        private void OnSyncDevicesUpdatedInSettings()
        {
            if (_syncLiveDevicesPanel == null) return;
            _syncLiveDevicesPanel.Children.Clear();

            var devices = GetCombinedRemoteDevices();
            if (devices.Count == 0)
            {
                bool anyConnected = _directSyncClient.IsConnected || _syncService.IsConnected;
                _syncLiveDevicesPanel.Children.Add(new TextBlock
                {
                    Text = anyConnected ? "Других устройств в сети пока нет" : "Не подключено",
                    FontSize = 9.5,
                    Foreground = UiBrushes.Get(120, 120, 136)
                });
                return;
            }

            foreach (var dev in devices)
            {
                string glyph = string.Equals(dev.Platform, "android", StringComparison.OrdinalIgnoreCase) ? "\uE8EA" : "\uE7F4";
                string label = dev.BatteryPercent.HasValue ? $"{dev.DeviceName} · {dev.BatteryPercent}%" : dev.DeviceName;
                _syncLiveDevicesPanel.Children.Add(new Border
                {
                    Background = UiBrushes.Get(22, 24, 34),
                    BorderBrush = UiBrushes.Get(46, 50, 68),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(0, 0, 6, 4),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = glyph,
                                FontFamily = UiBrushes.FluentIconFont,
                                Foreground = UiBrushes.Get(142, 162, 255),
                                FontSize = 10,
                                Margin = new Thickness(0, 0, 5, 0),
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = label,
                                Foreground = UiBrushes.Get(230, 230, 240),
                                FontSize = 10,
                                FontWeight = FontWeights.SemiBold,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    }
                });
            }
        }

        private UIElement CreateSyncStatusCard()
        {
            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();

            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _syncLiveDot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(_syncLiveDot);

            _syncLiveStatusText = new TextBlock
            {
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(_syncLiveStatusText);
            left.Children.Add(titleRow);

            _syncLiveUrlText = new TextBlock
            {
                FontSize = 9.5,
                Foreground = UiBrushes.Get(126, 126, 142),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            left.Children.Add(_syncLiveUrlText);

            Grid.SetColumn(left, 0);
            topGrid.Children.Add(left);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var reconnectBtn = CreateActionChipButton(
                "Переподключить",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(28, 30, 44),
                Color.FromRgb(48, 52, 76));
            reconnectBtn.Margin = new Thickness(0, 0, 6, 0);
            reconnectBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                ApplySyncSettingsAndReconnect();
            };
            btns.Children.Add(reconnectBtn);

            var testToastBtn = CreateActionChipButton(
                "Тест тоста",
                Color.FromRgb(48, 209, 88),
                Color.FromRgb(20, 34, 28),
                Color.FromRgb(42, 74, 58));
            testToastBtn.Margin = new Thickness(0);
            testToastBtn.MouseLeftButtonDown += async (s, e) =>
            {
                e.Handled = true;
                if (_syncService.IsConnected)
                {
                    var (ok, _) = await _syncService.SendTestNotificationAsync();
                    if (!ok) ShowLocalDemoToast();
                }
                else
                {
                    ShowLocalDemoToast();
                }
            };
            btns.Children.Add(testToastBtn);

            Grid.SetColumn(btns, 1);
            topGrid.Children.Add(btns);
            outer.Children.Add(topGrid);

            _syncLiveDevicesPanel = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 0)
            };
            outer.Children.Add(_syncLiveDevicesPanel);

            OnSyncConnectionStateUpdated(
                GetCombinedConnectionSummary().Connected,
                GetCombinedConnectionSummary().StatusText,
                GetCombinedConnectionSummary().ActiveUrl);
            OnSyncDevicesUpdatedInSettings();

            card.Child = outer;
            return card;
        }

        private UIElement CreateSyncConnectionCard(Action onConfigUpdated)
        {
            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();
            bool isDirectMode = !string.Equals(_settings.SyncMode, "Server", StringComparison.OrdinalIgnoreCase);

            outer.Children.Add(CreateFieldLabel("Имя этого ПК"));
            var nameBox = CreateDarkInputBox(_settings.SyncDeviceName);
            nameBox.Margin = new Thickness(0, 0, 0, 7);
            outer.Children.Add(nameBox);

            string serverLabel = isDirectMode
                ? "Резервный Relay-сервер (необязательно — для работы вне дома по 4G)"
                : "Адрес сервера (Tailscale / домен, например http://100.64.0.10:7890)";
            outer.Children.Add(CreateFieldLabel(serverLabel));
            var urlBox = CreateDarkInputBox(_settings.SyncServerUrl);
            urlBox.Margin = new Thickness(0, 0, 0, 7);
            outer.Children.Add(urlBox);

            TextBox localUrlBox;
            if (isDirectMode)
            {
                string detectedIp = LocalDirectSyncHost.GetPreferredLanIpAddress() ?? "127.0.0.1";
                outer.Children.Add(CreateFieldLabel($"Локальный адрес этого ПК (порт {_settings.SyncDirectPort}, кабель и Wi-Fi доступны автоматически)"));
                localUrlBox = CreateDarkInputBox($"http://{detectedIp}:{_settings.SyncDirectPort}");
                localUrlBox.IsReadOnly = true;
                localUrlBox.Foreground = UiBrushes.Get(126, 224, 152);
                localUrlBox.Margin = new Thickness(0, 0, 0, 7);
                outer.Children.Add(localUrlBox);
            }
            else
            {
                outer.Children.Add(CreateFieldLabel("Локальный адрес Wi-Fi (необязательно, например http://192.168.1.50:7890)"));
                localUrlBox = CreateDarkInputBox(_settings.SyncLocalServerUrl);
                localUrlBox.Margin = new Thickness(0, 0, 0, 7);
                outer.Children.Add(localUrlBox);
            }

            outer.Children.Add(CreateFieldLabel(isDirectMode
                ? "Секретный ключ E2EE (генерируется автоматически для привязки телефона)"
                : "Секретный ключ E2EE (из Niobe.SyncServer)"));
            var secretGrid = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            secretGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            secretGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var secretBox = CreateDarkInputBox(_settings.SyncSecret);
            Grid.SetColumn(secretBox, 0);
            secretGrid.Children.Add(secretBox);

            var syncSaveDebounce = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(220)
            };

            void PersistSyncInputs(bool saveImmediately, bool refreshQr)
            {
                _settings.SyncDeviceName = string.IsNullOrWhiteSpace(nameBox.Text) ? Environment.MachineName : nameBox.Text.Trim();
                _settings.SyncServerUrl = urlBox.Text.Trim().TrimEnd('/');
                if (!isDirectMode)
                {
                    _settings.SyncLocalServerUrl = localUrlBox.Text.Trim().TrimEnd('/');
                }
                _settings.SyncSecret = secretBox.Text.Trim();

                if (saveImmediately)
                {
                    syncSaveDebounce.Stop();
                    _settingsService.Save();
                    if (refreshQr)
                    {
                        onConfigUpdated();
                    }
                }
                else
                {
                    syncSaveDebounce.Stop();
                    syncSaveDebounce.Start();
                }
            }

            syncSaveDebounce.Tick += (s, e) =>
            {
                syncSaveDebounce.Stop();
                _settingsService.Save();
                onConfigUpdated();
            };

            foreach (var box in new[] { nameBox, urlBox, localUrlBox, secretBox })
            {
                box.TextChanged += (s, e) => PersistSyncInputs(saveImmediately: false, refreshQr: false);
                box.LostFocus += (s, e) => PersistSyncInputs(saveImmediately: true, refreshQr: true);
            }

            card.Unloaded += (s, e) =>
            {
                syncSaveDebounce.Stop();
                if (!_suppressSyncUnloadPersist)
                {
                    PersistSyncInputs(saveImmediately: true, refreshQr: false);
                }
            };

            var genBtn = CreateActionChipButton(
                "Новый ключ",
                Color.FromRgb(200, 200, 214),
                Color.FromRgb(26, 26, 34),
                Color.FromRgb(42, 42, 54));
            genBtn.Height = 28;
            genBtn.Margin = new Thickness(6, 0, 0, 0);
            genBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                secretBox.Text = SyncCryptoHelper.GenerateSecret();
                PersistSyncInputs(saveImmediately: true, refreshQr: true);
            };
            Grid.SetColumn(genBtn, 1);
            secretGrid.Children.Add(genBtn);
            outer.Children.Add(secretGrid);

            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var saveNote = new TextBlock
            {
                Text = "Трафик буфера, уведомлений и ответов шифруется ключом на устройстве (AES-256-GCM)",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(122, 122, 138),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(saveNote, 0);
            footer.Children.Add(saveNote);

            var applyBtn = CreateActionChipButton(
                "Сохранить и подключить",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(30, 34, 52),
                Color.FromRgb(54, 62, 92));
            applyBtn.Margin = new Thickness(0);
            applyBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                syncSaveDebounce.Stop();
                PersistSyncInputs(saveImmediately: false, refreshQr: false);

                bool wasDisabled = !_settings.SyncEnabled;
                if (wasDisabled && isDirectMode)
                {
                    if (string.IsNullOrEmpty(_settings.SyncSecret))
                    {
                        _settings.SyncSecret = SyncCryptoHelper.GenerateSecret();
                        secretBox.Text = _settings.SyncSecret;
                    }
                    _settings.SyncEnabled = true;
                }
                else if (wasDisabled &&
                    (!string.IsNullOrEmpty(_settings.SyncServerUrl) || !string.IsNullOrEmpty(_settings.SyncLocalServerUrl)) &&
                    !string.IsNullOrEmpty(_settings.SyncSecret))
                {
                    _settings.SyncEnabled = true;
                }

                _settingsService.Save();
                ApplySyncSettingsAndReconnect();
                if (wasDisabled && _settings.SyncEnabled)
                {
                    RenderSettingsCategory(SETTINGS_CAT_SYNC);
                }
                else
                {
                    onConfigUpdated();
                }
                ShowTemporaryStatus("Настройки синхронизации сохранены", 2.5);
            };
            Grid.SetColumn(applyBtn, 1);
            footer.Children.Add(applyBtn);

            outer.Children.Add(footer);
            card.Child = outer;
            return card;
        }

        private void RefreshSyncQrCard(StackPanel host)
        {
            host.Children.Clear();
            var card = CreateSettingsCardContainer();
            bool isDirectMode = !string.Equals(_settings.SyncMode, "Server", StringComparison.OrdinalIgnoreCase);

            string effectiveSecret = _settings.SyncSecret;
            string effectiveLocalUrl = isDirectMode
                ? (_directSyncHost.IsRunning && !string.IsNullOrWhiteSpace(_directSyncHost.LocalUrl)
                    ? _directSyncHost.LocalUrl
                    : $"http://{LocalDirectSyncHost.GetPreferredLanIpAddress() ?? "127.0.0.1"}:{_settings.SyncDirectPort}")
                : _settings.SyncLocalServerUrl;

            if ((string.IsNullOrWhiteSpace(_settings.SyncServerUrl) && string.IsNullOrWhiteSpace(effectiveLocalUrl)) ||
                string.IsNullOrWhiteSpace(effectiveSecret))
            {
                card.Child = new TextBlock
                {
                    Text = isDirectMode
                        ? "Нажмите «Сохранить и подключить» или «Новый ключ», чтобы сгенерировать QR-код привязки телефона."
                        : "Укажите адрес сервера и секретный ключ выше, затем нажмите «Сохранить», чтобы получить QR-код привязки.",
                    FontSize = 10,
                    Foreground = UiBrushes.Get(136, 136, 152),
                    TextWrapping = TextWrapping.Wrap
                };
                host.Children.Add(card);
                return;
            }

            string qrJson = JsonSerializer.Serialize(new PairingQrPayload
            {
                ServerUrl = _settings.SyncServerUrl,
                LocalServerUrl = effectiveLocalUrl,
                SyncSecret = effectiveSecret,
                Version = NiobeVersionText?.Text ?? "v1.6.0"
            }, SyncJson.Options);

            BitmapSource? qrBitmap = null;
            try
            {
                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(qrJson, QRCodeGenerator.ECCLevel.L);
                using var png = new PngByteQRCode(data);
                byte[] bytes = png.GetGraphic(10, drawQuietZones: true);
                qrBitmap = ClipboardHistoryService.DecodeBitmapFromBytes(bytes);
            }
            catch { }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (qrBitmap != null)
            {
                var qrImage = new Image
                {
                    Source = qrBitmap,
                    Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapScalingMode(qrImage, BitmapScalingMode.NearestNeighbor);

                var qrBorder = new Border
                {
                    Width = 148,
                    Height = 148,
                    CornerRadius = new CornerRadius(12),
                    Background = Brushes.White,
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 14, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Нажмите, чтобы увеличить QR-код для сканирования",
                    Child = qrImage
                };
                qrBorder.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    ShowZoomedQrWindow(qrBitmap);
                };
                Grid.SetColumn(qrBorder, 0);
                grid.Children.Add(qrBorder);
            }

            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock
            {
                Text = "QR-код привязки устройства",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            right.Children.Add(new TextBlock
            {
                Text = "Отсканируйте на телефоне или нажмите на QR, чтобы открыть крупно. Также можно скопировать конфиг текстом.",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(136, 136, 152),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 9)
            });

            var actionsRow = new WrapPanel { Orientation = Orientation.Horizontal };
            if (qrBitmap != null)
            {
                var zoomBtn = CreateActionChipButton(
                    "Увеличить QR",
                    Color.FromRgb(48, 209, 88),
                    Color.FromRgb(20, 34, 28),
                    Color.FromRgb(42, 74, 58));
                zoomBtn.Margin = new Thickness(0, 0, 6, 4);
                zoomBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    ShowZoomedQrWindow(qrBitmap);
                };
                actionsRow.Children.Add(zoomBtn);
            }

            var copyBtn = CreateActionChipButton(
                "Копировать конфиг",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(28, 30, 44),
                Color.FromRgb(48, 52, 76));
            copyBtn.Margin = new Thickness(0, 0, 0, 4);
            copyBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                try
                {
                    Clipboard.SetText(qrJson);
                    ShowTemporaryStatus("Конфиг синхронизации скопирован", 2.2);
                }
                catch { }
            };
            actionsRow.Children.Add(copyBtn);
            right.Children.Add(actionsRow);

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            card.Child = grid;
            host.Children.Add(card);
        }

        private void ShowZoomedQrWindow(BitmapSource qrBitmap)
        {
            var qrImg = new Image
            {
                Source = qrBitmap,
                Width = 340,
                Height = 340,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(qrImg, BitmapScalingMode.NearestNeighbor);

            var popup = new Window
            {
                Title = "QR-код Niobe",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            var card = new Border
            {
                Background = UiBrushes.Get(18, 18, 24),
                BorderBrush = UiBrushes.Get(54, 54, 72),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(18),
                Cursor = Cursors.Hand,
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new Border
                        {
                            Background = Brushes.White,
                            CornerRadius = new CornerRadius(14),
                            Padding = new Thickness(14),
                            Child = qrImg
                        },
                        new TextBlock
                        {
                            Text = "Наведите камеру телефона · Нажмите или Esc, чтобы закрыть",
                            Foreground = UiBrushes.Get(180, 180, 198),
                            FontSize = 11,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 12, 0, 0)
                        }
                    }
                }
            };

            popup.Content = card;
            popup.MouseLeftButtonDown += (s, e) => popup.Close();
            popup.KeyDown += (s, e) => { if (e.Key == Key.Escape) popup.Close(); };
            popup.Deactivated += (s, e) => { try { popup.Close(); } catch { } };
            popup.Show();
            popup.Activate();
        }

        private static TextBlock CreateFieldLabel(string text) => new()
        {
            Text = text,
            FontSize = 9.5,
            Foreground = UiBrushes.Get(136, 136, 152),
            Margin = new Thickness(0, 0, 0, 3)
        };

        private TextBlock? _updateStatusLabel;
        private Border? _updateApplyButton;
        private TextBlock? _updateApplyButtonText;

        private async System.Threading.Tasks.Task RunStartupUpdateCheckAsync()
        {
            await System.Threading.Tasks.Task.Delay(4000);
            var res = await UpdateService.CheckForUpdateAsync();
            _latestUpdateResult = res;

            if (res.UpdateAvailable)
            {
                await Dispatcher.BeginInvoke(() =>
                {
                    RefreshUpdateCardLabels();
                    ShowInfoBanner($"Доступно обновление Niobe v{res.LatestVersion} · Настройки → Модули и ПК", isError: false, durationSeconds: 6.5);
                });
            }
        }

        private void RefreshUpdateCardLabels()
        {
            if (_updateStatusLabel == null || _updateApplyButton == null || _updateApplyButtonText == null)
                return;

            var res = _latestUpdateResult;
            if (res == null)
            {
                _updateStatusLabel.Text = $"Текущая версия: v{UpdateService.GetCurrentVersionString()} · Нажмите «Проверить»";
                _updateStatusLabel.Foreground = UiBrushes.Get(142, 142, 158);
                _updateApplyButton.Visibility = Visibility.Collapsed;
                return;
            }

            if (res.UpdateAvailable)
            {
                _updateStatusLabel.Text = $"Доступна версия v{res.LatestVersion} (сейчас v{res.CurrentVersion})";
                _updateStatusLabel.Foreground = UiBrushes.Get(126, 224, 152);
                _updateApplyButtonText.Text = $"Обновить до v{res.LatestVersion}";
                _updateApplyButton.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrWhiteSpace(res.Error))
            {
                _updateStatusLabel.Text = $"v{res.CurrentVersion} · {res.Error}";
                _updateStatusLabel.Foreground = UiBrushes.Get(255, 179, 64);
                _updateApplyButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                _updateStatusLabel.Text = $"Установлена актуальная версия (v{res.CurrentVersion})";
                _updateStatusLabel.Foreground = UiBrushes.Get(142, 142, 158);
                _updateApplyButton.Visibility = Visibility.Collapsed;
            }
        }

        private UIElement CreateUpdateSettingsCard()
        {
            var card = CreateSettingsCardContainer();
            var outer = new StackPanel();

            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _updateStatusLabel = new TextBlock
            {
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(_updateStatusLabel, 0);
            topGrid.Children.Add(_updateStatusLabel);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bool checking = false;
            var checkBtn = CreateActionChipButton(
                "Проверить",
                Color.FromRgb(142, 162, 255),
                Color.FromRgb(28, 30, 44),
                Color.FromRgb(48, 52, 76));
            checkBtn.Margin = new Thickness(0);

            _updateApplyButtonText = new TextBlock
            {
                Text = "Обновить",
                Foreground = UiBrushes.Get(48, 209, 88),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _updateApplyButton = new Border
            {
                Height = 25,
                Background = UiBrushes.Get(20, 34, 28),
                BorderBrush = UiBrushes.Get(42, 74, 58),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(6, 0, 0, 0),
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,
                Child = _updateApplyButtonText
            };

            checkBtn.MouseLeftButtonDown += async (s, e) =>
            {
                e.Handled = true;
                if (checking) return;
                checking = true;
                checkBtn.Opacity = 0.55;
                if (_updateStatusLabel != null)
                {
                    _updateStatusLabel.Text = "Проверка обновлений на GitHub...";
                    _updateStatusLabel.Foreground = UiBrushes.Get(142, 162, 255);
                }

                _latestUpdateResult = await UpdateService.CheckForUpdateAsync();
                checking = false;
                checkBtn.Opacity = 1.0;
                RefreshUpdateCardLabels();
            };

            bool installing = false;
            _updateApplyButton.MouseLeftButtonDown += async (s, e) =>
            {
                e.Handled = true;
                if (installing || _latestUpdateResult == null || !_latestUpdateResult.UpdateAvailable) return;
                installing = true;
                _updateApplyButton.Opacity = 0.6;
                checkBtn.IsEnabled = false;

                string? err = await UpdateService.DownloadAndApplyUpdateAsync(
                    _latestUpdateResult,
                    pct => Dispatcher.BeginInvoke(() =>
                    {
                        if (_updateApplyButtonText != null)
                            _updateApplyButtonText.Text = $"Скачивание {Math.Clamp((int)Math.Round(pct * 100), 0, 100)}%";
                    }),
                    stage => Dispatcher.BeginInvoke(() =>
                    {
                        if (_updateStatusLabel != null)
                            _updateStatusLabel.Text = stage;
                    }));

                installing = false;
                _updateApplyButton.Opacity = 1.0;
                checkBtn.IsEnabled = true;

                if (!string.IsNullOrEmpty(err) && _updateStatusLabel != null)
                {
                    _updateStatusLabel.Text = $"Ошибка: {err}";
                    _updateStatusLabel.Foreground = UiBrushes.Get(255, 105, 97);
                    if (_updateApplyButtonText != null && _latestUpdateResult != null)
                        _updateApplyButtonText.Text = $"Обновить до v{_latestUpdateResult.LatestVersion}";
                }
            };

            btns.Children.Add(checkBtn);
            btns.Children.Add(_updateApplyButton);
            Grid.SetColumn(btns, 1);
            topGrid.Children.Add(btns);

            outer.Children.Add(topGrid);
            card.Child = outer;
            RefreshUpdateCardLabels();
            return card;
        }

        #endregion

        #endregion
    }
}
