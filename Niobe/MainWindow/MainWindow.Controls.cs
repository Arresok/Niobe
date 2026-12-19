using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;

namespace Niobe
{
    public partial class MainWindow
    {
        private enum ControlsSection
        {
            Wifi,
            Bluetooth,
            Display,
            Power,
            AutoPause
        }

        private readonly ConnectivityService _connectivityService = new();
        private readonly DisplayBrightnessService _brightnessService = new();
        private readonly MusicAutoPauseService _musicAutoPauseService = new();
        private MusicAutoPauseSnapshot? _lastAutoPauseSnapshot;
        private ControlsSection _controlsSection = ControlsSection.Wifi;
        private WifiStatusSnapshot? _lastWifiSnapshot;
        private BluetoothStatusSnapshot? _lastBtSnapshot;
        private List<DisplayBrightnessItem> _displayMonitors = new();
        private bool _isControlsLoading;
        private bool _isWifiPasswordOpen;
        private string? _wifiPasswordTargetSsid;
        private CancellationTokenSource? _btScanCts;
        private readonly List<BluetoothDeviceInfo> _nearbyBtDevices = new();
        private DateTime _lastBtScanRenderUtc = DateTime.MinValue;
        private CancellationTokenSource? _brightnessDebounceCts;

        private DateTime? _pcShutdownTargetUtc;
        private TextBlock? _powerCountdownTextBlock;
        private bool _rebootConfirmPending;
        private DateTime _rebootConfirmExpiresUtc;
        private bool _shutdownNowConfirmPending;
        private DateTime _shutdownNowConfirmExpiresUtc;

        private long? _lastPingMs;
        private bool _pingOffline;
        private bool _isPingMeasuring;

        private void OnControlsTabOpened()
        {
            RenderControlsTabUI();
            _ = RefreshControlsSnapshotsAsync(rescanWifi: _controlsSection == ControlsSection.Wifi);
            _ = RefreshPingAsync();
        }

        private void CloseWifiPasswordInput()
        {
            if (!_isWifiPasswordOpen && _wifiPasswordTargetSsid == null) return;
            _isWifiPasswordOpen = false;
            _wifiPasswordTargetSsid = null;
            if (_hWnd != IntPtr.Zero)
            {
                Win32.SetActivatable(_hWnd, false);
            }
        }

        private void StopBluetoothNearbyScan()
        {
            if (_btScanCts != null)
            {
                try { _btScanCts.Cancel(); } catch { }
                try { _btScanCts.Dispose(); } catch { }
                _btScanCts = null;
            }
        }

        private void ShowControlsBanner(string message, bool isError = false)
        {
            if (ControlsDetailBanner == null || ControlsDetailBannerText == null) return;
            ControlsDetailBannerText.Text = message;
            ControlsDetailBanner.Visibility = Visibility.Visible;
            if (isError)
            {
                ControlsDetailBanner.Background = UiBrushes.Get(Color.FromArgb(34, 255, 69, 58));
                ControlsDetailBanner.BorderBrush = UiBrushes.Get(Color.FromArgb(115, 255, 69, 58));
                ControlsDetailBannerText.Foreground = UiBrushes.Get(Color.FromRgb(255, 112, 102));
            }
            else
            {
                var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
                Color acc = GetReadableAccent(theme, _userAccentColor);
                ControlsDetailBanner.Background = UiBrushes.Get(Color.FromArgb(28, acc.R, acc.G, acc.B));
                ControlsDetailBanner.BorderBrush = UiBrushes.Get(Color.FromArgb(95, acc.R, acc.G, acc.B));
                ControlsDetailBannerText.Foreground = UiBrushes.Get(theme.TextPrimary);
            }
        }

        private void HideControlsBanner()
        {
            if (ControlsDetailBanner != null)
                ControlsDetailBanner.Visibility = Visibility.Collapsed;
        }

        private async Task RefreshControlsSnapshotsAsync(bool rescanWifi)
        {
            if (_isControlsLoading) return;
            _isControlsLoading = true;
            try
            {
                var wifiTask = _connectivityService.GetWifiSnapshotAsync(rescanWifi);
                var btTask = _connectivityService.GetBluetoothSnapshotAsync();
                var monTask = _brightnessService.GetMonitorsAsync();
                await Task.WhenAll(wifiTask, btTask, monTask);
                _lastWifiSnapshot = wifiTask.Result;
                _lastBtSnapshot = btTask.Result;
                _displayMonitors = monTask.Result;
            }
            catch { }
            finally
            {
                _isControlsLoading = false;
                if (_activeTabIndex == 3)
                    RenderControlsTabUI();
            }
        }

        private async Task RefreshPingAsync()
        {
            if (_isPingMeasuring) return;
            _isPingMeasuring = true;
            if (ControlsPingText != null && _lastPingMs == null && !_pingOffline)
                ControlsPingText.Text = "Пинг...";

            try
            {
                var (ok, ms, _) = await _connectivityService.MeasurePingAsync();
                _lastPingMs = ok ? ms : null;
                _pingOffline = !ok;
            }
            catch
            {
                _lastPingMs = null;
                _pingOffline = true;
            }
            finally
            {
                _isPingMeasuring = false;
                UpdatePingIndicatorUI();
            }
        }

        private void UpdatePingIndicatorUI()
        {
            if (ControlsPingText == null || ControlsPingDot == null) return;
            if (_pingOffline)
            {
                ControlsPingText.Text = "Нет сети";
                ControlsPingDot.Fill = UiBrushes.Get(Color.FromRgb(255, 69, 58));
            }
            else if (_lastPingMs.HasValue)
            {
                long ms = _lastPingMs.Value;
                ControlsPingText.Text = $"Пинг: {ms} мс";
                Color c = ms < 60
                    ? Color.FromRgb(48, 209, 88)
                    : ms <= 130
                        ? Color.FromRgb(255, 159, 10)
                        : Color.FromRgb(255, 69, 58);
                ControlsPingDot.Fill = UiBrushes.Get(c);
            }
            else
            {
                ControlsPingText.Text = "Пинг: —";
                ControlsPingDot.Fill = UiBrushes.Get(Color.FromRgb(125, 125, 140));
            }
        }

        private void ControlsPing_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (ControlsPingText != null) ControlsPingText.Text = "Замер...";
            _ = RefreshPingAsync();
        }

