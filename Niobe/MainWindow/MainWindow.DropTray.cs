using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Niobe.Helpers;
using Niobe.Services;
using Niobe.Sync.Protocol;
using Niobe.Windows;

namespace Niobe
{
    public partial class MainWindow
    {
        private sealed class DropTrayFileItem
        {
            public string Id { get; init; } = Guid.NewGuid().ToString("N");
            public string FilePath { get; init; } = string.Empty;
            public string FileName { get; init; } = string.Empty;
            public long SizeBytes { get; init; }
            public string? SourceDeviceName { get; init; }
        }

        private readonly List<DropTrayFileItem> _shelfItems = new();
        private readonly Dictionary<string, TextBlock> _deviceChipStatusLabels = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _syncEventsBound = new();
        private readonly Dictionary<string, DateTime> _seenSyncPayloads = new();
        private readonly object _seenSyncLock = new();
        private System.Threading.CancellationTokenSource? _clipboardHistoryPushCts;
        private Point _shelfDragStartPoint;
        private bool _shelfDragCandidate;
        private DropTrayFileItem? _shelfDragItem;

        private void InitializeSyncService()
        {
            if (_syncEventsBound.Add("bound"))
            {
                _clipboardService.LocalEntryCaptured += OnLocalClipboardCapturedForSync;
                _clipboardService.HistoryUpdated += (s, e) => ScheduleBroadcastClipboardHistoryToRemote();
                _directSyncHost.PairingRequested += OnDirectPairingRequested;
                _iphoneAncsService.StatusChanged += (connected, status, devName) =>
                {
                    Dispatcher.BeginInvoke(() => OnIphoneAncsStatusUpdated(connected, status, devName));
                };
                _iphoneAncsService.NotificationReceived += (payload, fromId, fromName) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!TryMarkSyncPayloadSeen("ancs:" + payload.NotificationId)) return;
                        OnSyncNotificationReceived(payload, fromId, fromName, allowWithoutSyncEnabled: true);
                    });
                };
                _iphoneAncsService.NotificationRemoved += notifId =>
                {
                    Dispatcher.BeginInvoke(() => _toastHostWindow?.DismissById(notifId));
                };
                BindSyncClientEvents(_syncService);
                BindSyncClientEvents(_directSyncClient);
            }

            ApplySyncSettingsAndReconnect();
            ApplyIphoneAncsSettings();
            RenderShelfItems();
            RenderShelfDeviceTargets();
        }

        private void BindSyncClientEvents(NiobeSyncService svc)
        {
            svc.ConnectionStateChanged += (connected, status, activeUrl) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    var summary = GetCombinedConnectionSummary();
                    OnSyncConnectionStateUpdated(summary.Connected, summary.StatusText, summary.ActiveUrl);
                });
            };

            svc.DevicesUpdated += devices =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    RenderShelfDeviceTargets();
                    RenderShelfItems();
                    OnSyncDevicesUpdatedInSettings();
                    if (_isExpanded && _activeTabIndex == 1)
                    {
                        RenderClipboardHistory();
                    }
                    else
                    {
                        _clipboardDirty = true;
                    }
                });
            };

            svc.ClipboardReceived += (payload, fromName) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_settings.SyncEnabled || !_settings.SyncClipboard) return;
                    if (string.Equals(payload.Kind, "image", StringComparison.OrdinalIgnoreCase) && !_settings.SyncClipboardImages)
                        return;

                    string dedupeKey = "clip:" + (string.IsNullOrEmpty(payload.ContentHash)
                        ? SyncCryptoHelper.ComputeSha256Hex(payload.Text ?? payload.ImageBase64 ?? "")
                        : payload.ContentHash);
                    if (!TryMarkSyncPayloadSeen(dedupeKey)) return;

                    _clipboardService.ApplyRemoteEntry(payload, fromName);
                });
            };

            svc.NotificationReceived += (payload, fromId, fromName) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!TryMarkSyncPayloadSeen("notif:" + payload.NotificationId)) return;
                    OnSyncNotificationReceived(payload, fromId, fromName);
                });
            };

            svc.NotificationDismissedRemotely += notifId =>
            {
                Dispatcher.BeginInvoke(() => _toastHostWindow?.DismissById(notifId));
            };

            svc.FileOfferReceived += (offer, fromId, fromName) =>
            {
                if (!TryMarkSyncPayloadSeen("file:" + offer.Sha256 + ":" + offer.FileName)) return;
                _ = HandleIncomingFileOfferAsync(svc, offer, fromId, fromName);
            };

            svc.OpenUrlRequested += (url, fromName) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!TryMarkSyncPayloadSeen("url:" + url)) return;
                    if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                            ShowInfoBanner($"Открыта ссылка от {fromName}", isError: false, durationSeconds: 3.5);
                        }
                        catch { }
                    }
                });
            };

            svc.ClipboardHistoryRequested += (fromId, limit) =>
            {
                _ = Task.Run(async () =>
                {
                    var dtos = BuildClipboardHistoryDtos(limit);
                    await svc.SendClipboardHistoryAsync(dtos, string.IsNullOrWhiteSpace(fromId) ? null : fromId).ConfigureAwait(false);
                });
            };
        }

        private List<ClipboardHistoryItemDto> BuildClipboardHistoryDtos(int limit = 15)
        {
            int capped = Math.Clamp(limit, 1, 20);
            var snapshot = _clipboardService.GetEntriesSnapshot();
            var list = new List<ClipboardHistoryItemDto>(Math.Min(capped, snapshot.Count));

            foreach (var entry in snapshot.Take(capped))
            {
                if (entry.IsImage)
                {
                    string dim = (entry.ImageWidth > 0 && entry.ImageHeight > 0)
                        ? $"Изображение ({entry.ImageWidth}×{entry.ImageHeight})"
                        : "Изображение";
                    list.Add(new ClipboardHistoryItemDto
                    {
                        Id = entry.Id,
                        Kind = "image",
                        Text = null,
                        Preview = dim,
                        TimestampUtc = entry.Timestamp.ToUniversalTime(),
                        SourceDeviceName = entry.SourceDeviceName
                    });
                }
                else if (!string.IsNullOrWhiteSpace(entry.Text))
                {
                    string textVal = entry.Text;
                    if (System.Text.Encoding.UTF8.GetByteCount(textVal) > 16 * 1024)
                    {
                        int maxChars = Math.Min(textVal.Length, 4000);
                        textVal = textVal[..maxChars];
                    }

                    string preview = textVal
                        .Replace("\r\n", " ")
                        .Replace("\n", " ")
                        .Replace("\r", " ")
                        .Trim();
                    if (preview.Length > 120) preview = preview[..120] + "…";

                    list.Add(new ClipboardHistoryItemDto
                    {
                        Id = entry.Id,
                        Kind = "text",
                        Text = textVal,
                        Preview = preview,
                        TimestampUtc = entry.Timestamp.ToUniversalTime(),
                        SourceDeviceName = entry.SourceDeviceName
                    });
                }
            }

            return list;
        }

        private void ScheduleBroadcastClipboardHistoryToRemote()
        {
            if (!_settings.SyncEnabled || !_settings.SyncClipboard) return;
            if (!_directSyncClient.IsConnected && !_syncService.IsConnected) return;

            var nextCts = new System.Threading.CancellationTokenSource();
            var prev = System.Threading.Interlocked.Exchange(ref _clipboardHistoryPushCts, nextCts);
            try { prev?.Cancel(); prev?.Dispose(); } catch { }

            var token = nextCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(600, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                    var dtos = BuildClipboardHistoryDtos(15);
                    if (_directSyncClient.IsConnected && _directSyncClient.RemoteOnlineDevices.Count > 0)
                        await _directSyncClient.SendClipboardHistoryAsync(dtos).ConfigureAwait(false);
                    if (_syncService.IsConnected && _syncService.RemoteOnlineDevices.Count > 0)
                        await _syncService.SendClipboardHistoryAsync(dtos).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch { }
            }, token);
        }

        private async Task SendOpenUrlToPhoneAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            var remote = GetCombinedRemoteDevices();
            var target = remote.FirstOrDefault(d => string.Equals(d.Platform, "android", StringComparison.OrdinalIgnoreCase))
                         ?? remote.FirstOrDefault();
            if (target == null)
            {
                ShowInfoBanner("Нет подключённых устройств", isError: true, durationSeconds: 3.5);
                return;
            }

            var client = ResolveClientForDevice(target.DeviceId);
            bool ok = await client.SendOpenUrlAsync(url, target.DeviceId).ConfigureAwait(false);
            await Dispatcher.BeginInvoke(() =>
            {
                ShowInfoBanner(
                    ok ? $"Ссылка отправлена на {target.DeviceName}" : "Не удалось отправить ссылку",
                    isError: !ok,
                    durationSeconds: 3.5);
            });
        }

        private bool TryMarkSyncPayloadSeen(string key)
        {
            if (string.IsNullOrEmpty(key)) return true;
            var now = DateTime.UtcNow;
            lock (_seenSyncLock)
            {
                if (_seenSyncPayloads.Count > 128)
                {
                    foreach (var k in _seenSyncPayloads.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList())
                    {
                        _seenSyncPayloads.Remove(k);
                    }
                }

                if (_seenSyncPayloads.TryGetValue(key, out var expires) && expires > now)
                {
                    return false;
                }

                _seenSyncPayloads[key] = now.AddSeconds(12);
                return true;
            }
        }

        private void ApplyIphoneAncsSettings()
        {
            if (_settings.IphoneAncsEnabled)
            {
                _iphoneAncsService.Start(_settings.IphoneAncsDeviceId);
            }
            else
            {
                _ = _iphoneAncsService.StopAsync();
            }
        }

        private void ApplySyncSettingsAndReconnect()
        {
            _ = ApplySyncSettingsInternalAsync();
        }

        private async Task ApplySyncSettingsInternalAsync()
        {
            if (!_settings.SyncEnabled)
            {
                await _directSyncClient.StopAsync();
                await _directSyncHost.StopAsync();
                _syncService.Configure(_settings);
                await _syncService.StopAsync();

                await Dispatcher.BeginInvoke(() =>
                {
                    var summary = GetCombinedConnectionSummary();
                    OnSyncConnectionStateUpdated(summary.Connected, summary.StatusText, summary.ActiveUrl);
                    RenderShelfDeviceTargets();
                    OnSyncDevicesUpdatedInSettings();
                });
                return;
            }

            if (string.IsNullOrWhiteSpace(_settings.SyncSecret))
            {
                _settings.SyncSecret = SyncCryptoHelper.GenerateSecret();
                _settingsService.Save();
            }

            bool isDirectMode = !string.Equals(_settings.SyncMode, "Server", StringComparison.OrdinalIgnoreCase);
            if (isDirectMode)
            {
                await _directSyncHost.StartAsync(
                    _settings.SyncDirectPort,
                    _settings.SyncSecret,
                    _settings.SyncDeviceName,
                    _settings.SyncServerUrl);

                if (_directSyncHost.IsRunning)
                {
                    var localCfg = new NiobeSettings
                    {
                        SyncEnabled = true,
                        SyncDeviceId = _settings.SyncDeviceId,
                        SyncDeviceName = _settings.SyncDeviceName,
                        SyncServerUrl = $"http://127.0.0.1:{_directSyncHost.Port}",
                        SyncLocalServerUrl = string.Empty,
                        SyncSecret = _settings.SyncSecret
                    };
                    await _directSyncClient.ReconnectAsync(localCfg);
                }
                else
                {
                    await _directSyncClient.StopAsync();
                }

                // Hybrid mode: if a fallback remote Relay URL is also entered, run remote client in parallel
                if (!string.IsNullOrWhiteSpace(_settings.SyncServerUrl))
                {
                    var relayCfg = new NiobeSettings
                    {
                        SyncEnabled = true,
                        SyncDeviceId = _settings.SyncDeviceId,
                        SyncDeviceName = _settings.SyncDeviceName,
                        SyncServerUrl = _settings.SyncServerUrl,
                        SyncLocalServerUrl = string.Empty,
                        SyncSecret = _settings.SyncSecret
                    };
                    await _syncService.ReconnectAsync(relayCfg);
                }
                else
                {
                    _syncService.Configure(new NiobeSettings { SyncEnabled = false });
                    await _syncService.StopAsync();
                }
            }
            else
            {
                await _directSyncClient.StopAsync();
                await _directSyncHost.StopAsync();
                await _syncService.ReconnectAsync(_settings);
            }

            await Dispatcher.BeginInvoke(() =>
            {
                var summary = GetCombinedConnectionSummary();
                OnSyncConnectionStateUpdated(summary.Connected, summary.StatusText, summary.ActiveUrl);
                RenderShelfDeviceTargets();
                OnSyncDevicesUpdatedInSettings();
            });
        }

        private (bool Connected, string StatusText, string? ActiveUrl) GetCombinedConnectionSummary()
        {
            if (!_settings.SyncEnabled)
                return (false, "Отключено", null);

            bool isDirectMode = !string.Equals(_settings.SyncMode, "Server", StringComparison.OrdinalIgnoreCase);
            if (isDirectMode)
            {
                if (!_directSyncHost.IsRunning)
                {
                    return (false, $"Ошибка локального порта: {_directSyncHost.LastError ?? "занят"}", null);
                }

                string urlSummary = _directSyncHost.LocalUrl;
                if (_syncService.IsConnected && !string.IsNullOrWhiteSpace(_syncService.ActiveServerUrl))
                {
                    urlSummary += $" + Relay ({_syncService.ActiveServerUrl})";
                    return (true, "Direct + Relay активны", urlSummary);
                }

                return (_directSyncClient.IsConnected,
                    _directSyncClient.IsConnected ? "ПК готов (Wi-Fi / LAN)" : _directSyncClient.StatusText,
                    urlSummary);
            }

            return (_syncService.IsConnected, _syncService.StatusText, _syncService.ActiveServerUrl);
        }

        private List<SyncDeviceInfo> GetCombinedRemoteDevices()
        {
            var merged = new Dictionary<string, SyncDeviceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var dev in _directSyncClient.RemoteOnlineDevices)
            {
                merged[dev.DeviceId] = dev;
            }
            foreach (var dev in _syncService.RemoteOnlineDevices)
            {
                merged.TryAdd(dev.DeviceId, dev);
            }
            return merged.Values.OrderBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private NiobeSyncService ResolveClientForDevice(string? targetDeviceId)
        {
            if (!string.IsNullOrWhiteSpace(targetDeviceId) &&
                _directSyncClient.IsConnected &&
                _directSyncClient.RemoteOnlineDevices.Any(d => string.Equals(d.DeviceId, targetDeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                return _directSyncClient;
            }

            if (!string.IsNullOrWhiteSpace(targetDeviceId) &&
                _syncService.IsConnected &&
                _syncService.RemoteOnlineDevices.Any(d => string.Equals(d.DeviceId, targetDeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                return _syncService;
            }

            return _directSyncClient.IsConnected ? _directSyncClient : _syncService;
        }

        private NotificationToastHostWindow EnsureToastHostWindow()
        {
            if (_toastHostWindow == null)
            {
                _toastHostWindow = new NotificationToastHostWindow();
                _toastHostWindow.SetMonitorIndex(_settings.MonitorIndex);
                _toastHostWindow.SetTheme(NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness));
                _toastHostWindow.ReplyRequested += (targetId, notifId, replyText) =>
                {
                    _ = Task.Run(async () =>
                    {
                        var cli = ResolveClientForDevice(targetId);
                        await cli.SendNotificationReplyAsync(targetId, notifId, replyText).ConfigureAwait(false);
                    });
                };
                _toastHostWindow.DismissedByUser += (targetId, notifId) =>
                {
                    _ = Task.Run(async () =>
                    {
                        if (string.Equals(targetId, "iphone-ancs", StringComparison.OrdinalIgnoreCase) &&
                            notifId.StartsWith("ancs-", StringComparison.OrdinalIgnoreCase) &&
                            uint.TryParse(notifId[5..], out uint uid))
                        {
                            await _iphoneAncsService.DismissNotificationOnIphoneAsync(uid).ConfigureAwait(false);
                            return;
                        }

                        var cli = ResolveClientForDevice(targetId);
                        await cli.SendNotificationDismissAsync(targetId, notifId).ConfigureAwait(false);
                    });
                };
            }
            else
            {
                _toastHostWindow.SetMonitorIndex(_settings.MonitorIndex);
            }

            return _toastHostWindow;
        }

        private void OnLocalClipboardCapturedForSync(ClipboardEntry entry)
        {
            if (!_settings.SyncEnabled || !_settings.SyncClipboard) return;
            if (!_directSyncClient.IsConnected && !_syncService.IsConnected) return;

            if (entry.IsImage)
            {
                byte[]? syncImgBytes = _settings.SyncClipboardImages && entry.HasImage ? entry.LoadImageBytes() : null;
                if (syncImgBytes != null && syncImgBytes.Length > 0)
                {
                    if (_directSyncClient.IsConnected)
                        _ = _directSyncClient.SendClipboardImageAsync(syncImgBytes, entry.ImageWidth, entry.ImageHeight);
                    if (_syncService.IsConnected)
                        _ = _syncService.SendClipboardImageAsync(syncImgBytes, entry.ImageWidth, entry.ImageHeight);
                }
            }
            else if (!string.IsNullOrWhiteSpace(entry.Text))
            {
                if (_directSyncClient.IsConnected)
                    _ = _directSyncClient.SendClipboardTextAsync(entry.Text);
                if (_syncService.IsConnected)
                    _ = _syncService.SendClipboardTextAsync(entry.Text);
            }
        }

        private void OnDirectPairingRequested(LocalDirectSyncHost.DirectPairingRequestInfo req)
        {
            Dispatcher.BeginInvoke(() =>
            {
                var host = EnsureToastHostWindow();
                host.ShowPairingRequest(
                    req.RequestId,
                    req.DeviceName,
                    req.RemoteIp,
                    req.VerificationCode,
                    approved =>
                    {
                        if (approved)
                        {
                            if (_directSyncHost.ApprovePairing(req.RequestId))
                            {
                                ShowInfoBanner($"Подключено устройство «{req.DeviceName}»", isError: false, durationSeconds: 4.0);
                            }
                        }
                        else
                        {
                            _directSyncHost.RejectPairing(req.RequestId);
                        }
                    });
            });
        }

        private void OnSyncNotificationReceived(
            NotificationSyncPayload payload,
            string fromDeviceId,
            string fromDeviceName,
            bool allowWithoutSyncEnabled = false)
        {
            if ((!_settings.SyncEnabled && !allowWithoutSyncEnabled) || !_settings.SyncNotifications)
                return;

            string? otp = !string.IsNullOrWhiteSpace(payload.OtpCode)
                ? payload.OtpCode.Trim()
                : SyncCryptoHelper.ExtractOtpCode(payload.Title, payload.Body);

            if (_settings.SyncAutoCopyOtp && !string.IsNullOrEmpty(otp))
            {
                try { Clipboard.SetText(otp); } catch { }
            }

            var (cleanAppName, cleanAccent, _) = WindowsNotificationService.NormalizeAppInfo(payload.AppPackage, payload.AppName);
            string effectiveAccent = string.IsNullOrWhiteSpace(payload.AccentHex) ? cleanAccent : payload.AccentHex;

            var normalizedPayload = new NotificationSyncPayload
            {
                NotificationId = payload.NotificationId,
                AppPackage = payload.AppPackage,
                AppName = cleanAppName,
                AppIconBase64 = payload.AppIconBase64,
                Title = payload.Title,
                Body = payload.Body,
                CanReply = payload.CanReply,
                OtpCode = otp,
                AccentHex = effectiveAccent,
                TimestampUtc = payload.TimestampUtc
            };

            NotificationSoundService.PlayNotification(_settings);
            var host = EnsureToastHostWindow();
            host.ShowNotification(
                normalizedPayload,
                fromDeviceId,
                fromDeviceName,
                localFilePath: null,
                iconFilePath: null,
                onCardClick: () => WindowsNotificationService.TryOpenOrFocusApp(payload.AppPackage, cleanAppName));
        }

        private async Task HandleIncomingFileOfferAsync(NiobeSyncService sourceClient, FileOfferPayload offer, string fromDeviceId, string fromDeviceName)
        {
            if (!_settings.SyncEnabled || !_settings.SyncFiles)
                return;

            string destFolder = NiobeSettingsService.GetEffectiveSyncDownloadsFolder(_settings);
            string? localPath = await sourceClient.DownloadFileAsync(offer, destFolder).ConfigureAwait(false);
            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
                return;

            // Feature #1: Auto-copied phone screenshots also go straight into PC clipboard for immediate Ctrl+V
            try
            {
                string ext = Path.GetExtension(localPath).ToLowerInvariant();
                bool isScreenshot = (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".webp") &&
                                    offer.FileName.Contains("screenshot", StringComparison.OrdinalIgnoreCase) &&
                                    new FileInfo(localPath).Length <= 6L * 1024 * 1024;
                if (isScreenshot && _settings.SyncClipboard && _settings.SyncClipboardImages)
                {
                    byte[] imgBytes = await File.ReadAllBytesAsync(localPath).ConfigureAwait(false);
                    string hash = string.IsNullOrWhiteSpace(offer.Sha256)
                        ? SyncCryptoHelper.ComputeSha256Hex(imgBytes)
                        : offer.Sha256;
                    await Dispatcher.BeginInvoke(() =>
                    {
                        _clipboardService.ApplyRemoteEntry(new ClipboardSyncPayload
                        {
                            Kind = "image",
                            ImageBase64 = Convert.ToBase64String(imgBytes),
                            ContentHash = hash
                        }, fromDeviceName);
                    });
                }
            }
            catch { }

            await Dispatcher.BeginInvoke(() =>
            {
                AddFileToShelf(localPath, fromDeviceName);

                if (_settings.SyncNotifications)
                {
                    NotificationSoundService.PlayNotification(_settings);
                    var host = EnsureToastHostWindow();
                    var notif = new NotificationSyncPayload
                    {
                        NotificationId = "file-" + offer.FileId,
                        AppName = "DropTray · Файл получен",
                        Title = offer.FileName,
                        Body = $"{FormatFileSize(offer.SizeBytes)} · сохранён в папку загрузок и добавлен на полку",
                        CanReply = false,
                        AccentHex = "#30D158",
                        TimestampUtc = DateTimeOffset.UtcNow
                    };
                    host.ShowNotification(notif, fromDeviceId, fromDeviceName, localPath);
                }
            });
        }

        private void ShowLocalDemoToast()
        {
            var demo = new NotificationSyncPayload
            {
                NotificationId = "demo-" + Guid.NewGuid().ToString("N")[..6],
                AppPackage = "org.telegram.messenger",
                AppName = "Telegram",
                Title = "Код подтверждения входа",
                Body = "Ваш одноразовый код: 593014. Никому не передавайте этот код.",
                CanReply = true,
                OtpCode = "593014",
                AccentHex = string.Format("#{0:X2}{1:X2}{2:X2}", _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                TimestampUtc = DateTimeOffset.UtcNow
            };
            OnSyncNotificationReceived(demo, string.Empty, "Android (тест)", allowWithoutSyncEnabled: true);
        }

        #region DropTray Drag & Drop

        private void Pill_DragEnter(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            e.Effects = DragDropEffects.Copy;
            e.Handled = true;

            _isDraggingExternalFile = true;
            _collapseDebounceTimer.Stop();

            if (_isExpanded && _activeTabIndex == 6 && _toolsMode == 0 && HasImageFileDrop(e.Data))
            {
                HighlightTranslateDropZone(true);
                return;
            }

            if (!_isExpanded)
            {
                ExpandNiobe();
            }

            SwitchTab(2);
            HighlightShelfDropZone(true);
        }

        private void Pill_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }

        private void Pill_DragLeave(object sender, DragEventArgs e)
        {
            Point pt = e.GetPosition(PillBorder);
            if (pt.X <= 0 || pt.Y <= 0 || pt.X >= PillBorder.ActualWidth || pt.Y >= PillBorder.ActualHeight)
            {
                _isDraggingExternalFile = false;
                HighlightShelfDropZone(false);
                HighlightTranslateDropZone(false);
                if (!_isPinned && _isExpanded)
                {
                    _collapseDebounceTimer.Start();
                }
            }
        }

        private void Pill_Drop(object sender, DragEventArgs e)
        {
            _isDraggingExternalFile = false;
            HighlightShelfDropZone(false);
            HighlightTranslateDropZone(false);

            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            e.Handled = true;
            if (_isExpanded && _activeTabIndex == 6 && _toolsMode == 0 && TryGetFirstImageFileFromDrop(e.Data, out string imgPath))
            {
                _ = TranslateImageFileAsync(imgPath);
                return;
            }
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                AddFilesToShelf(paths, sourceDeviceName: null);
            }
        }

        private void HighlightShelfDropZone(bool active)
        {
            if (ShelfCardBorder == null) return;
            if (active)
            {
                ShelfCardBorder.BorderBrush = UiBrushes.Get(_userAccentColor);
                ShelfCardBorder.BorderThickness = new Thickness(1.6);
            }
            else
            {
                var palette = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
                ShelfCardBorder.BorderBrush = UiBrushes.Get(palette.CardBorder);
                ShelfCardBorder.BorderThickness = new Thickness(1);
            }
        }

        private void ShelfAddFile_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _isFolderDialogOpen = true;
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = "Добавить файлы в DropTray",
                    Multiselect = true,
                    CheckFileExists = true
                };
                if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
                {
                    AddFilesToShelf(dlg.FileNames, sourceDeviceName: null);
                }
            }
            finally
            {
                _isFolderDialogOpen = false;
            }
        }

        private void ShelfClear_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _shelfItems.Clear();
            RenderShelfItems();
        }

        private void AddFilesToShelf(IEnumerable<string> paths, string? sourceDeviceName)
        {
            int added = 0;
            foreach (string rawPath in paths)
            {
                if (AddFileToShelfInternal(rawPath, sourceDeviceName))
                {
                    added++;
                }
            }

            if (added > 0)
            {
                RenderShelfItems();
            }
        }

        private void AddFileToShelf(string path, string? sourceDeviceName)
        {
            if (AddFileToShelfInternal(path, sourceDeviceName))
            {
                RenderShelfItems();
            }
        }

        private bool AddFileToShelfInternal(string path, string? sourceDeviceName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return false;

                string full = Path.GetFullPath(path);
                if (_shelfItems.Any(i => string.Equals(i.FilePath, full, StringComparison.OrdinalIgnoreCase)))
                    return false;

                var info = new FileInfo(full);
                _shelfItems.Insert(0, new DropTrayFileItem
                {
                    FilePath = full,
                    FileName = info.Name,
                    SizeBytes = info.Length,
                    SourceDeviceName = sourceDeviceName
                });

                if (_shelfItems.Count > 30)
                {
                    _shelfItems.RemoveRange(30, _shelfItems.Count - 30);
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private void RenderShelfDeviceTargets()
        {
            if (ShelfDevicesBar == null || ShelfDevicesPanel == null) return;

            ShelfDevicesPanel.Children.Clear();
            _deviceChipStatusLabels.Clear();

            var remoteDevices = GetCombinedRemoteDevices();
            if (remoteDevices.Count == 0)
            {
                ShelfDevicesBar.Visibility = Visibility.Collapsed;
                return;
            }

            ShelfDevicesBar.Visibility = Visibility.Visible;
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var chipBg = UiBrushes.Get(theme.TileBg);
            var chipBorder = UiBrushes.Get(theme.TileBorder);
            var chipHoverBg = UiBrushes.Get(theme.TileHoverBg);
            var accentFg = UiBrushes.Get(theme.IsLight ? DarkenForLightBg(_userAccentColor) : _userAccentColor);
            var onlineBrush = UiBrushes.Get(theme.IsLight ? Color.FromRgb(22, 138, 62) : Color.FromRgb(126, 224, 152));
            var devNameFg = UiBrushes.Get(theme.TextPrimary);

            foreach (var dev in remoteDevices)
            {
                var capturedDev = dev;
                string glyph = string.Equals(dev.Platform, "android", StringComparison.OrdinalIgnoreCase) ? "\uE8EA" : "\uE7F4";
                string statusSub = dev.BatteryPercent.HasValue ? $"{dev.BatteryPercent}%" : "онлайн";

                var statusText = new TextBlock
                {
                    Text = statusSub,
                    Foreground = onlineBrush,
                    FontSize = 9.5,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _deviceChipStatusLabels[dev.DeviceId] = statusText;

                var chip = new Border
                {
                    Height = 28,
                    CornerRadius = new CornerRadius(9),
                    Background = chipBg,
                    BorderBrush = chipBorder,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(0, 0, 6, 4),
                    Cursor = Cursors.Hand,
                    AllowDrop = true,
                    ToolTip = $"Перетащите файл сюда или нажмите, чтобы отправить на {dev.DeviceName}"
                };

                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new TextBlock
                {
                    Text = glyph,
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = accentFg,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(new TextBlock
                {
                    Text = dev.DeviceName,
                    Foreground = devNameFg,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(statusText);
                chip.Child = row;

                chip.DragEnter += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        chip.BorderBrush = UiBrushes.Get(_userAccentColor);
                        chip.Background = chipHoverBg;
                        e.Effects = DragDropEffects.Copy;
                        e.Handled = true;
                    }
                };
                chip.DragOver += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effects = DragDropEffects.Copy;
                        e.Handled = true;
                    }
                };
                chip.DragLeave += (s, e) =>
                {
                    chip.BorderBrush = chipBorder;
                    chip.Background = chipBg;
                };
                chip.Drop += async (s, e) =>
                {
                    chip.BorderBrush = chipBorder;
                    chip.Background = chipBg;
                    _isDraggingExternalFile = false;
                    HighlightShelfDropZone(false);

                    if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                        e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                    {
                        e.Handled = true;
                        AddFilesToShelf(files, sourceDeviceName: null);
                        await SendFilesToDeviceAsync(files, capturedDev);
                    }
                };
                chip.MouseLeftButtonDown += async (s, e) =>
                {
                    e.Handled = true;
                    if (_shelfItems.Count > 0)
                    {
                        await SendFilesToDeviceAsync(new[] { _shelfItems[0].FilePath }, capturedDev);
                    }
                    else
                    {
                        _isFolderDialogOpen = true;
                        string[]? picked = null;
                        try
                        {
                            var dlg = new OpenFileDialog
                            {
                                Title = $"Отправить файл на {capturedDev.DeviceName}",
                                Multiselect = true,
                                CheckFileExists = true
                            };
                            if (dlg.ShowDialog() == true) picked = dlg.FileNames;
                        }
                        finally
                        {
                            _isFolderDialogOpen = false;
                        }

                        if (picked != null && picked.Length > 0)
                        {
                            AddFilesToShelf(picked, sourceDeviceName: null);
                            await SendFilesToDeviceAsync(picked, capturedDev);
                        }
                    }
                };

                ShelfDevicesPanel.Children.Add(chip);
            }
        }

        private async Task SendFilesToDeviceAsync(IEnumerable<string> paths, SyncDeviceInfo target)
        {
            var client = ResolveClientForDevice(target.DeviceId);
            if (!client.IsConnected)
            {
                ShowInfoBanner("Нет подключения к серверу синхронизации", isError: true, durationSeconds: 4.5);
                return;
            }

            foreach (string raw in paths)
            {
                if (!File.Exists(raw)) continue;

                bool ok = await client.SendFileAsync(raw, target.DeviceId, progress =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_deviceChipStatusLabels.TryGetValue(target.DeviceId, out var lbl))
                        {
                            lbl.Text = $"{Math.Clamp((int)Math.Round(progress * 100), 0, 100)}%";
                        }
                    });
                });

                await Dispatcher.BeginInvoke(() =>
                {
                    if (_deviceChipStatusLabels.TryGetValue(target.DeviceId, out var lbl))
                    {
                        lbl.Text = target.BatteryPercent.HasValue ? $"{target.BatteryPercent}%" : "онлайн";
                    }

                    ShowInfoBanner(
                        ok ? $"Отправлено на {target.DeviceName}: {Path.GetFileName(raw)}" : $"Не удалось отправить {Path.GetFileName(raw)}",
                        isError: !ok,
                        durationSeconds: 4.0);
                });
            }
        }

        private void OpenShelfFile(DropTrayFileItem item)
        {
            if (!File.Exists(item.FilePath))
            {
                ShowInfoBanner($"Файл не найден: {item.FileName}", isError: true, durationSeconds: 3.5);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true });
            }
            catch
            {
                ShowInfoBanner($"Не удалось открыть файл: {item.FileName}", isError: true, durationSeconds: 3.5);
            }
        }

        private void RenderShelfItems()
        {
            if (ShelfItemsPanel == null || ShelfEmptyState == null || ShelfItemsScroll == null || ShelfCountText == null)
                return;

            ShelfItemsPanel.Children.Clear();
            ShelfCountText.Text = _shelfItems.Count.ToString();

            if (_shelfItems.Count == 0)
            {
                ShelfEmptyState.Visibility = Visibility.Visible;
                ShelfItemsScroll.Visibility = Visibility.Collapsed;
                return;
            }

            ShelfEmptyState.Visibility = Visibility.Collapsed;
            ShelfItemsScroll.Visibility = Visibility.Visible;

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var cardBg = UiBrushes.Get(theme.TileBg);
            var cardBorderNormal = UiBrushes.Get(theme.TileBorder);
            var cardBgHover = UiBrushes.Get(theme.TileHoverBg);
            var cardBorderHover = UiBrushes.Get(theme.PillBorder);
            var titleFg = UiBrushes.Get(theme.TextPrimary);
            var subFg = UiBrushes.Get(theme.TextMuted);
            var btnBg = UiBrushes.Get(theme.InnerBg);
            var btnBorder = UiBrushes.Get(theme.CardBorder);
            var btnFg = UiBrushes.Get(theme.TextSecondary);
            var accentFg = UiBrushes.Get(theme.IsLight ? DarkenForLightBg(_userAccentColor) : _userAccentColor);
            var sendBg = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)32 : (byte)46, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B));
            var sendBorder = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)110 : (byte)125, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B));
            var remoteDevices = GetCombinedRemoteDevices();

            foreach (var item in _shelfItems)
            {
                var captured = item;
                var card = new Border
                {
                    Background = cardBg,
                    BorderBrush = cardBorderNormal,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6),
                    Cursor = Cursors.Hand,
                    ToolTip = "Двойной клик: открыть · Потяните, чтобы перетащить в другое окно"
                };

                card.MouseEnter += (s, e) =>
                {
                    card.Background = cardBgHover;
                    card.BorderBrush = cardBorderHover;
                };
                card.MouseLeave += (s, e) =>
                {
                    card.Background = cardBg;
                    card.BorderBrush = cardBorderNormal;
                };

                card.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    if (e.ClickCount == 2)
                    {
                        _shelfDragCandidate = false;
                        _shelfDragItem = null;
                        e.Handled = true;
                        OpenShelfFile(captured);
                        return;
                    }
                    _shelfDragStartPoint = e.GetPosition(null);
                    _shelfDragCandidate = true;
                    _shelfDragItem = captured;
                };
                card.MouseLeftButtonUp += (s, e) =>
                {
                    _shelfDragCandidate = false;
                    _shelfDragItem = null;
                };
                card.MouseMove += (s, e) =>
                {
                    if (!_shelfDragCandidate || !ReferenceEquals(_shelfDragItem, captured) || e.LeftButton != MouseButtonState.Pressed)
                        return;

                    Point cur = e.GetPosition(null);
                    if (Math.Abs(cur.X - _shelfDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                        Math.Abs(cur.Y - _shelfDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                    {
                        return;
                    }

                    _shelfDragCandidate = false;
                    _shelfDragItem = null;
                    if (!File.Exists(captured.FilePath)) return;

                    _isDraggingExternalFile = true;
                    try
                    {
                        var data = new DataObject(DataFormats.FileDrop, new[] { captured.FilePath });
                        DragDrop.DoDragDrop(card, data, DragDropEffects.Copy);
                    }
                    finally
                    {
                        _isDraggingExternalFile = false;
                    }
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                left.Children.Add(BuildFilePreviewIcon(captured.FilePath, theme, accentFg));

                var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 345 };
                infoStack.Children.Add(new TextBlock
                {
                    Text = captured.FileName,
                    Foreground = titleFg,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                string sub = FormatFileSize(captured.SizeBytes);
                if (!string.IsNullOrWhiteSpace(captured.SourceDeviceName))
                {
                    sub += $" · от {captured.SourceDeviceName}";
                }
                infoStack.Children.Add(new TextBlock
                {
                    Text = sub,
                    Foreground = subFg,
                    FontSize = 9.5
                });
                left.Children.Add(infoStack);

                Grid.SetColumn(left, 0);
                grid.Children.Add(left);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                if (remoteDevices.Count > 0)
                {
                    var targetDev = remoteDevices[0];
                    var sendChip = new Border
                    {
                        Height = 24,
                        Background = sendBg,
                        BorderBrush = sendBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(9, 0, 9, 0),
                        Margin = new Thickness(0, 0, 5, 0),
                        ToolTip = remoteDevices.Count == 1
                            ? $"Отправить на {targetDev.DeviceName}"
                            : "Отправить на все подключённые устройства",
                        Child = new TextBlock
                        {
                            Text = remoteDevices.Count == 1 ? $"На {targetDev.DeviceName}" : "Отправить",
                            Foreground = accentFg,
                            FontSize = 10,
                            FontWeight = FontWeights.SemiBold,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    sendChip.PreviewMouseLeftButtonDown += async (s, e) =>
                    {
                        e.Handled = true;
                        _shelfDragCandidate = false;
                        if (remoteDevices.Count == 1)
                        {
                            await SendFilesToDeviceAsync(new[] { captured.FilePath }, targetDev);
                        }
                        else
                        {
                            bool ok = false;
                            if (_directSyncClient.IsConnected && _directSyncClient.RemoteOnlineDevices.Count > 0)
                                ok |= await _directSyncClient.SendFileAsync(captured.FilePath, null);
                            if (_syncService.IsConnected && _syncService.RemoteOnlineDevices.Count > 0)
                                ok |= await _syncService.SendFileAsync(captured.FilePath, null);
                            ShowInfoBanner(ok ? $"Файл отправлен: {captured.FileName}" : "Не удалось отправить файл", isError: !ok, durationSeconds: 4.0);
                        }
                    };
                    actions.Children.Add(sendChip);
                }

                var openFileBtn = new Border
                {
                    Width = 24,
                    Height = 24,
                    Background = btnBg,
                    BorderBrush = btnBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 5, 0),
                    ToolTip = "Открыть файл",
                    Child = new TextBlock
                    {
                        Text = "\uE8A7",
                        FontFamily = UiBrushes.FluentIconFont,
                        Foreground = btnFg,
                        FontSize = 10,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                openFileBtn.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _shelfDragCandidate = false;
                    OpenShelfFile(captured);
                };
                actions.Children.Add(openFileBtn);

                var openFolderBtn = new Border
                {
                    Width = 24,
                    Height = 24,
                    Background = btnBg,
                    BorderBrush = btnBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 5, 0),
                    ToolTip = "Показать в папке",
                    Child = new TextBlock
                    {
                        Text = "\uE8B7",
                        FontFamily = UiBrushes.FluentIconFont,
                        Foreground = btnFg,
                        FontSize = 10,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                openFolderBtn.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _shelfDragCandidate = false;
                    try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{captured.FilePath}\"") { UseShellExecute = true }); } catch { }
                };
                actions.Children.Add(openFolderBtn);

                var removeBtn = new Border
                {
                    Width = 24,
                    Height = 24,
                    Background = btnBg,
                    BorderBrush = btnBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    ToolTip = "Убрать с полки",
                    Child = new TextBlock
                    {
                        Text = "\uE711",
                        FontFamily = UiBrushes.FluentIconFont,
                        Foreground = btnFg,
                        FontSize = 9.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                removeBtn.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _shelfDragCandidate = false;
                    _shelfItems.Remove(captured);
                    RenderShelfItems();
                };
                actions.Children.Add(removeBtn);

                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);

                card.Child = grid;
                ShelfItemsPanel.Children.Add(card);
            }
        }

        private static Border BuildFilePreviewIcon(string filePath, ThemePalette theme, Brush accentFg)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif")
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 72;
                    bmp.UriSource = new Uri(filePath);
                    bmp.EndInit();
                    bmp.Freeze();

                    var rect = new System.Windows.Shapes.Rectangle
                    {
                        RadiusX = 7,
                        RadiusY = 7,
                        Fill = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill }
                    };
                    RenderOptions.SetBitmapScalingMode(rect, BitmapScalingMode.HighQuality);

                    return new Border
                    {
                        Width = 30,
                        Height = 30,
                        CornerRadius = new CornerRadius(8),
                        BorderBrush = UiBrushes.Get(theme.CardBorder),
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 9, 0),
                        Child = rect
                    };
                }
                catch { }
            }

            string glyph = ext switch
            {
                ".zip" or ".rar" or ".7z" => "\uF012",
                ".mp4" or ".mkv" or ".mov" => "\uE8B2",
                ".mp3" or ".wav" or ".flac" => "\uEC4F",
                ".pdf" or ".txt" or ".md" or ".doc" or ".docx" => "\uE8A5",
                _ => "\uE7C3"
            };

            return new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Background = UiBrushes.Get(theme.InnerBg),
                BorderBrush = UiBrushes.Get(theme.CardBorder),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 9, 0),
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = accentFg,
                    FontSize = 12.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} Б";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} КБ";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} МБ";
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ";
        }

        #endregion
    }
}
