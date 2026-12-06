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
        private Point _shelfDragStartPoint;
        private bool _shelfDragCandidate;
        private DropTrayFileItem? _shelfDragItem;

        private void InitializeSyncService()
        {
            if (_syncEventsBound.Add("bound"))
            {
                _clipboardService.LocalEntryCaptured += OnLocalClipboardCapturedForSync;

                _syncService.ConnectionStateChanged += (connected, status, activeUrl) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        OnSyncConnectionStateUpdated(connected, status, activeUrl);
                    });
                };

                _syncService.DevicesUpdated += devices =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        RenderShelfDeviceTargets();
                        OnSyncDevicesUpdatedInSettings();
                    });
                };

                _syncService.ClipboardReceived += (payload, fromName) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!_settings.SyncEnabled || !_settings.SyncClipboard) return;
                        if (string.Equals(payload.Kind, "image", StringComparison.OrdinalIgnoreCase) && !_settings.SyncClipboardImages)
                            return;

                        _clipboardService.ApplyRemoteEntry(payload, fromName);
                    });
                };

                _syncService.NotificationReceived += (payload, fromId, fromName) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        OnSyncNotificationReceived(payload, fromId, fromName);
                    });
                };

                _syncService.NotificationDismissedRemotely += notifId =>
                {
                    Dispatcher.BeginInvoke(() => _toastHostWindow?.DismissById(notifId));
                };

                _syncService.FileOfferReceived += (offer, fromId, fromName) =>
                {
                    _ = HandleIncomingFileOfferAsync(offer, fromId, fromName);
                };

                _syncService.OpenUrlRequested += (url, fromName) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        {
                            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
                        }
                    });
                };
            }

            _syncService.Configure(_settings);
            _syncService.Start();
            RenderShelfItems();
            RenderShelfDeviceTargets();
        }

        private void ApplySyncSettingsAndReconnect()
        {
            _syncService.Configure(_settings);
            _ = _syncService.ReconnectAsync();
        }

        private NotificationToastHostWindow EnsureToastHostWindow()
        {
            if (_toastHostWindow == null)
            {
                _toastHostWindow = new NotificationToastHostWindow();
                _toastHostWindow.SetMonitorIndex(_settings.MonitorIndex);
                _toastHostWindow.ReplyRequested += (targetId, notifId, replyText) =>
                {
                    _ = Task.Run(async () =>
                    {
                        await _syncService.SendNotificationReplyAsync(targetId, notifId, replyText).ConfigureAwait(false);
                    });
                };
                _toastHostWindow.DismissedByUser += (targetId, notifId) =>
                {
                    _ = Task.Run(async () =>
                    {
                        await _syncService.SendNotificationDismissAsync(targetId, notifId).ConfigureAwait(false);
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
            if (!_settings.SyncEnabled || !_settings.SyncClipboard || !_syncService.IsConnected)
                return;

            if (entry.IsImage)
            {
                if (_settings.SyncClipboardImages && entry.ImageBytes != null && entry.ImageBytes.Length > 0)
                {
                    _ = _syncService.SendClipboardImageAsync(entry.ImageBytes, entry.ImageWidth, entry.ImageHeight);
                }
            }
            else if (!string.IsNullOrWhiteSpace(entry.Text))
            {
                _ = _syncService.SendClipboardTextAsync(entry.Text);
            }
        }

        private void OnSyncNotificationReceived(NotificationSyncPayload payload, string fromDeviceId, string fromDeviceName)
        {
            if (!_settings.SyncEnabled || !_settings.SyncNotifications)
                return;

            string? otp = !string.IsNullOrWhiteSpace(payload.OtpCode)
                ? payload.OtpCode.Trim()
                : SyncCryptoHelper.ExtractOtpCode(payload.Title, payload.Body);

            if (_settings.SyncAutoCopyOtp && !string.IsNullOrEmpty(otp))
            {
                try { Clipboard.SetText(otp); } catch { }
            }

            var host = EnsureToastHostWindow();
            host.ShowNotification(payload, fromDeviceId, fromDeviceName);
        }

        private async Task HandleIncomingFileOfferAsync(FileOfferPayload offer, string fromDeviceId, string fromDeviceName)
        {
            if (!_settings.SyncEnabled || !_settings.SyncFiles)
                return;

            string destFolder = NiobeSettingsService.GetEffectiveSyncDownloadsFolder(_settings);
            string? localPath = await _syncService.DownloadFileAsync(offer, destFolder).ConfigureAwait(false);
            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
                return;

            await Dispatcher.BeginInvoke(() =>
            {
                AddFileToShelf(localPath, fromDeviceName);

                if (_settings.SyncNotifications)
                {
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
            var host = EnsureToastHostWindow();
            var demo = new NotificationSyncPayload
            {
                NotificationId = "demo-" + Guid.NewGuid().ToString("N")[..6],
                AppName = "Android · Telegram",
                Title = "Код подтверждения входа",
                Body = "Ваш одноразовый код: 593014. Никому не передавайте этот код.",
                CanReply = true,
                OtpCode = "593014",
                AccentHex = string.Format("#{0:X2}{1:X2}{2:X2}", _userAccentColor.R, _userAccentColor.G, _userAccentColor.B),
                TimestampUtc = DateTimeOffset.UtcNow
            };
            host.ShowNotification(demo, string.Empty, "Android (тест)");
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

            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            e.Handled = true;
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

            var remoteDevices = _syncService.RemoteOnlineDevices;
            if (remoteDevices.Count == 0)
            {
                ShelfDevicesBar.Visibility = Visibility.Collapsed;
                return;
            }

            ShelfDevicesBar.Visibility = Visibility.Visible;
            foreach (var dev in remoteDevices)
            {
                var capturedDev = dev;
                string glyph = string.Equals(dev.Platform, "android", StringComparison.OrdinalIgnoreCase) ? "\uE8EA" : "\uE7F4";
                string statusSub = dev.BatteryPercent.HasValue ? $"{dev.BatteryPercent}%" : "онлайн";

                var statusText = new TextBlock
                {
                    Text = statusSub,
                    Foreground = UiBrushes.Get(126, 224, 152),
                    FontSize = 9.5,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _deviceChipStatusLabels[dev.DeviceId] = statusText;

                var chip = new Border
                {
                    Height = 28,
                    CornerRadius = new CornerRadius(9),
                    Background = UiBrushes.Get(22, 22, 32),
                    BorderBrush = UiBrushes.Get(48, 48, 64),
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
                    Foreground = UiBrushes.Get(_userAccentColor),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(new TextBlock
                {
                    Text = dev.DeviceName,
                    Foreground = Brushes.White,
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
                        chip.Background = UiBrushes.Get(32, 34, 48);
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
                    chip.BorderBrush = UiBrushes.Get(48, 48, 64);
                    chip.Background = UiBrushes.Get(22, 22, 32);
                };
                chip.Drop += async (s, e) =>
                {
                    chip.BorderBrush = UiBrushes.Get(48, 48, 64);
                    chip.Background = UiBrushes.Get(22, 22, 32);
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
            if (!_syncService.IsConnected)
            {
                ShowInfoBanner("Нет подключения к серверу синхронизации", isError: true, durationSeconds: 4.5);
                return;
            }

            foreach (string raw in paths)
            {
                if (!File.Exists(raw)) continue;

                bool ok = await _syncService.SendFileAsync(raw, target.DeviceId, progress =>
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

            var cardBg = UiBrushes.Get(22, 22, 26);
            var cardBorderNormal = UiBrushes.Get(38, 38, 46);
            var cardBgHover = UiBrushes.Get(30, 30, 38);
            var cardBorderHover = UiBrushes.Get(54, 54, 68);
            var remoteDevices = _syncService.RemoteOnlineDevices;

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
                    ToolTip = "Потяните за карточку, чтобы перетащить файл в другое окно"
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
                left.Children.Add(BuildFilePreviewIcon(captured.FilePath));

                var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 345 };
                infoStack.Children.Add(new TextBlock
                {
                    Text = captured.FileName,
                    Foreground = UiBrushes.Get(234, 234, 242),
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
                    Foreground = UiBrushes.Get(118, 118, 134),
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
                        Background = UiBrushes.Get(30, 32, 46),
                        BorderBrush = UiBrushes.Get(52, 56, 82),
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
                            Foreground = UiBrushes.Get(142, 162, 255),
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
                            bool ok = await _syncService.SendFileAsync(captured.FilePath, null);
                            ShowInfoBanner(ok ? $"Файл отправлен: {captured.FileName}" : "Не удалось отправить файл", isError: !ok, durationSeconds: 4.0);
                        }
                    };
                    actions.Children.Add(sendChip);
                }

                var openFolderBtn = new Border
                {
                    Width = 24,
                    Height = 24,
                    Background = UiBrushes.Get(26, 26, 32),
                    BorderBrush = UiBrushes.Get(40, 40, 48),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 5, 0),
                    ToolTip = "Показать в папке",
                    Child = new TextBlock
                    {
                        Text = "\uE8B7",
                        FontFamily = UiBrushes.FluentIconFont,
                        Foreground = UiBrushes.Get(182, 182, 198),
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
                    Background = UiBrushes.Get(26, 26, 32),
                    BorderBrush = UiBrushes.Get(40, 40, 48),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    ToolTip = "Убрать с полки",
                    Child = new TextBlock
                    {
                        Text = "\uE711",
                        FontFamily = UiBrushes.FluentIconFont,
                        Foreground = UiBrushes.Get(176, 176, 192),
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

        private static Border BuildFilePreviewIcon(string filePath)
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
                        BorderBrush = UiBrushes.Get(48, 48, 60),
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
                Background = UiBrushes.Get(28, 28, 38),
                BorderBrush = UiBrushes.Get(44, 44, 58),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 9, 0),
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = UiBrushes.Get(142, 162, 255),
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