        private void ControlsSelectWifi_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_controlsSection == ControlsSection.Wifi) return;
            StopBluetoothNearbyScan();
            _controlsSection = ControlsSection.Wifi;
            HideControlsBanner();
            RenderControlsTabUI();
            _ = RefreshControlsSnapshotsAsync(rescanWifi: true);
        }

        private void ControlsSelectBt_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_controlsSection == ControlsSection.Bluetooth) return;
            CloseWifiPasswordInput();
            _controlsSection = ControlsSection.Bluetooth;
            HideControlsBanner();
            RenderControlsTabUI();
            _ = RefreshControlsSnapshotsAsync(rescanWifi: false);
        }

        private void ControlsSelectDisplay_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_controlsSection == ControlsSection.Display) return;
            CloseWifiPasswordInput();
            StopBluetoothNearbyScan();
            _controlsSection = ControlsSection.Display;
            HideControlsBanner();
            RenderControlsTabUI();
            _ = RefreshControlsSnapshotsAsync(rescanWifi: false);
        }

        private void ControlsSelectPower_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_controlsSection == ControlsSection.Power) return;
            CloseWifiPasswordInput();
            StopBluetoothNearbyScan();
            _controlsSection = ControlsSection.Power;
            HideControlsBanner();
            RenderControlsTabUI();
        }

        private async void ControlsWifiToggle_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_lastWifiSnapshot == null || !_lastWifiSnapshot.HasAdapter)
            {
                ShowControlsBanner("Wi-Fi адаптер не найден на этом ПК", isError: true);
                return;
            }

            CloseWifiPasswordInput();
            bool target = !_lastWifiSnapshot.IsRadioOn;
            ShowControlsBanner(target ? "Включение Wi-Fi..." : "Выключение Wi-Fi...");
            bool ok = await _connectivityService.SetWifiRadioAsync(target);
            if (!ok)
                ShowControlsBanner("Не удалось переключить Wi-Fi (проверьте права в Windows)", isError: true);
            else
            {
                await Task.Delay(350);
                HideControlsBanner();
            }
            await RefreshControlsSnapshotsAsync(rescanWifi: target);
        }

        private async void ControlsBtToggle_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_lastBtSnapshot == null || !_lastBtSnapshot.HasAdapter)
            {
                ShowControlsBanner("Bluetooth-адаптер не найден на этом ПК", isError: true);
                return;
            }

            StopBluetoothNearbyScan();
            bool target = !_lastBtSnapshot.IsRadioOn;
            ShowControlsBanner(target ? "Включение Bluetooth..." : "Выключение Bluetooth...");
            bool ok = await _connectivityService.SetBluetoothRadioAsync(target);
            if (!ok)
                ShowControlsBanner("Не удалось переключить Bluetooth", isError: true);
            else
            {
                await Task.Delay(350);
                HideControlsBanner();
            }
            await RefreshControlsSnapshotsAsync(rescanWifi: false);
        }

        private void InitializeMusicAutoPause()
        {
            _musicAutoPauseService.StateChanged += snap =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _lastAutoPauseSnapshot = snap;
                    if (_activeTabIndex == 3)
                        RenderControlsTabUI();
                });
            };
            _musicAutoPauseService.Configure(
                _settings.EnableMusicAutoPause,
                _settings.MusicAutoPauseVideoCooldownMs,
                _settings.MusicAutoPauseSilenceCooldownMs);
            _lastAutoPauseSnapshot = _musicAutoPauseService.CurrentSnapshot;
        }

        private void DisposeMusicAutoPause()
        {
            try { _musicAutoPauseService.Dispose(); } catch { }
        }

        private void ControlsSelectAutoPause_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_controlsSection == ControlsSection.AutoPause) return;
            CloseWifiPasswordInput();
            StopBluetoothNearbyScan();
            _controlsSection = ControlsSection.AutoPause;
            HideControlsBanner();
            RenderControlsTabUI();
            _ = _musicAutoPauseService.RefreshSnapshotNowAsync();
        }

        private void ControlsAutoPauseToggle_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            SetMusicAutoPauseEnabled(!_settings.EnableMusicAutoPause);
        }

        private void SetMusicAutoPauseEnabled(bool enabled)
        {
            _settings.EnableMusicAutoPause = enabled;
            _settingsService.Save();
            _musicAutoPauseService.Configure(
                enabled,
                _settings.MusicAutoPauseVideoCooldownMs,
                _settings.MusicAutoPauseSilenceCooldownMs);
            _lastAutoPauseSnapshot = _musicAutoPauseService.CurrentSnapshot;
            if (enabled)
                _ = _musicAutoPauseService.RefreshSnapshotNowAsync();
            RenderControlsTabUI();
        }

        private void ControlsRefreshActive_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            HideControlsBanner();
            if (_controlsSection == ControlsSection.AutoPause)
            {
                _ = _musicAutoPauseService.RefreshSnapshotNowAsync();
                return;
            }
            _ = RefreshControlsSnapshotsAsync(rescanWifi: _controlsSection == ControlsSection.Wifi);
            _ = RefreshPingAsync();
        }

        private async void ControlsBtScanNearby_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_btScanCts != null)
            {
                StopBluetoothNearbyScan();
                RenderControlsTabUI();
                return;
            }

            if (_lastBtSnapshot == null || !_lastBtSnapshot.HasAdapter || !_lastBtSnapshot.IsRadioOn)
            {
                ShowControlsBanner("Сначала включите Bluetooth", isError: true);
                return;
            }

            _nearbyBtDevices.Clear();
            _lastBtScanRenderUtc = DateTime.MinValue;
            var cts = new CancellationTokenSource();
            _btScanCts = cts;
            RenderControlsTabUI();

            try
            {
                await _connectivityService.ScanNearbyBluetoothAsync(dev =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!ReferenceEquals(_btScanCts, cts)) return;
                        string key = !string.IsNullOrWhiteSpace(dev.MacLabel) ? dev.MacLabel : dev.Id;
                        int existingIdx = _nearbyBtDevices.FindIndex(d =>
                            string.Equals(!string.IsNullOrWhiteSpace(d.MacLabel) ? d.MacLabel : d.Id, key, StringComparison.OrdinalIgnoreCase));
                        if (existingIdx >= 0)
                            _nearbyBtDevices[existingIdx] = dev;
                        else
                            _nearbyBtDevices.Add(dev);

                        var now = DateTime.UtcNow;
                        if (_activeTabIndex == 3 && _controlsSection == ControlsSection.Bluetooth &&
                            (now - _lastBtScanRenderUtc).TotalMilliseconds >= 250)
                        {
                            _lastBtScanRenderUtc = now;
                            RenderControlsTabUI();
                        }
                    });
                }, cts.Token);
            }
            catch { }
            finally
            {
                if (ReferenceEquals(_btScanCts, cts))
                {
                    _btScanCts = null;
                    cts.Dispose();
                    if (_activeTabIndex == 3 && _controlsSection == ControlsSection.Bluetooth)
                        RenderControlsTabUI();
                }
            }
        }

        private void ControlsOpenSystemSettings_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            string uri = _controlsSection switch
            {
                ControlsSection.Bluetooth => "ms-settings:bluetooth",
                ControlsSection.Display => "ms-settings:display",
                ControlsSection.Power => "ms-settings:powersleep",
                _ => "ms-settings:network-wifi"
            };
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch { }
        }

        private void TickShutdownTimerUI()
        {
            if (_rebootConfirmPending && DateTime.UtcNow > _rebootConfirmExpiresUtc)
            {
                _rebootConfirmPending = false;
                if (_activeTabIndex == 3 && _controlsSection == ControlsSection.Power) RenderControlsTabUI();
            }
            if (_shutdownNowConfirmPending && DateTime.UtcNow > _shutdownNowConfirmExpiresUtc)
            {
                _shutdownNowConfirmPending = false;
                if (_activeTabIndex == 3 && _controlsSection == ControlsSection.Power) RenderControlsTabUI();
            }

            if (!_pcShutdownTargetUtc.HasValue) return;
            var remaining = _pcShutdownTargetUtc.Value - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                _pcShutdownTargetUtc = null;
                if (ControlsPowerStatusText != null) ControlsPowerStatusText.Text = "Выключение...";
                if (_powerCountdownTextBlock != null) _powerCountdownTextBlock.Text = "Выключение выполняется...";
                return;
            }

            string formatted = $"{(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
            if (ControlsPowerStatusText != null)
                ControlsPowerStatusText.Text = $"Выкл через {formatted}";
            if (_powerCountdownTextBlock != null)
                _powerCountdownTextBlock.Text = $"Выключение через {formatted}";
        }

        private static void RunShutdownCommand(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("shutdown.exe", args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process.Start(psi);
            }
            catch { }
        }

        private void SchedulePcShutdown(int seconds, string label)
        {
            RunShutdownCommand("/a");
            RunShutdownCommand($"/s /t {seconds}");
            _pcShutdownTargetUtc = DateTime.UtcNow.AddSeconds(seconds);
            _clockTimer.Interval = TimeSpan.FromSeconds(1);
            ShowControlsBanner($"Выключение ПК запланировано через {label}");
            RenderControlsTabUI();
        }

        private void CancelPcShutdown()
        {
            RunShutdownCommand("/a");
            _pcShutdownTargetUtc = null;
            _clockTimer.Interval = TimeSpan.FromSeconds(_settings.MainClockShowSeconds ? 1 : 2);
            ShowControlsBanner("Таймер выключения отменён");
            RenderControlsTabUI();
        }

        private void RenderControlsTabUI()
        {
            if (ControlsDetailListPanel == null || ControlsWifiCard == null || ControlsBtCard == null)
                return;

            _powerCountdownTextBlock = null;
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accent = GetReadableAccent(theme, _userAccentColor);
            Color wifiColor = theme.IsLight ? Color.FromRgb(22, 148, 62) : Color.FromRgb(76, 217, 100);
            Color btColor = theme.IsLight ? Color.FromRgb(42, 92, 224) : Color.FromRgb(142, 162, 255);
            Color audioColor = theme.IsLight ? Color.FromRgb(16, 118, 200) : Color.FromRgb(90, 200, 250);
            Color powerColor = theme.IsLight ? Color.FromRgb(210, 112, 0) : Color.FromRgb(255, 159, 10);
            Color autoPauseColor = theme.IsLight ? Color.FromRgb(138, 56, 208) : Color.FromRgb(191, 90, 242);

            // 1. Update left selector cards & toggles
            bool wifiOn = _lastWifiSnapshot?.IsRadioOn == true && _lastWifiSnapshot?.HasAdapter == true;
            bool btOn = _lastBtSnapshot?.IsRadioOn == true && _lastBtSnapshot?.HasAdapter == true;
            bool autoPauseOn = _settings.EnableMusicAutoPause;

            StyleSelectorCard(ControlsWifiCard, _controlsSection == ControlsSection.Wifi, theme, accent);
            StyleSelectorCard(ControlsBtCard, _controlsSection == ControlsSection.Bluetooth, theme, accent);
            if (ControlsDisplayCard != null)
                StyleSelectorCard(ControlsDisplayCard, _controlsSection == ControlsSection.Display, theme, accent);
            if (ControlsPowerCard != null)
                StyleSelectorCard(ControlsPowerCard, _controlsSection == ControlsSection.Power, theme, accent);
            if (ControlsAutoPauseCard != null)
                StyleSelectorCard(ControlsAutoPauseCard, _controlsSection == ControlsSection.AutoPause, theme, accent);

            StyleToggleSwitch(ControlsWifiToggleTrack, ControlsWifiToggleKnob, wifiOn, wifiColor, theme);
            StyleToggleSwitch(ControlsBtToggleTrack, ControlsBtToggleKnob, btOn, btColor, theme);
            StyleToggleSwitch(ControlsAutoPauseToggleTrack, ControlsAutoPauseToggleKnob, autoPauseOn, autoPauseColor, theme);

            if (ControlsWifiIcon != null)
                ControlsWifiIcon.Foreground = UiBrushes.Get(wifiOn ? wifiColor : theme.TextMuted);
            if (ControlsBtIcon != null)
                ControlsBtIcon.Foreground = UiBrushes.Get(btOn ? btColor : theme.TextMuted);
            if (ControlsDisplayIcon != null)
                ControlsDisplayIcon.Foreground = UiBrushes.Get(audioColor);
            if (ControlsPowerIcon != null)
                ControlsPowerIcon.Foreground = UiBrushes.Get(_pcShutdownTargetUtc.HasValue ? powerColor : theme.TextSecondary);
            if (ControlsAutoPauseIcon != null)
                ControlsAutoPauseIcon.Foreground = UiBrushes.Get(autoPauseOn ? autoPauseColor : theme.TextMuted);
            if (ControlsAutoPauseStatusText != null)
            {
                ControlsAutoPauseStatusText.Text = _lastAutoPauseSnapshot?.RailStatus ?? (autoPauseOn ? "Активно" : "Выключено");
            }

            if (ControlsWifiStatusText != null)
            {
                if (_lastWifiSnapshot == null)
                    ControlsWifiStatusText.Text = "Проверка...";
                else if (!_lastWifiSnapshot.HasAdapter)
                    ControlsWifiStatusText.Text = _lastWifiSnapshot.HasEthernet ? "Нет адаптера · Кабель" : "Адаптер не найден";
                else if (!_lastWifiSnapshot.IsRadioOn)
                    ControlsWifiStatusText.Text = "Выключен";
                else if (!string.IsNullOrEmpty(_lastWifiSnapshot.ConnectedSsid))
                    ControlsWifiStatusText.Text = _lastWifiSnapshot.ConnectedSsid;
                else
                    ControlsWifiStatusText.Text = "Не подключён";
            }

            if (ControlsBtStatusText != null)
            {
                if (_lastBtSnapshot == null)
                    ControlsBtStatusText.Text = "Проверка...";
                else if (!_lastBtSnapshot.HasAdapter)
                    ControlsBtStatusText.Text = "Адаптер не найден";
                else if (!_lastBtSnapshot.IsRadioOn)
                    ControlsBtStatusText.Text = "Выключен";
                else
                {
                    int connCount = 0;
                    foreach (var d in _lastBtSnapshot.PairedDevices)
                        if (d.IsConnected) connCount++;
                    ControlsBtStatusText.Text = connCount > 0
                        ? $"Подключено: {connCount}"
                        : $"Сопряжено: {_lastBtSnapshot.PairedDevices.Count}";
                }
            }

            if (ControlsDisplayStatusText != null)
            {
                ControlsDisplayStatusText.Text = _displayMonitors.Count > 0
                    ? $"Мониторов: {_displayMonitors.Count}"
                    : "Яркость мониторов";
            }

            if (ControlsPowerStatusText != null)
            {
                if (_pcShutdownTargetUtc.HasValue)
                {
                    var rem = _pcShutdownTargetUtc.Value - DateTime.UtcNow;
                    if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
                    ControlsPowerStatusText.Text = $"Выкл через {(int)rem.TotalHours:00}:{rem.Minutes:00}:{rem.Seconds:00}";
                }
                else
                {
                    ControlsPowerStatusText.Text = "Таймер и перезагрузка";
                }
            }

            if (ControlsNetSummaryText != null)
            {
                ControlsNetSummaryText.Text = _lastWifiSnapshot?.HasEthernet == true
                    ? $"Ethernet: {_lastWifiSnapshot.EthernetName ?? "подключён"}"
                    : "";
            }
            UpdatePingIndicatorUI();

            // 2. Update right header
            if (ControlsScanNearbyBtn != null)
            {
                ControlsScanNearbyBtn.Visibility = _controlsSection == ControlsSection.Bluetooth ? Visibility.Visible : Visibility.Collapsed;
                if (ControlsScanNearbyText != null)
                    ControlsScanNearbyText.Text = _btScanCts != null ? "Стоп" : "Поиск";
            }

            switch (_controlsSection)
            {
                case ControlsSection.Wifi:
                    if (ControlsDetailIcon != null) { ControlsDetailIcon.Text = "\uE701"; ControlsDetailIcon.Foreground = UiBrushes.Get(wifiColor); }
                    if (ControlsDetailTitle != null) ControlsDetailTitle.Text = "Сети Wi-Fi";
                    if (ControlsDetailSubtitle != null)
                    {
                        ControlsDetailSubtitle.Text = _lastWifiSnapshot == null
                            ? "Загрузка списка сетей..."
                            : !_lastWifiSnapshot.HasAdapter
                                ? "Адаптер Wi-Fi отсутствует"
                                : !_lastWifiSnapshot.IsRadioOn
                                    ? "Модуль Wi-Fi выключен"
                                    : $"Найдено сетей: {_lastWifiSnapshot.Networks.Count}";
                    }
                    RenderWifiDetailPanel(theme, accent, wifiColor);
                    break;

                case ControlsSection.Bluetooth:
                    if (ControlsDetailIcon != null) { ControlsDetailIcon.Text = "\uE702"; ControlsDetailIcon.Foreground = UiBrushes.Get(btColor); }
                    if (ControlsDetailTitle != null) ControlsDetailTitle.Text = "Устройства Bluetooth";
                    if (ControlsDetailSubtitle != null)
                    {
                        ControlsDetailSubtitle.Text = _btScanCts != null
                            ? "Поиск всех устройств рядом..."
                            : _lastBtSnapshot == null
                                ? "Загрузка устройств..."
                                : !_lastBtSnapshot.HasAdapter
                                    ? "Адаптер Bluetooth отсутствует"
                                    : !_lastBtSnapshot.IsRadioOn
                                        ? "Модуль Bluetooth выключен"
                                        : $"Сопряжённых: {_lastBtSnapshot.PairedDevices.Count}";
                    }
                    RenderBluetoothDetailPanel(theme, accent, btColor);
                    break;

                case ControlsSection.Display:
                    if (ControlsDetailIcon != null) { ControlsDetailIcon.Text = "\uE706"; ControlsDetailIcon.Foreground = UiBrushes.Get(audioColor); }
                    if (ControlsDetailTitle != null) ControlsDetailTitle.Text = "Экран";
                    if (ControlsDetailSubtitle != null)
                        ControlsDetailSubtitle.Text = $"Мониторов: {_displayMonitors.Count}";
                    RenderDisplayDetailPanel(theme, accent);
                    break;

                case ControlsSection.Power:
                    if (ControlsDetailIcon != null) { ControlsDetailIcon.Text = "\uE7E8"; ControlsDetailIcon.Foreground = UiBrushes.Get(powerColor); }
                    if (ControlsDetailTitle != null) ControlsDetailTitle.Text = "Питание ПК";
                    if (ControlsDetailSubtitle != null)
                        ControlsDetailSubtitle.Text = _pcShutdownTargetUtc.HasValue ? "Запланировано автоматическое выключение" : "Таймер выключения и перезагрузка";
                    RenderPowerDetailPanel(theme, accent, powerColor);
                    break;

                case ControlsSection.AutoPause:
                    if (ControlsDetailIcon != null) { ControlsDetailIcon.Text = "\uEC4F"; ControlsDetailIcon.Foreground = UiBrushes.Get(autoPauseColor); }
                    if (ControlsDetailTitle != null) ControlsDetailTitle.Text = "Умная автопауза";
                    if (ControlsDetailSubtitle != null)
                        ControlsDetailSubtitle.Text = _lastAutoPauseSnapshot?.DetailStatus ?? (_settings.EnableMusicAutoPause ? "Отслеживание плееров и браузеров" : "Выключено");
                    RenderAutoPauseDetailPanel(theme, accent, autoPauseColor);
                    break;
            }
        }

        private void RenderAutoPauseDetailPanel(ThemePalette theme, Color accent, Color autoPauseColor)
        {
            ControlsDetailListPanel.Children.Clear();
            var snap = _lastAutoPauseSnapshot ?? _musicAutoPauseService.CurrentSnapshot;
            bool isOn = _settings.EnableMusicAutoPause;

            // 1. Status & Master Switch Card
            var statusCard = new Border
            {
                Background = isOn
                    ? UiBrushes.Get(Color.FromArgb(26, autoPauseColor.R, autoPauseColor.G, autoPauseColor.B))
                    : UiBrushes.Get(theme.TileBg),
                BorderBrush = isOn
                    ? UiBrushes.Get(Color.FromArgb(115, autoPauseColor.R, autoPauseColor.G, autoPauseColor.B))
                    : UiBrushes.Get(theme.TileBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var statusGrid = new Grid();
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var statusInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            statusInfo.Children.Add(new TextBlock
            {
                Text = isOn ? (snap.IsPausedByService ? $"Пауза: {snap.ActivePlayerName}" : "Автопауза активна") : "Автопауза выключена",
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextPrimary)
            });
            statusInfo.Children.Add(new TextBlock
            {
                Text = !string.IsNullOrWhiteSpace(snap.LastTriggerText)
                    ? snap.LastTriggerText
                    : "Останавливает любой плеер при видео или звуке в любом браузере",
                FontSize = 10,
                Foreground = UiBrushes.Get(theme.TextMuted),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 8, 0)
            });
            statusGrid.Children.Add(statusInfo);

            var toggleBtn = new Border
            {
                Height = 26,
                Padding = new Thickness(11, 0, 11, 0),
                CornerRadius = new CornerRadius(8),
                Background = isOn ? UiBrushes.Get(theme.InnerBg) : UiBrushes.Get(autoPauseColor),
                BorderBrush = isOn ? UiBrushes.Get(theme.CardBorder) : UiBrushes.Get(autoPauseColor),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = isOn ? "Выключить" : "Включить",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isOn ? UiBrushes.Get(theme.TextPrimary) : Brushes.White,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            toggleBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                SetMusicAutoPauseEnabled(!isOn);
            };
            Grid.SetColumn(toggleBtn, 1);
            statusGrid.Children.Add(toggleBtn);
            statusCard.Child = statusGrid;
            ControlsDetailListPanel.Children.Add(statusCard);

            // 2. Video pause cooldown presets
            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "ПАУЗА ВИДЕО В БРАУЗЕРЕ (ЗАДЕРЖКА ВОЗОБНОВЛЕНИЯ)",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(2, 0, 0, 5)
            });
            var videoWrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var preset in new[] { (Ms: 500, Label: "0.5 сек"), (Ms: 1000, Label: "1 сек"), (Ms: 2000, Label: "2 сек") })
            {
                var cap = preset;
                bool active = _settings.MusicAutoPauseVideoCooldownMs == cap.Ms;
                var chip = new Border
                {
                    Height = 26,
                    Padding = new Thickness(11, 0, 11, 0),
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 6, 4),
                    Background = active ? UiBrushes.Get(Color.FromArgb(40, autoPauseColor.R, autoPauseColor.G, autoPauseColor.B)) : UiBrushes.Get(theme.TileBg),
                    BorderBrush = active ? UiBrushes.Get(autoPauseColor) : UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = cap.Label,
                        FontSize = 10.5,
                        FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(active ? autoPauseColor : theme.TextPrimary),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                chip.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _settings.MusicAutoPauseVideoCooldownMs = cap.Ms;
                    _settingsService.Save();
                    _musicAutoPauseService.Configure(_settings.EnableMusicAutoPause, cap.Ms, _settings.MusicAutoPauseSilenceCooldownMs);
                    RenderControlsTabUI();
                };
                videoWrap.Children.Add(chip);
            }
            ControlsDetailListPanel.Children.Add(videoWrap);

            // 3. Non-SMTC silence cooldown presets
            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "ЗВУКИ БЕЗ ВИДЕОПЛЕЕРА (ТИШИНА)",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(2, 0, 0, 5)
            });
            var silenceWrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var preset in new[] { (Ms: 1500, Label: "1.5 сек"), (Ms: 2500, Label: "2.5 сек"), (Ms: 4000, Label: "4 сек") })
            {
                var cap = preset;
                bool active = _settings.MusicAutoPauseSilenceCooldownMs == cap.Ms;
                var chip = new Border
                {
                    Height = 26,
                    Padding = new Thickness(11, 0, 11, 0),
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 6, 4),
                    Background = active ? UiBrushes.Get(Color.FromArgb(40, autoPauseColor.R, autoPauseColor.G, autoPauseColor.B)) : UiBrushes.Get(theme.TileBg),
                    BorderBrush = active ? UiBrushes.Get(autoPauseColor) : UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = cap.Label,
                        FontSize = 10.5,
                        FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(active ? autoPauseColor : theme.TextPrimary),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                chip.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _settings.MusicAutoPauseSilenceCooldownMs = cap.Ms;
                    _settingsService.Save();
                    _musicAutoPauseService.Configure(_settings.EnableMusicAutoPause, _settings.MusicAutoPauseVideoCooldownMs, cap.Ms);
                    RenderControlsTabUI();
                };
                silenceWrap.Children.Add(chip);
            }
            ControlsDetailListPanel.Children.Add(silenceWrap);

            // 4. Detected active SMTC sessions
            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "ОБНАРУЖЕННЫЕ МЕДИА-СЕССИИ",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(2, 0, 0, 5)
            });

            if (snap.DetectedSessions.Count == 0)
            {
                ControlsDetailListPanel.Children.Add(new Border
                {
                    Background = UiBrushes.Get(theme.TileBg),
                    BorderBrush = UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6),
                    Child = new TextBlock
                    {
                        Text = "Активных плееров и браузеров с медиа пока нет. Запустите музыку или видео.",
                        FontSize = 10.5,
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
            else
            {
                foreach (var s in snap.DetectedSessions)
                {
                    bool playing = s.StatusLabel == "Играет";
                    Color badgeCol = s.RoleLabel == "Плеер" ? autoPauseColor : accent;
                    var row = new Border
                    {
                        Background = UiBrushes.Get(theme.TileBg),
                        BorderBrush = UiBrushes.Get(theme.TileBorder),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(10, 6, 10, 6),
                        Margin = new Thickness(0, 0, 0, 5)
                    };
                    var g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var left = new StackPanel();
                    left.Children.Add(new TextBlock
                    {
                        Text = $"{s.DisplayName}  ·  {s.RoleLabel}",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(theme.TextPrimary),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    if (!string.IsNullOrWhiteSpace(s.Title))
                    {
                        left.Children.Add(new TextBlock
                        {
                            Text = s.Title,
                            FontSize = 9.5,
                            Foreground = UiBrushes.Get(theme.TextMuted),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                    }
                    g.Children.Add(left);

                    var statusBadge = new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(7, 2, 7, 2),
                        Background = UiBrushes.Get(Color.FromArgb(30, badgeCol.R, badgeCol.G, badgeCol.B)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = s.StatusLabel,
                            FontSize = 9.5,
                            FontWeight = FontWeights.Bold,
                            Foreground = UiBrushes.Get(playing ? badgeCol : theme.TextSecondary)
                        }
                    };
                    Grid.SetColumn(statusBadge, 1);
                    g.Children.Add(statusBadge);
                    row.Child = g;
                    ControlsDetailListPanel.Children.Add(row);
                }
            }

            // 5. Supported apps hint
            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "Плееры: Spotify, Яндекс Музыка, Apple Music, YT Music, VK Музыка, Deezer, Tidal, SoundCloud, AIMP, foobar2000, MusicBee и др.\nБраузеры: Opera/GX, Chrome, Edge, Firefox, Яндекс Браузер, Brave, Vivaldi, Arc, Zen и др.",
                FontSize = 9.5,
                Foreground = UiBrushes.Get(theme.TextMuted),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 14,
                Margin = new Thickness(2, 4, 2, 0)
            });
        }

        private void StyleSelectorCard(Border card, bool active, ThemePalette theme, Color accent)
        {
            card.Background = active
                ? UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)28 : (byte)32, accent.R, accent.G, accent.B))
                : UiBrushes.Get(theme.InnerBg);
            card.BorderBrush = active
                ? UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)130 : (byte)145, accent.R, accent.G, accent.B))
                : UiBrushes.Get(theme.CardBorder);
            card.BorderThickness = new Thickness(1);
        }

        private static void StyleToggleSwitch(Border? track, Border? knob, bool isOn, Color onColor, ThemePalette theme)
        {
            if (track == null || knob == null) return;
            track.Background = isOn
                ? UiBrushes.Get(onColor)
                : UiBrushes.Get(theme.IsLight ? Color.FromRgb(206, 210, 222) : Color.FromRgb(46, 46, 56));
            track.BorderBrush = isOn ? UiBrushes.Get(onColor) : UiBrushes.Get(theme.CardBorder);
            knob.HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            knob.Margin = new Thickness(2, 0, 2, 0);
        }

        #region Display Brightness Panel

        private void RenderDisplayDetailPanel(ThemePalette theme, Color accent)
        {
            ControlsDetailListPanel.Children.Clear();

            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "ЯРКОСТЬ ЭКРАНОВ (DDC/CI)",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(2, 0, 0, 6)
            });

            if (_displayMonitors.Count == 0)
            {
                ControlsDetailListPanel.Children.Add(new TextBlock
                {
                    Text = "Мониторы не обнаружены.",
                    FontSize = 11,
                    Foreground = UiBrushes.Get(theme.TextMuted),
                    Margin = new Thickness(2, 0, 0, 4)
                });
                return;
            }

            for (int mIdx = 0; mIdx < _displayMonitors.Count; mIdx++)
            {
                var mon = _displayMonitors[mIdx];
                int capturedListIdx = mIdx;
                var card = new Border
                {
                    Background = UiBrushes.Get(theme.TileBg),
                    BorderBrush = UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };

                var sp = new StackPanel();
                var header = new Grid { Margin = new Thickness(0, 0, 0, mon.IsSupported ? 6 : 2) };
                header.Children.Add(new TextBlock
                {
                    Text = mon.Name,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiBrushes.Get(theme.TextPrimary),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var pctText = new TextBlock
                {
                    Text = mon.IsSupported ? $"{mon.Percent}%" : "—",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = UiBrushes.Get(mon.IsSupported ? accent : theme.TextMuted),
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                header.Children.Add(pctText);
                sp.Children.Add(header);

                if (mon.IsSupported)
                {
                    var slider = new Slider
                    {
                        Minimum = 0,
                        Maximum = 100,
                        Value = mon.Percent,
                        IsMoveToPointEnabled = true,
                        Style = (Style)FindResource("ModernVolumeSliderStyle")
                    };
                    slider.ValueChanged += (s, e) =>
                    {
                        int pct = (int)Math.Round(e.NewValue);
                        pctText.Text = $"{pct}%";
                        if (capturedListIdx < _displayMonitors.Count)
                        {
                            _displayMonitors[capturedListIdx] = _displayMonitors[capturedListIdx] with { Percent = pct };
                        }

                        _brightnessDebounceCts?.Cancel();
                        var cts = new CancellationTokenSource();
                        _brightnessDebounceCts = cts;
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(60, cts.Token);
                                await _brightnessService.SetBrightnessAsync(mon.Index, pct);
                            }
                            catch { }
                        });
                    };
                    sp.Children.Add(slider);
                }
                else
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = "DDC/CI не поддерживается или выключен в меню монитора",
                        FontSize = 10,
                        Foreground = UiBrushes.Get(theme.TextMuted)
                    });
                }

                card.Child = sp;
                ControlsDetailListPanel.Children.Add(card);
            }
        }

        #endregion

        #region Power & Shutdown Timer Panel

        private void RenderPowerDetailPanel(ThemePalette theme, Color accent, Color powerColor)
        {
            ControlsDetailListPanel.Children.Clear();
            Color dangerRed = Color.FromRgb(255, 69, 58);

            // Section 1: Shutdown Timer
            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "ТАЙМЕР ВЫКЛЮЧЕНИЯ ПК",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(2, 0, 0, 5)
            });

            var statusCard = new Border
            {
                Background = UiBrushes.Get(theme.TileBg),
                BorderBrush = _pcShutdownTargetUtc.HasValue
                    ? UiBrushes.Get(Color.FromArgb(145, powerColor.R, powerColor.G, powerColor.B))
                    : UiBrushes.Get(theme.TileBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var statusGrid = new Grid();
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string initialCountdown;
            if (_pcShutdownTargetUtc.HasValue)
            {
                var rem = _pcShutdownTargetUtc.Value - DateTime.UtcNow;
                if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
                initialCountdown = $"Выключение через {(int)rem.TotalHours:00}:{rem.Minutes:00}:{rem.Seconds:00}";
            }
            else
            {
                initialCountdown = "Таймер выключения не задан";
            }

            var statusStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var countdownTb = new TextBlock
            {
                Text = initialCountdown,
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(_pcShutdownTargetUtc.HasValue ? powerColor : theme.TextPrimary)
            };
            _powerCountdownTextBlock = countdownTb;
            statusStack.Children.Add(countdownTb);
            statusStack.Children.Add(new TextBlock
            {
                Text = _pcShutdownTargetUtc.HasValue
                    ? "Выберите новое время или отмените таймер"
                    : "Нажмите на пресет ниже, чтобы запланировать выключение",
                FontSize = 10,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(statusStack, 0);
            statusGrid.Children.Add(statusStack);

            if (_pcShutdownTargetUtc.HasValue)
            {
                var cancelBtn = new Border
                {
                    Height = 28,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(11, 0, 11, 0),
                    Background = UiBrushes.Get(Color.FromArgb(34, dangerRed.R, dangerRed.G, dangerRed.B)),
                    BorderBrush = UiBrushes.Get(Color.FromArgb(135, dangerRed.R, dangerRed.G, dangerRed.B)),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "Отменить",
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(dangerRed),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                cancelBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    CancelPcShutdown();
                };
                Grid.SetColumn(cancelBtn, 1);
                statusGrid.Children.Add(cancelBtn);
            }

            statusCard.Child = statusGrid;
            ControlsDetailListPanel.Children.Add(statusCard);

            // Preset chips
            var presets = new (string Label, int Seconds)[]
            {
                ("15 мин", 15 * 60),
                ("30 мин", 30 * 60),
                ("45 мин", 45 * 60),
                ("1 час", 60 * 60),
                ("1.5 часа", 90 * 60),
                ("2 часа", 120 * 60)
            };

            var presetsWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (var p in presets)
            {
                var cap = p;
                var chip = new Border
                {
                    Height = 30,
                    MinWidth = 68,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(11, 0, 11, 0),
                    Margin = new Thickness(0, 0, 6, 6),
                    Background = UiBrushes.Get(theme.TileBg),
                    BorderBrush = UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = cap.Label,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(theme.TextPrimary),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                chip.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    SchedulePcShutdown(cap.Seconds, cap.Label);
                };
                presetsWrap.Children.Add(chip);
            }
            ControlsDetailListPanel.Children.Add(presetsWrap);

            // Section 2: Quick Power Actions (2-click safety confirmation)
            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "БЫСТРЫЕ ДЕЙСТВИЯ ПИТАНИЯ",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(2, 4, 0, 6)
            });

            var actionsGrid = new Grid();
            actionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Reboot button
            bool rebootConfirm = _rebootConfirmPending && DateTime.UtcNow <= _rebootConfirmExpiresUtc;
            var rebootCard = new Border
            {
                Background = rebootConfirm
                    ? UiBrushes.Get(Color.FromArgb(42, powerColor.R, powerColor.G, powerColor.B))
                    : UiBrushes.Get(theme.TileBg),
                BorderBrush = rebootConfirm
                    ? UiBrushes.Get(powerColor)
                    : UiBrushes.Get(theme.TileBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 5, 0),
                Cursor = Cursors.Hand,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "\uE777",
                            FontFamily = UiBrushes.FluentIconFont,
                            FontSize = 13.5,
                            Foreground = UiBrushes.Get(powerColor),
                            Margin = new Thickness(0, 0, 8, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = rebootConfirm ? "Точно перезагрузить?" : "Перезагрузить ПК",
                            FontSize = 11.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = UiBrushes.Get(rebootConfirm ? powerColor : theme.TextPrimary),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            rebootCard.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (_rebootConfirmPending && DateTime.UtcNow <= _rebootConfirmExpiresUtc)
                {
                    _rebootConfirmPending = false;
                    RunShutdownCommand("/r /t 0");
                }
                else
                {
                    _rebootConfirmPending = true;
                    _rebootConfirmExpiresUtc = DateTime.UtcNow.AddSeconds(4);
                    _clockTimer.Interval = TimeSpan.FromSeconds(1);
                    RenderControlsTabUI();
                }
            };
            Grid.SetColumn(rebootCard, 0);
            actionsGrid.Children.Add(rebootCard);

            // Shutdown Now button
            bool shutConfirm = _shutdownNowConfirmPending && DateTime.UtcNow <= _shutdownNowConfirmExpiresUtc;
            var shutCard = new Border
            {
                Background = shutConfirm
                    ? UiBrushes.Get(Color.FromArgb(42, dangerRed.R, dangerRed.G, dangerRed.B))
                    : UiBrushes.Get(theme.TileBg),
                BorderBrush = shutConfirm
                    ? UiBrushes.Get(dangerRed)
                    : UiBrushes.Get(theme.TileBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(5, 0, 0, 0),
                Cursor = Cursors.Hand,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "\uE7E8",
                            FontFamily = UiBrushes.FluentIconFont,
                            FontSize = 13.5,
                            Foreground = UiBrushes.Get(dangerRed),
                            Margin = new Thickness(0, 0, 8, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = shutConfirm ? "Точно выключить?" : "Выключить сейчас",
                            FontSize = 11.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = UiBrushes.Get(shutConfirm ? dangerRed : theme.TextPrimary),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            shutCard.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (_shutdownNowConfirmPending && DateTime.UtcNow <= _shutdownNowConfirmExpiresUtc)
                {
                    _shutdownNowConfirmPending = false;
                    RunShutdownCommand("/s /t 0");
                }
                else
                {
                    _shutdownNowConfirmPending = true;
                    _shutdownNowConfirmExpiresUtc = DateTime.UtcNow.AddSeconds(4);
                    _clockTimer.Interval = TimeSpan.FromSeconds(1);
                    RenderControlsTabUI();
                }
            };
            Grid.SetColumn(shutCard, 1);
            actionsGrid.Children.Add(shutCard);

            ControlsDetailListPanel.Children.Add(actionsGrid);
        }

        #endregion

        #region Wi-Fi Panel

        private void RenderWifiDetailPanel(ThemePalette theme, Color accent, Color wifiColor)
        {
            ControlsDetailListPanel.Children.Clear();
            var snap = _lastWifiSnapshot;

            if (snap == null)
            {
                ControlsDetailListPanel.Children.Add(BuildCenteredStateCard("\uE701", "Сканирование сетей Wi-Fi...", "Подождите секунду", theme, null, null));
                return;
            }

            if (!snap.HasAdapter)
            {
                string sub = snap.HasEthernet
                    ? $"Компьютер подключён по кабелю ({snap.EthernetName}). Вы можете открыть сетевые параметры Windows."
                    : "На этом компьютере не обнаружен беспроводной модуль Wi-Fi.";
                ControlsDetailListPanel.Children.Add(BuildCenteredStateCard("\uE701", "Wi-Fi адаптер не найден", sub, theme, "Сетевые настройки", () =>
                {
                    try { Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true }); } catch { }
                }));
                return;
            }

            if (!snap.IsRadioOn)
            {
                ControlsDetailListPanel.Children.Add(BuildCenteredStateCard("\uE701", "Wi-Fi выключен", "Включите модуль, чтобы увидеть доступные сети рядом", theme, "Включить Wi-Fi", async () =>
                {
                    await _connectivityService.SetWifiRadioAsync(true);
                    await Task.Delay(350);
                    await RefreshControlsSnapshotsAsync(rescanWifi: true);
                }));
                return;
            }

            if (!string.IsNullOrEmpty(snap.StatusNote))
            {
                ShowControlsBanner(snap.StatusNote, isError: false);
            }

            if (snap.Networks.Count == 0)
            {
                ControlsDetailListPanel.Children.Add(BuildCenteredStateCard("\uE701", "Сети не найдены", "Нажмите «Обновить», чтобы повторить поиск", theme, "Обновить", () =>
                {
                    _ = RefreshControlsSnapshotsAsync(rescanWifi: true);
                }));
                return;
            }

            foreach (var net in snap.Networks)
            {
                var capturedNet = net;
                bool expandedPw = _isWifiPasswordOpen && string.Equals(_wifiPasswordTargetSsid, capturedNet.Ssid, StringComparison.OrdinalIgnoreCase);

                var rowCard = new Border
                {
                    Background = UiBrushes.Get(theme.TileBg),
                    BorderBrush = capturedNet.IsConnected
                        ? UiBrushes.Get(Color.FromArgb(135, wifiColor.R, wifiColor.G, wifiColor.B))
                        : UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };

                var outer = new StackPanel();
                var topGrid = new Grid();
                topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var iconBadge = new Border
                {
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(8),
                    Background = UiBrushes.Get(theme.InnerBg),
                    BorderBrush = UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 10, 0),
                    Child = new TextBlock
                    {
                        Text = GetWifiSignalGlyph(capturedNet.SignalPercent),
                        FontFamily = UiBrushes.FluentIconFont,
                        FontSize = 13.5,
                        Foreground = UiBrushes.Get(capturedNet.IsConnected ? wifiColor : (capturedNet.SignalPercent >= 50 ? theme.TextPrimary : theme.TextMuted)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Grid.SetColumn(iconBadge, 0);
                topGrid.Children.Add(iconBadge);

                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
                titleRow.Children.Add(new TextBlock
                {
                    Text = capturedNet.Ssid,
                    FontSize = 12,
                    FontWeight = capturedNet.IsConnected ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = UiBrushes.Get(theme.TextPrimary),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (capturedNet.IsSecured)
                {
                    titleRow.Children.Add(new TextBlock
                    {
                        Text = "\uE72E",
                        FontFamily = UiBrushes.FluentIconFont,
                        FontSize = 9.5,
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        Margin = new Thickness(6, 1, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                textStack.Children.Add(titleRow);

                string statusLine = capturedNet.IsConnected
                    ? $"Подключено · Сигнал {capturedNet.SignalPercent}%"
                    : capturedNet.IsSaved
                        ? $"Сохранённая · Сигнал {capturedNet.SignalPercent}%"
                        : capturedNet.IsSecured
                            ? $"Защищённая · Сигнал {capturedNet.SignalPercent}%"
                            : $"Открытая · Сигнал {capturedNet.SignalPercent}%";
                textStack.Children.Add(new TextBlock
                {
                    Text = statusLine,
                    FontSize = 10,
                    Foreground = UiBrushes.Get(capturedNet.IsConnected ? wifiColor : theme.TextMuted),
                    Margin = new Thickness(0, 1, 0, 0)
                });
                Grid.SetColumn(textStack, 1);
                topGrid.Children.Add(textStack);

                var actionBtn = new Border
                {
                    Height = 26,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(10, 0, 10, 0),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = capturedNet.IsConnected
                        ? UiBrushes.Get(theme.InnerBg)
                        : UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)28 : (byte)40, accent.R, accent.G, accent.B)),
                    BorderBrush = capturedNet.IsConnected
                        ? UiBrushes.Get(theme.CardBorder)
                        : UiBrushes.Get(Color.FromArgb(120, accent.R, accent.G, accent.B)),
                    Child = new TextBlock
                    {
                        Text = capturedNet.IsConnected ? "Отключить" : "Подключить",
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(capturedNet.IsConnected ? theme.TextSecondary : accent),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                actionBtn.MouseLeftButtonDown += async (s, e) =>
                {
                    e.Handled = true;
                    if (capturedNet.IsConnected)
                    {
                        ShowControlsBanner($"Отключение от «{capturedNet.Ssid}»...");
                        await _connectivityService.DisconnectWifiAsync();
                        await Task.Delay(350);
                        HideControlsBanner();
                        await RefreshControlsSnapshotsAsync(rescanWifi: false);
                        return;
                    }

                    if (capturedNet.IsSecured && !capturedNet.IsSaved)
                    {
                        _isWifiPasswordOpen = true;
                        _wifiPasswordTargetSsid = capturedNet.Ssid;
                        if (_hWnd != IntPtr.Zero) Win32.SetActivatable(_hWnd, true);
                        RenderControlsTabUI();
                        return;
                    }

                    ShowControlsBanner($"Подключение к «{capturedNet.Ssid}»...");
                    var (ok, msg) = await _connectivityService.ConnectWifiAsync(capturedNet);
                    ShowControlsBanner(msg, isError: !ok);
                    await Task.Delay(500);
                    await RefreshControlsSnapshotsAsync(rescanWifi: false);
                };
                Grid.SetColumn(actionBtn, 2);
                topGrid.Children.Add(actionBtn);
                outer.Children.Add(topGrid);

                if (expandedPw)
                {
                    var pwRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                    pwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    pwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    pwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var pwBox = new PasswordBox
                    {
                        Height = 28,
                        Background = UiBrushes.Get(theme.InnerBg),
                        BorderBrush = UiBrushes.Get(Color.FromArgb(120, accent.R, accent.G, accent.B)),
                        BorderThickness = new Thickness(1),
                        Foreground = UiBrushes.Get(theme.TextPrimary),
                        CaretBrush = UiBrushes.Get(theme.TextPrimary),
                        Padding = new Thickness(8, 3, 8, 3),
                        FontSize = 11.5,
                        VerticalContentAlignment = VerticalAlignment.Center
                    };

                    async Task SubmitPassword()
                    {
                        string pw = pwBox.Password;
                        if (string.IsNullOrEmpty(pw)) return;
                        CloseWifiPasswordInput();
                        ShowControlsBanner($"Подключение к «{capturedNet.Ssid}»...");
                        var (ok, msg) = await _connectivityService.ConnectWifiAsync(capturedNet, pw);
                        ShowControlsBanner(msg, isError: !ok);
                        await Task.Delay(500);
                        await RefreshControlsSnapshotsAsync(rescanWifi: false);
                    }

                    pwBox.KeyDown += async (s, e) =>
                    {
                        if (e.Key == Key.Enter)
                        {
                            e.Handled = true;
                            await SubmitPassword();
                        }
                        else if (e.Key == Key.Escape)
                        {
                            e.Handled = true;
                            CloseWifiPasswordInput();
                            RenderControlsTabUI();
                        }
                    };
                    pwBox.Loaded += (_, _) => pwBox.Focus();
                    Grid.SetColumn(pwBox, 0);
                    pwRow.Children.Add(pwBox);

                    var okBtn = new Border
                    {
                        Height = 28,
                        Margin = new Thickness(6, 0, 0, 0),
                        Padding = new Thickness(10, 0, 10, 0),
                        CornerRadius = new CornerRadius(7),
                        Background = UiBrushes.Get(accent),
                        Cursor = Cursors.Hand,
                        Child = new TextBlock
                        {
                            Text = "Войти",
                            FontSize = 10.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = GetContrastForeground(accent),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    okBtn.MouseLeftButtonDown += async (s, e) =>
                    {
                        e.Handled = true;
                        await SubmitPassword();
                    };
                    Grid.SetColumn(okBtn, 1);
                    pwRow.Children.Add(okBtn);

                    var cancelBtn = new Border
                    {
                        Height = 28,
                        Margin = new Thickness(5, 0, 0, 0),
                        Padding = new Thickness(9, 0, 9, 0),
                        CornerRadius = new CornerRadius(7),
                        Background = UiBrushes.Get(theme.InnerBg),
                        BorderBrush = UiBrushes.Get(theme.CardBorder),
                        BorderThickness = new Thickness(1),
                        Cursor = Cursors.Hand,
                        Child = new TextBlock
                        {
                            Text = "Отмена",
                            FontSize = 10.5,
                            Foreground = UiBrushes.Get(theme.TextSecondary),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    cancelBtn.MouseLeftButtonDown += (s, e) =>
                    {
                        e.Handled = true;
                        CloseWifiPasswordInput();
                        RenderControlsTabUI();
                    };
                    Grid.SetColumn(cancelBtn, 2);
                    pwRow.Children.Add(cancelBtn);

                    outer.Children.Add(pwRow);
                }

                rowCard.Child = outer;
                ControlsDetailListPanel.Children.Add(rowCard);
            }
        }

        #endregion

        #region Bluetooth Panel

        private void RenderBluetoothDetailPanel(ThemePalette theme, Color accent, Color btColor)
        {
            ControlsDetailListPanel.Children.Clear();
            var snap = _lastBtSnapshot;

            if (snap == null)
            {
                ControlsDetailListPanel.Children.Add(BuildCenteredStateCard("\uE702", "Загрузка устройств Bluetooth...", "Подождите секунду", theme, null, null));
                return;
            }

            if (!snap.HasAdapter)
            {
                ControlsDetailListPanel.Children.Add(BuildCenteredStateCard("\uE702", "Bluetooth-адаптер не найден", "Подключите адаптер или откройте параметры Windows", theme, "Параметры Bluetooth", () =>
                {
                    try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
                }));
                return;
            }

            if (!snap.IsRadioOn)
            {
                ControlsDetailListPanel.Children.Add(BuildCenteredStateCard("\uE702", "Bluetooth выключен", "Включите модуль для подключения наушников, мыши или телефона", theme, "Включить Bluetooth", async () =>
                {
                    await _connectivityService.SetBluetoothRadioAsync(true);
                    await Task.Delay(350);
                    await RefreshControlsSnapshotsAsync(rescanWifi: false);
                }));
                return;
            }

            ControlsDetailListPanel.Children.Add(new TextBlock
            {
                Text = "СОПРЯЖЁННЫЕ УСТРОЙСТВА",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextMuted),
                Margin = new Thickness(2, 0, 0, 5)
            });

            if (snap.PairedDevices.Count == 0)
            {
                ControlsDetailListPanel.Children.Add(new Border
                {
                    Background = UiBrushes.Get(theme.TileBg),
                    BorderBrush = UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = new TextBlock
                    {
                        Text = "Нет сопряжённых устройств. Нажмите «Поиск», чтобы найти устройства рядом.",
                        FontSize = 11,
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
            else
            {
                Color okGreen = theme.IsLight ? Color.FromRgb(22, 148, 62) : Color.FromRgb(48, 209, 88);
                foreach (var dev in snap.PairedDevices)
                {
                    ControlsDetailListPanel.Children.Add(BuildBluetoothDeviceRow(dev, isNearby: false, theme, accent, btColor, okGreen));
                }
            }

            if (_btScanCts != null || _nearbyBtDevices.Count > 0)
            {
                ControlsDetailListPanel.Children.Add(new TextBlock
                {
                    Text = _btScanCts != null ? "УСТРОЙСТВА РЯДОМ (ПОИСК...)" : "УСТРОЙСТВА РЯДОМ",
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = UiBrushes.Get(theme.TextMuted),
                    Margin = new Thickness(2, 8, 0, 5)
                });

                if (_nearbyBtDevices.Count == 0)
                {
                    ControlsDetailListPanel.Children.Add(new TextBlock
                    {
                        Text = "Переведите устройство в режим сопряжения...",
                        FontSize = 11,
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        Margin = new Thickness(2, 0, 0, 6)
                    });
                }
                else
                {
                    Color okGreen = theme.IsLight ? Color.FromRgb(22, 148, 62) : Color.FromRgb(48, 209, 88);
                    var sortedNearby = _nearbyBtDevices.ToArray();
                    Array.Sort(sortedNearby, (a, b) =>
                    {
                        bool aUnnamed = a.Name.StartsWith("BLE · ", StringComparison.OrdinalIgnoreCase) ||
                                        a.Name.StartsWith("Bluetooth · ", StringComparison.OrdinalIgnoreCase) ||
                                        a.Name.Equals("Неизвестное устройство", StringComparison.OrdinalIgnoreCase);
                        bool bUnnamed = b.Name.StartsWith("BLE · ", StringComparison.OrdinalIgnoreCase) ||
                                        b.Name.StartsWith("Bluetooth · ", StringComparison.OrdinalIgnoreCase) ||
                                        b.Name.Equals("Неизвестное устройство", StringComparison.OrdinalIgnoreCase);
                        if (aUnnamed != bUnnamed) return aUnnamed ? 1 : -1;
                        int ar = a.RssiDbm ?? -999;
                        int br = b.RssiDbm ?? -999;
                        if (ar != br) return br.CompareTo(ar);
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    });
                    foreach (var dev in sortedNearby)
                    {
                        ControlsDetailListPanel.Children.Add(BuildBluetoothDeviceRow(dev, isNearby: true, theme, accent, btColor, okGreen));
                    }
                }
            }
        }

        private Border BuildBluetoothDeviceRow(BluetoothDeviceInfo dev, bool isNearby, ThemePalette theme, Color accent, Color btColor, Color okGreen)
        {
            var card = new Border
            {
                Background = UiBrushes.Get(theme.TileBg),
                BorderBrush = dev.IsConnected
                    ? UiBrushes.Get(Color.FromArgb(135, okGreen.R, okGreen.G, okGreen.B))
                    : UiBrushes.Get(theme.TileBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBadge = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Background = UiBrushes.Get(theme.InnerBg),
                BorderBrush = UiBrushes.Get(theme.CardBorder),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = GetBtCategoryGlyph(dev.Category),
                    FontFamily = UiBrushes.FluentIconFont,
                    FontSize = 13.5,
                    Foreground = UiBrushes.Get(dev.IsConnected ? okGreen : btColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconBadge, 0);
            grid.Children.Add(iconBadge);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            textStack.Children.Add(new TextBlock
            {
                Text = dev.Name,
                FontSize = 12,
                FontWeight = dev.IsConnected ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = UiBrushes.Get(theme.TextPrimary),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            string sub;
            if (isNearby)
            {
                string kind = dev.IsBle ? "BLE" : "Bluetooth";
                string sig = dev.RssiDbm.HasValue ? $" · {dev.RssiDbm.Value} дБм" : "";
                bool isMacPlaceholder = dev.Name.StartsWith("BLE · ", StringComparison.OrdinalIgnoreCase) ||
                                        dev.Name.StartsWith("Bluetooth · ", StringComparison.OrdinalIgnoreCase);
                string macSuffix = (!isMacPlaceholder && !string.IsNullOrEmpty(dev.MacLabel)) ? $" · {dev.MacLabel}" : "";
                sub = $"{kind}{sig}{macSuffix}";
            }
            else
            {
                sub = dev.IsConnected
                    ? (dev.BatteryPercent.HasValue ? $"Подключено · {dev.BatteryPercent}%" : "Подключено")
                    : (dev.BatteryPercent.HasValue ? $"Сопряжено · {dev.BatteryPercent}%" : "Сопряжено");
            }
            textStack.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 10,
                Foreground = UiBrushes.Get(dev.IsConnected ? okGreen : theme.TextMuted),
                Margin = new Thickness(0, 1, 0, 0)
            });
            Grid.SetColumn(textStack, 1);
            grid.Children.Add(textStack);

            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (isNearby)
            {
                var pairBtn = new Border
                {
                    Height = 26,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(10, 0, 10, 0),
                    Background = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)28 : (byte)40, accent.R, accent.G, accent.B)),
                    BorderBrush = UiBrushes.Get(Color.FromArgb(120, accent.R, accent.G, accent.B)),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = "Сопрячь",
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(accent),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                pairBtn.MouseLeftButtonDown += async (s, e) =>
                {
                    e.Handled = true;
                    ShowControlsBanner($"Сопряжение с «{dev.Name}»...");
                    var (ok, msg) = await _connectivityService.PairBluetoothDeviceAsync(dev.Id);
                    ShowControlsBanner(msg, isError: !ok);
                    if (ok) _nearbyBtDevices.RemoveAll(d => d.Id == dev.Id);
                    await RefreshControlsSnapshotsAsync(rescanWifi: false);
                };
                rightStack.Children.Add(pairBtn);
            }
            else
            {
                if (dev.IsConnected)
                {
                    rightStack.Children.Add(new Border
                    {
                        Height = 24,
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(9, 0, 9, 0),
                        Background = UiBrushes.Get(Color.FromArgb(30, okGreen.R, okGreen.G, okGreen.B)),
                        BorderBrush = UiBrushes.Get(Color.FromArgb(100, okGreen.R, okGreen.G, okGreen.B)),
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 5, 0),
                        Child = new TextBlock
                        {
                            Text = "Подключено",
                            FontSize = 10,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = UiBrushes.Get(okGreen),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    });
                }
                else
                {
                    var connBtn = new Border
                    {
                        Height = 26,
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(10, 0, 10, 0),
                        Background = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)28 : (byte)40, accent.R, accent.G, accent.B)),
                        BorderBrush = UiBrushes.Get(Color.FromArgb(120, accent.R, accent.G, accent.B)),
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 5, 0),
                        Cursor = Cursors.Hand,
                        Child = new TextBlock
                        {
                            Text = "Подключить",
                            FontSize = 10.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = UiBrushes.Get(accent),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    connBtn.MouseLeftButtonDown += async (s, e) =>
                    {
                        e.Handled = true;
                        ShowControlsBanner($"Подключение к «{dev.Name}»...");
                        var (ok, msg) = await _connectivityService.ConnectBluetoothDeviceAsync(dev);
                        ShowControlsBanner(msg, isError: !ok);
                        await Task.Delay(350);
                        await RefreshControlsSnapshotsAsync(rescanWifi: false);
                    };
                    rightStack.Children.Add(connBtn);
                }

                var unpairBtn = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(7),
                    Background = UiBrushes.Get(theme.InnerBg),
                    BorderBrush = UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = "Забыть устройство",
                    Child = new TextBlock
                    {
                        Text = "\uE711",
                        FontFamily = UiBrushes.FluentIconFont,
                        FontSize = 9.5,
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                unpairBtn.MouseLeftButtonDown += async (s, e) =>
                {
                    e.Handled = true;
                    ShowControlsBanner($"Удаление «{dev.Name}»...");
                    var (ok, msg) = await _connectivityService.UnpairBluetoothDeviceAsync(dev.Id);
                    ShowControlsBanner(msg, isError: !ok);
                    await RefreshControlsSnapshotsAsync(rescanWifi: false);
                };
                rightStack.Children.Add(unpairBtn);
            }

            Grid.SetColumn(rightStack, 2);
            grid.Children.Add(rightStack);
            card.Child = grid;
            return card;
        }

        #endregion

        private Border BuildCenteredStateCard(string glyph, string title, string subtitle, ThemePalette theme, string? btnText, Action? onClick)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 26, 16, 26) };
            stack.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = UiBrushes.FluentIconFont,
                FontSize = 26,
                Foreground = UiBrushes.Get(theme.TextMuted),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = UiBrushes.Get(theme.TextPrimary),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            stack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = UiBrushes.Get(theme.TextMuted),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 300,
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            if (!string.IsNullOrEmpty(btnText) && onClick != null)
            {
                Color acc = GetReadableAccent(theme, _userAccentColor);
                var btn = new Border
                {
                    Margin = new Thickness(0, 12, 0, 0),
                    Height = 28,
                    Padding = new Thickness(14, 0, 14, 0),
                    CornerRadius = new CornerRadius(8),
                    Background = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)28 : (byte)42, acc.R, acc.G, acc.B)),
                    BorderBrush = UiBrushes.Get(Color.FromArgb(125, acc.R, acc.G, acc.B)),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = btnText,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = UiBrushes.Get(acc),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                btn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    onClick();
                };
                stack.Children.Add(btn);
            }

            return new Border { Child = stack };
        }

        private static string GetWifiSignalGlyph(int percent) => percent switch
        {
            >= 75 => "\uE701",
            >= 50 => "\uE874",
            >= 25 => "\uE873",
            _ => "\uE872"
        };

        private static string GetBtCategoryGlyph(string category) => category switch
        {
            "Audio" => "\uE7F6",
            "Mouse" => "\uE962",
            "Keyboard" => "\uE765",
            "Gamepad" => "\uE7FC",
            "Phone" => "\uE8EA",
            _ => "\uE702"
        };
    }
}
