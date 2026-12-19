using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;
using Niobe.Windows;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace Niobe
{
    public partial class MainWindow
    {
        #region Tab Switching

        private void TabMain_Click(object sender, RoutedEventArgs e) => SwitchTab(0);
        private void TabClipboard_Click(object sender, RoutedEventArgs e) => SwitchTab(1);
        private void TabShelf_Click(object sender, RoutedEventArgs e) => SwitchTab(2);
        private void TabControls_Click(object sender, RoutedEventArgs e) => SwitchTab(3);
        private void TabTimer_Click(object sender, RoutedEventArgs e) => SwitchTab(4);

        private void SwitchTab(int index)
        {
            _activeTabIndex = index;
            _lastTabSwitchUtc = DateTime.UtcNow;
            MainTabView.Visibility = (index == 0) ? Visibility.Visible : Visibility.Collapsed;
            ClipboardTabView.Visibility = (index == 1) ? Visibility.Visible : Visibility.Collapsed;
            ShelfTabView.Visibility = (index == 2) ? Visibility.Visible : Visibility.Collapsed;
            ControlsTabView.Visibility = (index == 3) ? Visibility.Visible : Visibility.Collapsed;
            if (TimerTabView != null) TimerTabView.Visibility = (index == 4) ? Visibility.Visible : Visibility.Collapsed;
            if (WeatherTabView != null) WeatherTabView.Visibility = (index == 5) ? Visibility.Visible : Visibility.Collapsed;
            if (ToolsTabView != null) ToolsTabView.Visibility = (index == 6) ? Visibility.Visible : Visibility.Collapsed;
            if (ActionsTabView != null) ActionsTabView.Visibility = (index == 7) ? Visibility.Visible : Visibility.Collapsed;

            HighlightTabButton(TabMainBtn, index == 0);
            HighlightTabButton(TabClipboardBtn, index == 1);
            HighlightTabButton(TabShelfBtn, index == 2);
            HighlightTabButton(TabControlsBtn, index == 3);
            if (TabTimerBtn != null) HighlightTabButton(TabTimerBtn, index == 4);
            if (TabWeatherBtn != null) HighlightTabButton(TabWeatherBtn, index == 5);
            if (TabToolsBtn != null) HighlightTabButton(TabToolsBtn, index == 6);
            if (TabActionsBtn != null) HighlightTabButton(TabActionsBtn, index == 7);

            if (index != 3)
            {
                CloseWifiPasswordInput();
                StopBluetoothNearbyScan();
            }
            if (index != 7)
            {
                StopActionsTabTimer();
            }

            if (index == 6)
            {
                if (_hWnd != IntPtr.Zero) Win32.SetActivatable(_hWnd, true);
            }
            else if (!_isWifiPasswordOpen && _hWnd != IntPtr.Zero)
            {
                Keyboard.ClearFocus();
                Win32.SetActivatable(_hWnd, false);
            }

            if (index == 0)
            {
                _mediaService.RefreshTimeline();
                UpdatePlaybackProgressUI(_mediaService.Position, _mediaService.Duration);
            }
            else if (index == 1)
            {
                if (_clipboardDirty || ClipboardHistoryListContainer?.Children.Count == 0)
                {
                    RenderClipboardHistory();
                }
                _ = _clipboardService.RefreshAsync();
            }
            else if (index == 3)
            {
                OnControlsTabOpened();
            }
            else if (index == 4)
            {
                RenderTimerPresets();
                UpdateTimerTabUI();
            }
            else if (index == 5)
            {
                RenderWeatherUI();
                _ = RefreshWeatherAsync(force: false);
            }
            else if (index == 6)
            {
                OnToolsTabOpened();
            }
            else if (index == 7)
            {
                OnActionsTabOpened();
            }

            UpdateRenderLoopState();
            UpdatePlaybackTimelineTimerState();
        }

        private void HighlightTabButton(Button btn, bool isActive)
        {
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var activeBg = UiBrushes.Get(theme.NavActiveBg);
            if (btn == TabMainBtn)
            {
                btn.Background = isActive ? activeBg : Brushes.Transparent;
                btn.BorderThickness = isActive ? new Thickness(1) : new Thickness(0);
            }
            else
            {
                btn.Background = isActive ? activeBg : Brushes.Transparent;
                btn.Foreground = isActive ? UiBrushes.Get(theme.TextPrimary) : UiBrushes.Get(theme.TextSecondary);
            }
        }

        private void TabTools_Click(object sender, RoutedEventArgs e) => SwitchTab(6);
        private void TabActions_Click(object sender, RoutedEventArgs e) => SwitchTab(7);

        private void TabWeather_Click(object sender, RoutedEventArgs e) => SwitchTab(5);

        #endregion

        #region Window Top Controls, Quick Actions & Controls Tab

        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            _isPinned = !_isPinned;
            PinButton.Foreground = (System.Windows.Media.Brush)FindResource(_isPinned ? "ThemeAccentText" : "ThemeNavBtnFg");
            ShowTemporaryStatus(_isPinned ? "Niobe закреплена на экране" : "Режим автоскрытия активен");
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            _isPinned = false;
            CollapseNiobe();
        }

        private void TimerHideButton_Click(object sender, RoutedEventArgs e)
        {
            _hideTimer?.Stop();
            Visibility = Visibility.Collapsed;

            _hideTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(_settings.HideTimerSeconds)
            };
            _hideTimer.Tick += (s, ev) =>
            {
                _hideTimer.Stop();
                Visibility = Visibility.Visible;
                EnsureTopmost();
                ShowTemporaryStatus("Niobe снова активна");
            };
            _hideTimer.Start();
        }

        private async Task LaunchScreenClipHiddenAsync()
        {
            if (_isCaptureInProgress) return;
            _isCaptureInProgress = true;
            try
            {
                BeginHideForScreenCapture();
                await Task.Delay(180);

                Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });

                bool appeared = false;
                for (int i = 0; i < 25; i++)
                {
                    await Task.Delay(100);
                    if (ProcessHelper.HasProcess("ScreenClippingHost"))
                    {
                        appeared = true;
                        break;
                    }
                }

                if (appeared)
                {
                    for (int i = 0; i < 800; i++)
                    {
                        await Task.Delay(150);
                        if (!ProcessHelper.HasProcess("ScreenClippingHost"))
                            break;
                    }
                    await Task.Delay(120);
                }
            }
            catch { }
            finally
            {
                EndHideForScreenCapture(collapseIfUnpinned: true);
                _isCaptureInProgress = false;
                _idleTrimTimer.Stop();
                _idleTrimTimer.Start();
            }
        }

        private static bool IsWindowsCaptureOverlayActive()
        {
            if (ProcessHelper.HasProcess("ScreenClippingHost"))
                return true;

            IntPtr fg = Win32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            Win32.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0) return false;
            string? procName = ProcessHelper.TryGetProcessNameById(pid);
            if (string.IsNullOrEmpty(procName)) return false;

            if (string.Equals(procName, "ScreenClippingHost", StringComparison.OrdinalIgnoreCase) ||
                procName.StartsWith("PowerToys", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(procName, "SnippingTool", StringComparison.OrdinalIgnoreCase) &&
                Win32.GetWindowRect(fg, out Win32.RECT rect))
            {
                int width = rect.Width;
                int height = rect.Height;
                if (height >= 20 && height <= 180)
                    return true;

                foreach (var monitor in Win32.GetMonitors())
                {
                    if (monitor.Bounds.Width > 0 && monitor.Bounds.Height > 0 &&
                        width >= monitor.Bounds.Width * 0.85 &&
                        height >= monitor.Bounds.Height * 0.85)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private ScreenRecordOptions BuildRecordOptions(Int32Rect? region) =>
            new(
                PhysicalRegion: region,
                OutputFolder: NiobeSettingsService.GetEffectiveRecordingsFolder(_settings),
                Fps: _settings.RecordFps,
                Quality: _settings.RecordQuality,
                DrawMouse: _settings.RecordShowCursor,
                RecordSystemAudio: _settings.RecordSystemAudio,
                RecordMicrophone: _settings.RecordMicrophone,
                MicrophoneDeviceId: _settings.RecordMicDeviceId,
                MicrophoneGain: _settings.RecordMicGain);

        private static async Task<bool> TrySetClipboardImageAsync(BitmapSource bmp)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    Clipboard.SetImage(bmp);
                    return true;
                }
                catch
                {
                    await Task.Delay(40);
                }
            }
            return false;
        }

        private enum CaptureOcrTarget
        {
            Clipboard,
            Translator,
            TotpQr
        }

        private async Task LaunchNiobeCaptureAsync(CaptureOverlayMode mode, CaptureOcrTarget ocrTarget = CaptureOcrTarget.Clipboard)
        {
            if (_isCaptureInProgress) return;
            _isCaptureInProgress = true;
            bool returnExpanded = ocrTarget != CaptureOcrTarget.Clipboard;

            string screenshotsFolder = NiobeSettingsService.GetEffectiveScreenshotsFolder(_settings);
            CaptureOverlayResult? result = null;
            try
            {
                BeginHideForScreenCapture();
                await Task.Delay(160);

                var overlay = new ScreenCaptureOverlayWindow(mode, _userAccentColor, screenshotsFolder);
                overlay.ShowDialog();
                result = overlay.Result;
            }
            catch (Exception ex)
            {
                try
                {
                    string logPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Niobe", "error.log");
                    File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [Capture]\r\n{ex}\r\n\r\n");
                }
                catch { }
            }
            finally
            {
                EndHideForScreenCapture(collapseIfUnpinned: !returnExpanded);
                _isCaptureInProgress = false;
                _idleTrimTimer.Stop();
                _idleTrimTimer.Start();
            }

            if (result == null || result.Action == CaptureOverlayAction.Cancelled)
            {
                if (ocrTarget == CaptureOcrTarget.Translator)
                {
                    Visibility = Visibility.Visible;
                    if (_hWnd != IntPtr.Zero) Win32.ShowWindow(_hWnd, Win32.SW_SHOW);
                    SwitchTab(6);
                    _toolsMode = 0;
                    UpdateToolsModeUI();
                    if (!_isExpanded) ExpandNiobe();
                    EnsureTopmost();
                }
                else if (ocrTarget == CaptureOcrTarget.TotpQr)
                {
                    Visibility = Visibility.Visible;
                    if (_hWnd != IntPtr.Zero) Win32.ShowWindow(_hWnd, Win32.SW_SHOW);
                    SwitchTab(7);
                    if (!_isExpanded) ExpandNiobe();
                    EnsureTopmost();
                }
                return;
            }

            switch (result.Action)
            {
                case CaptureOverlayAction.Copied:
                    if (result.CroppedBitmap != null)
                    {
                        await TrySetClipboardImageAsync(result.CroppedBitmap);
                        try { SystemSounds.Asterisk.Play(); } catch { }
                    }
                    break;

                case CaptureOverlayAction.Saved:
                    if (result.CroppedBitmap != null)
                    {
                        await TrySetClipboardImageAsync(result.CroppedBitmap);
                        try { SystemSounds.Asterisk.Play(); } catch { }
                        ShowInfoBanner($"Снимок сохранён: {Path.GetFileName(result.SavedFilePath ?? "PNG")}", isError: false, durationSeconds: 4.5);
                    }
                    break;

                case CaptureOverlayAction.Pin:
                    if (result.CroppedBitmap != null)
                    {
                        var pinWin = new PinnedScreenshotWindow(result.CroppedBitmap, result.SelectedDipBounds, _userAccentColor, screenshotsFolder);
                        _pinnedScreenshots.Add(pinWin);
                        pinWin.Closed += (s, ev) => _pinnedScreenshots.Remove(pinWin);
                        pinWin.Show();
                    }
                    break;

                case CaptureOverlayAction.Ocr:
                    if (ocrTarget == CaptureOcrTarget.Translator)
                    {
                        Visibility = Visibility.Visible;
                        if (_hWnd != IntPtr.Zero) Win32.ShowWindow(_hWnd, Win32.SW_SHOW);
                        SwitchTab(6);
                        _toolsMode = 0;
                        UpdateToolsModeUI();
                        if (!_isExpanded) ExpandNiobe();
                        EnsureTopmost();

                        if (result.CroppedBitmap != null)
                        {
                            await TranslateBitmapAsync(result.CroppedBitmap, "С экрана");
                        }
                        else if (ToolsTranslateStatusText != null)
                        {
                            ToolsTranslateStatusText.Text = "Не удалось захватить область экрана";
                        }
                    }
                    else if (ocrTarget == CaptureOcrTarget.TotpQr)
                    {
                        Visibility = Visibility.Visible;
                        if (_hWnd != IntPtr.Zero) Win32.ShowWindow(_hWnd, Win32.SW_SHOW);
                        SwitchTab(7);
                        if (!_isExpanded) ExpandNiobe();
                        EnsureTopmost();

                        if (result.CroppedBitmap != null)
                        {
                            ImportTotpFromBitmap(result.CroppedBitmap);
                        }
                        else
                        {
                            ShowActionsFeedback("Не удалось захватить QR с экрана");
                        }
                    }
                    else if (result.CroppedBitmap != null)
                    {
                        var ocr = await OcrService.RecognizeBitmapAsync(result.CroppedBitmap);
                        if (ocr.Success && !string.IsNullOrWhiteSpace(ocr.Text))
                        {
                            try { Clipboard.SetText(ocr.Text); } catch { }
                            try { SystemSounds.Asterisk.Play(); } catch { }
                            ShowInfoBanner($"Текст распознан и скопирован ({ocr.Text.Length} симв.)", isError: false, durationSeconds: 4.5);
                        }
                        else
                        {
                            ShowInfoBanner(ocr.Error ?? "Текст не обнаружен", isError: true, durationSeconds: 5.0);
                        }
                    }
                    break;

                case CaptureOverlayAction.Record:
                    if (!_screenRecorder.StartRecording(BuildRecordOptions(result.SelectedPhysicalRect), out string? recError))
                    {
                        ShowInfoBanner(recError ?? "Не удалось начать запись", isError: true, durationSeconds: 6.0);
                    }
                    break;
            }
        }

        private void ScreenRecorder_RecordingStateChanged(bool isRecording, TimeSpan elapsed)
        {
            Dispatcher.BeginInvoke(() =>
            {
                bool changed = _isRecording != isRecording;
                _isRecording = isRecording;

                if (RecordingIndicatorChip != null)
                {
                    RecordingIndicatorChip.Visibility = isRecording ? Visibility.Visible : Visibility.Collapsed;
                }
                if (RecordingTimerText != null)
                {
                    RecordingTimerText.Text = elapsed.TotalHours >= 1
                        ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}"
                        : $"{(int)elapsed.TotalMinutes:D2}:{elapsed.Seconds:D2}";
                }
                if (RecordTileText != null && RecordTileIcon != null && RecordTileButton != null)
                {
                    RecordTileText.Text = isRecording ? "Остановить" : "Запись экрана";
                    RecordTileIcon.Text = isRecording ? "\uE71A" : "\uE7C8";
                    RecordTileButton.BorderBrush = isRecording
                        ? UiBrushes.Get(255, 69, 58)
                        : (System.Windows.Media.Brush)FindResource("ThemeTileBorder");
                }

                OnRecordingStateChangedForActivities(isRecording, elapsed);
                UpdateRenderLoopState();
            });
        }

        private void ScreenRecorder_RecordingFinished(string messageOrPath, bool isSuccess)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (isSuccess)
                {
                    try
                    {
                        var files = new StringCollection { messageOrPath };
                        Clipboard.SetFileDropList(files);
                    }
                    catch { }
                    try { SystemSounds.Asterisk.Play(); } catch { }
                    ShowInfoBanner($"Видео сохранено (в буфере): {Path.GetFileName(messageOrPath)}", isError: false, durationSeconds: 5.5);
                }
                else
                {
                    ShowInfoBanner(messageOrPath, isError: true, durationSeconds: 6.0);
                }
            });
        }

        private async void RecordingChip_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_screenRecorder.IsRecording)
            {
                await _screenRecorder.StopRecordingAsync();
            }
        }

        private async void ActionCropArea_Click(object sender, RoutedEventArgs e)
        {
            if (string.Equals(_settings.CaptureProvider, "Windows", StringComparison.OrdinalIgnoreCase))
            {
                await LaunchScreenClipHiddenAsync();
            }
            else
            {
                await LaunchNiobeCaptureAsync(CaptureOverlayMode.Region);
            }
        }

        private async void ActionFullScreen_Click(object sender, RoutedEventArgs e)
        {
            if (_isCaptureInProgress) return;
            _isCaptureInProgress = true;
            try
            {
                BeginHideForScreenCapture();
                await Task.Delay(180);

                Win32.RECT virt = Win32.GetVirtualScreenBounds();
                int virtLeft = virt.Left;
                int virtTop = virt.Top;
                int virtWidth = virt.Width;
                int virtHeight = virt.Height;

                using (var screenBmp = new Bitmap(virtWidth, virtHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(screenBmp))
                    {
                        g.CopyFromScreen(virtLeft, virtTop, 0, 0, new System.Drawing.Size(virtWidth, virtHeight), CopyPixelOperation.SourceCopy);
                    }

                    string screenshotsDir = NiobeSettingsService.GetEffectiveScreenshotsFolder(_settings);
                    if (!Directory.Exists(screenshotsDir))
                    {
                        Directory.CreateDirectory(screenshotsDir);
                    }
                    string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
                    string fullPath = Path.Combine(screenshotsDir, $"Снимок экрана {timestamp}.png");
                    screenBmp.Save(fullPath, System.Drawing.Imaging.ImageFormat.Png);

                    BitmapSource wpfBmp;
                    IntPtr hBitmap = screenBmp.GetHbitmap();
                    try
                    {
                        wpfBmp = Imaging.CreateBitmapSourceFromHBitmap(
                            hBitmap,
                            IntPtr.Zero,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        wpfBmp.Freeze();
                    }
                    finally
                    {
                        Win32.DeleteObject(hBitmap);
                    }
                    await TrySetClipboardImageAsync(wpfBmp);
                }

                try { SystemSounds.Asterisk.Play(); } catch { }
            }
            catch { }
            finally
            {
                EndHideForScreenCapture(collapseIfUnpinned: true);
                _isCaptureInProgress = false;
                _idleTrimTimer.Stop();
                _idleTrimTimer.Start();
            }
        }

        private async void ActionScreenText_Click(object sender, RoutedEventArgs e)
        {
            if (_isCaptureInProgress) return;
            _isCaptureInProgress = true;
            try
            {
                BeginHideForScreenCapture();
                await Task.Delay(180);

                Win32.SimulateWinShiftKey(Win32.VK_T);

                bool overlayOpened = false;
                for (int i = 0; i < 10; i++)
                {
                    await Task.Delay(100);
                    if (IsWindowsCaptureOverlayActive())
                    {
                        overlayOpened = true;
                        break;
                    }
                }

                if (!overlayOpened)
                {
                    Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
                    for (int i = 0; i < 20; i++)
                    {
                        await Task.Delay(100);
                        if (IsWindowsCaptureOverlayActive())
                        {
                            overlayOpened = true;
                            break;
                        }
                    }
                }

                if (overlayOpened)
                {
                    for (int i = 0; i < 400; i++)
                    {
                        await Task.Delay(150);
                        if (!IsWindowsCaptureOverlayActive())
                            break;
                    }
                    await Task.Delay(120);
                }
            }
            catch { }
            finally
            {
                EndHideForScreenCapture(collapseIfUnpinned: true);
                _isCaptureInProgress = false;
                _idleTrimTimer.Stop();
                _idleTrimTimer.Start();
            }
        }

        private void ActionQrCode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var qrWindow = new QrToolWindow
                {
                    Owner = this
                };
                qrWindow.Show();
            }
            catch { }
        }

        private async void ActionScreenRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_screenRecorder.IsRecording)
            {
                await _screenRecorder.StopRecordingAsync();
                return;
            }

            if (string.Equals(_settings.CaptureProvider, "Windows", StringComparison.OrdinalIgnoreCase))
            {
                await LaunchScreenClipHiddenAsync();
            }
            else if (string.Equals(_settings.RecordDefaultMode, "FullScreen", StringComparison.OrdinalIgnoreCase))
            {
                if (!_isPinned && _isExpanded)
                {
                    CollapseNiobe();
                }
                if (!_screenRecorder.StartRecording(BuildRecordOptions(null), out string? recError))
                {
                    ShowInfoBanner(recError ?? "Не удалось начать запись", isError: true, durationSeconds: 6.0);
                }
            }
            else
            {
                await LaunchNiobeCaptureAsync(CaptureOverlayMode.RecordRegion);
            }
        }

        private void ActionCommand_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "Shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}") { UseShellExecute = true });
            }
            catch { }
        }

        #endregion

        #region HAPP VPN Controls & Error Handling

        private static string NormalizeFlagCode(string flag)
        {
            if (string.IsNullOrWhiteSpace(flag)) return "VP";
            int firstCp = char.ConvertToUtf32(flag, 0);
            if (firstCp >= 0x1F1E6 && firstCp <= 0x1F1FF && flag.Length >= 4)
            {
                int secondCp = char.ConvertToUtf32(flag, 2);
                if (secondCp >= 0x1F1E6 && secondCp <= 0x1F1FF)
                {
                    char c1 = (char)('A' + (firstCp - 0x1F1E6));
                    char c2 = (char)('A' + (secondCp - 0x1F1E6));
                    return $"{c1}{c2}";
                }
            }
            return flag.Length <= 3 ? flag.ToUpperInvariant() : flag.Substring(0, 2).ToUpperInvariant();
        }

        public void ShowVpnErrorBanner(string message) => ShowInfoBanner(message, isError: true, durationSeconds: 12);

        public void ShowInfoBanner(string message, bool isError = false, double durationSeconds = 6)
        {
            Dispatcher.Invoke(() =>
            {
                if (VpnErrorBanner != null && VpnErrorBannerText != null)
                {
                    if (VpnErrorBadge != null && VpnErrorBadgeText != null)
                    {
                        VpnErrorBadge.Background = isError
                            ? UiBrushes.Get(224, 53, 53)
                            : UiBrushes.Get(48, 209, 88);
                        VpnErrorBadgeText.Text = isError ? "!" : "✓";
                    }

                    VpnErrorBannerText.Text = message;
                    VpnErrorBanner.Visibility = Visibility.Visible;

                    _errorBannerTimer?.Stop();
                    _errorBannerTimer = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromSeconds(durationSeconds)
                    };
                    _errorBannerTimer.Tick += (s, e) =>
                    {
                        _errorBannerTimer.Stop();
                        VpnErrorBanner.Visibility = Visibility.Collapsed;
                    };
                    _errorBannerTimer.Start();
                }
            });
        }

        private void VpnErrorBanner_Click(object sender, MouseButtonEventArgs e)
        {
            if (VpnErrorBanner != null)
            {
                _errorBannerTimer?.Stop();
                VpnErrorBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void VpnOpenSettings_Click(object sender, RoutedEventArgs e)
        {
            OpenSettingsDialog(SETTINGS_CAT_VPN);
        }

        private void VpnOpenSettings_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            OpenSettingsDialog(SETTINGS_CAT_VPN);
        }

        private void VpnInstallHapp_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            try
            {
                Process.Start(new ProcessStartInfo(HappVpnService.OfficialDownloadUrl) { UseShellExecute = true });
            }
            catch { }
        }

        private void VpnHideBlock_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _settings.ShowHappVpn = false;
            _settingsService.Save();
            ApplySettingsToUI();
        }

        private void UpdateVpnAvailabilityUI()
        {
            if (VpnMainContentGrid == null || VpnSetupPromptGrid == null) return;
            bool installed = HappVpnService.Instance.IsHappInstalled;
            VpnMainContentGrid.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
            VpnSetupPromptGrid.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void VpnRefreshButton_Click(object sender, RoutedEventArgs e)
        {
            if (!HappVpnService.Instance.IsHappInstalled)
            {
                UpdateVpnAvailabilityUI();
                ShowVpnErrorBanner("HAPP не найден — нажмите «Настроить»");
                return;
            }

            if (VpnRefreshRotate != null)
            {
                var rotateAnim = new DoubleAnimation(0, 720, TimeSpan.FromMilliseconds(1200))
                {
                    EasingFunction = MarqueeSineEase
                };
                VpnRefreshRotate.BeginAnimation(RotateTransform.AngleProperty, rotateAnim);
            }

            string? err = await HappVpnService.Instance.RefreshSubscriptionAsync();
            if (!string.IsNullOrEmpty(err))
            {
                ShowVpnErrorBanner(err);
            }
        }

        private async void VpnToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!HappVpnService.Instance.IsHappInstalled)
            {
                UpdateVpnAvailabilityUI();
                ShowVpnErrorBanner("HAPP не найден — нажмите «Настроить»");
                return;
            }

            bool isHappRunning = ProcessHelper.HasProcess("Happ");
            if (!isHappRunning)
            {
                if (VpnStatusText != null) VpnStatusText.Text = "ЗАПУСК...";
            }
            else
            {
                if (VpnStatusText != null) VpnStatusText.Text = HappVpnService.Instance.IsConnected ? "ОТКЛ..." : "ПОДКЛ...";
            }

            if (VpnIconPath != null) VpnIconPath.Stroke = UiBrushes.Get(0xFF, 0x9F, 0x0A);
            await HappVpnService.Instance.ToggleAsync();
        }

        private void VpnServer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag != null && int.TryParse(fe.Tag.ToString(), out int idx))
            {
                HappVpnService.Instance.SelectServer(idx);
            }
        }

        private Color GetVpnHighlightColor(ThemePalette theme)
        {
            if (string.Equals(_settings.HappVpnColorMode, "Green", StringComparison.OrdinalIgnoreCase))
            {
                return theme.IsLight ? Color.FromRgb(22, 148, 62) : Color.FromRgb(0x30, 0xD1, 0x58);
            }
            return GetReadableAccent(theme, _userAccentColor);
        }

        private void HappVpnCard_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accentColor = GetReadableAccent(theme, _userAccentColor);
            bool isGreen = string.Equals(_settings.HappVpnColorMode, "Green", StringComparison.OrdinalIgnoreCase);

            var menu = CreateThemedContextMenu(theme);
            menu.Items.Add(CreateThemedMenuItem("Акцентный цвет", !isGreen, theme, accentColor, () =>
            {
                _settings.HappVpnColorMode = "Accent";
                _settingsService.Save();
                ApplySettingsToUI();
            }));
            menu.Items.Add(CreateThemedMenuItem("Стандартный зелёный", isGreen, theme, accentColor, () =>
            {
                _settings.HappVpnColorMode = "Green";
                _settingsService.Save();
                ApplySettingsToUI();
            }));

            menu.PlacementTarget = HappVpnCard;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private void UpdateVpnUI(bool isConnected, HappServerProfile? selectedServer)
        {
            if (VpnToggleButton == null || VpnButtonGlowRing == null) return;

            UpdateVpnAvailabilityUI();
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);

            if (isConnected)
            {
                Color vpnCol = GetVpnHighlightColor(theme);
                var vpnBrush = UiBrushes.Get(vpnCol);
                VpnButtonGlowRing.Background = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)30 : (byte)44, vpnCol.R, vpnCol.G, vpnCol.B));
                VpnButtonGlowRing.BorderBrush = vpnBrush;
                VpnButtonGlowRing.BorderThickness = new Thickness(2.0);

                VpnIconPath.Stroke = vpnBrush;
                VpnStatusMiniDot.Fill = vpnBrush;
                VpnStatusText.Text = "АКТИВЕН";
                VpnStatusText.Foreground = vpnBrush;

                if (VpnErrorBanner != null) VpnErrorBanner.Visibility = Visibility.Collapsed;
            }
            else
            {
                VpnButtonGlowRing.Background = UiBrushes.Get(theme.InnerBg);
                VpnButtonGlowRing.BorderBrush = UiBrushes.Get(theme.CardBorder);
                VpnButtonGlowRing.BorderThickness = new Thickness(1.5);

                VpnIconPath.Stroke = UiBrushes.Get(theme.TextSecondary);
                VpnStatusMiniDot.Fill = UiBrushes.Get(theme.TextMuted);
                VpnStatusText.Text = "HAPP";
                VpnStatusText.Foreground = UiBrushes.Get(theme.TextMuted);
            }

            if (string.Equals(_settings.CompactIndicatorMode, "Vpn", StringComparison.OrdinalIgnoreCase))
            {
                UpdateCompactIndicator(force: true);
            }
        }

        private void UpdateVpnServersUI(List<HappServerProfile> servers)
        {
            UpdateVpnAvailabilityUI();
            if (VpnServerItemsPanel == null) return;

            VpnServerItemsPanel.Children.Clear();

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            if (servers == null || servers.Count == 0)
            {
                var emptyPrompt = new Border
                {
                    Background = UiBrushes.Get(theme.TileBg),
                    BorderBrush = UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 10, 8, 10),
                    Margin = new Thickness(2, 4, 2, 2),
                    Cursor = Cursors.Hand,
                    ToolTip = "Открыть настройки HAPP VPN"
                };
                emptyPrompt.Child = new TextBlock
                {
                    Text = "Нет серверов — нажмите, чтобы вставить подписку",
                    FontSize = 9.5,
                    Foreground = UiBrushes.Get(theme.IsLight ? DarkenForLightBg(_userAccentColor) : _userAccentColor),
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                emptyPrompt.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    OpenSettingsDialog(SETTINGS_CAT_VPN);
                };
                VpnServerItemsPanel.Children.Add(emptyPrompt);
                return;
            }

            var rowStyle = (Style)FindResource("ModernVpnServerButtonStyle");
            Color vpnCol = GetVpnHighlightColor(theme);
            var greenBrush = UiBrushes.Get(vpnCol);
            var selRowBg = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)32 : (byte)28, vpnCol.R, vpnCol.G, vpnCol.B));
            var selBadgeBg = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)36 : (byte)48, vpnCol.R, vpnCol.G, vpnCol.B));
            var selBadgeBorder = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)110 : (byte)96, vpnCol.R, vpnCol.G, vpnCol.B));
            var flagBrush = UiBrushes.Get(theme.TextMuted);
            var unselRadio = UiBrushes.Get(theme.TextMuted);
            var unselName = UiBrushes.Get(theme.TextSecondary);
            var selName = UiBrushes.Get(theme.TextPrimary);
            var unselBadgeBg = UiBrushes.Get(theme.TileBg);
            var unselBadgeBorder = UiBrushes.Get(theme.TileBorder);
            var unselPing = UiBrushes.Get(theme.TextMuted);

            for (int i = 0; i < servers.Count; i++)
            {
                var s = servers[i];
                bool selected = s.IsSelected;

                var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var radio = new System.Windows.Shapes.Ellipse
                {
                    Width = 5.5,
                    Height = 5.5,
                    Fill = selected ? greenBrush : unselRadio,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(radio, 0);
                grid.Children.Add(radio);

                var labelGrid = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
                labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var flagText = new TextBlock
                {
                    Text = NormalizeFlagCode(s.Flag),
                    Width = 20,
                    TextAlignment = TextAlignment.Center,
                    Foreground = flagBrush,
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(flagText, 0);
                labelGrid.Children.Add(flagText);

                var nameText = new TextBlock
                {
                    Text = s.Name,
                    ToolTip = string.IsNullOrEmpty(s.Host) ? s.Name : $"{s.Name} ({s.Host}:{s.Port})",
                    Foreground = selected ? selName : unselName,
                    FontSize = 10,
                    FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 0, 0)
                };
                Grid.SetColumn(nameText, 1);
                labelGrid.Children.Add(nameText);

                Grid.SetColumn(labelGrid, 1);
                grid.Children.Add(labelGrid);

                var pingBadge = new Border
                {
                    Background = selected ? selBadgeBg : unselBadgeBg,
                    BorderBrush = selected ? selBadgeBorder : unselBadgeBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 1, 4, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = s.PingMs > 0 ? $"{s.PingMs} ms" : "—",
                        Foreground = selected ? greenBrush : unselPing,
                        FontSize = 8.5,
                        FontWeight = selected ? FontWeights.Bold : FontWeights.Medium
                    }
                };
                Grid.SetColumn(pingBadge, 2);
                grid.Children.Add(pingBadge);

                var rowBorder = new Border
                {
                    IsHitTestVisible = false,
                    Background = selected ? selRowBg : Brushes.Transparent,
                    BorderBrush = selected ? greenBrush : Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 2.5, 6, 2.5),
                    Child = grid
                };

                var btn = new Button
                {
                    Style = rowStyle,
                    Tag = i,
                    Content = rowBorder,
                    Margin = (i == servers.Count - 1) ? new Thickness(0) : new Thickness(0, 0, 0, 2)
                };
                btn.Click += VpnServer_Click;

                VpnServerItemsPanel.Children.Add(btn);
            }
        }

        private BugReportWindow? _bugReportWindow;

        private void BugReportButton_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_bugReportWindow != null && _bugReportWindow.IsLoaded)
            {
                _bugReportWindow.Activate();
                return;
            }

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accent = GetReadableAccent(theme, _userAccentColor);
            bool syncConnected = (_syncService?.IsConnected == true) || (_directSyncClient?.IsConnected == true);
            string diagnostics = BugReportService.BuildDiagnosticsSummary(_settings, syncConnected, HappVpnService.Instance.IsConnected);

            _isFolderDialogOpen = true;
            var win = new BugReportWindow(diagnostics, accent, _settings.MonitorIndex);
            _bugReportWindow = win;
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_bugReportWindow, win))
                    _bugReportWindow = null;
                _isFolderDialogOpen = false;
                if (!_isPinned && _isExpanded && !PillBorder.IsMouseOver)
                {
                    _collapseDebounceTimer.Stop();
                    _collapseDebounceTimer.Start();
                }
            };
            win.Show();
            win.Activate();
        }

        #endregion
    }
}
