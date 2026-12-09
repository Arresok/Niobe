using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Niobe.Sync.Protocol;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Storage.Streams;

namespace Niobe.Services
{
    public readonly record struct AncsNotificationEvent(
        byte EventId,
        byte EventFlags,
        byte CategoryId,
        byte CategoryCount,
        uint NotificationUid)
    {
        public bool IsAdded => EventId == 0;
        public bool IsModified => EventId == 1;
        public bool IsRemoved => EventId == 2;
        public bool IsSilent => (EventFlags & 0x01) != 0;
        public bool IsImportant => (EventFlags & 0x02) != 0;
        public bool IsPreExisting => (EventFlags & 0x04) != 0;
        public bool HasPositiveAction => (EventFlags & 0x08) != 0;
        public bool HasNegativeAction => (EventFlags & 0x10) != 0;
    }

    public sealed record AncsNotificationDetails(
        uint NotificationUid,
        string AppIdentifier,
        string Title,
        string Subtitle,
        string Message);

    public static class AncsProtocol
    {
        public static readonly Guid ServiceUuid = new("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
        public static readonly Guid NotificationSourceUuid = new("9FBF120D-6301-42D9-8C58-25E699A21DBD");
        public static readonly Guid ControlPointUuid = new("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
        public static readonly Guid DataSourceUuid = new("22EAC6E9-24D6-4BB5-BE44-B36ACE7C7BFB");

        public const byte CommandGetNotificationAttributes = 0x00;
        public const byte CommandGetAppAttributes = 0x01;
        public const byte CommandPerformNotificationAction = 0x02;

        public const byte AttrAppIdentifier = 0x00;
        public const byte AttrTitle = 0x01;
        public const byte AttrSubtitle = 0x02;
        public const byte AttrMessage = 0x03;

        public const byte AppAttrDisplayName = 0x00;

        public static bool TryParseNotificationSource(ReadOnlySpan<byte> data, out AncsNotificationEvent evt)
        {
            if (data.Length < 8)
            {
                evt = default;
                return false;
            }

            evt = new AncsNotificationEvent(
                EventId: data[0],
                EventFlags: data[1],
                CategoryId: data[2],
                CategoryCount: data[3],
                NotificationUid: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)));
            return true;
        }

        public static byte[] BuildGetNotificationAttributesRequest(
            uint uid,
            ushort maxTitleBytes = 128,
            ushort maxSubtitleBytes = 128,
            ushort maxMessageBytes = 512)
        {
            byte[] buf = new byte[15];
            buf[0] = CommandGetNotificationAttributes;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1, 4), uid);
            // AppIdentifier (0x00) takes NO max-length field per Apple ANCS specification.
            buf[5] = AttrAppIdentifier;
            buf[6] = AttrTitle;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(7, 2), maxTitleBytes);
            buf[9] = AttrSubtitle;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10, 2), maxSubtitleBytes);
            buf[12] = AttrMessage;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(13, 2), maxMessageBytes);
            return buf;
        }

        public static byte[] BuildGetAppAttributesRequest(string appIdentifier)
        {
            byte[] idBytes = Encoding.UTF8.GetBytes((appIdentifier ?? string.Empty).Trim());
            byte[] buf = new byte[1 + idBytes.Length + 1 + 1];
            buf[0] = CommandGetAppAttributes;
            System.Buffer.BlockCopy(idBytes, 0, buf, 1, idBytes.Length);
            buf[1 + idBytes.Length] = 0x00; // null terminator
            buf[1 + idBytes.Length + 1] = AppAttrDisplayName;
            return buf;
        }

        public static byte[] BuildPerformNotificationActionRequest(uint uid, bool positive)
        {
            byte[] buf = new byte[6];
            buf[0] = CommandPerformNotificationAction;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1, 4), uid);
            buf[5] = positive ? (byte)0x00 : (byte)0x01;
            return buf;
        }

        public static string? MapKnownAppName(string? appIdentifier)
        {
            if (string.IsNullOrWhiteSpace(appIdentifier)) return null;
            return appIdentifier.Trim().ToLowerInvariant() switch
            {
                "com.apple.mobilesms" => "Сообщения",
                "com.apple.mobilephone" => "Телефон",
                "com.apple.mobilemail" => "Почта",
                "com.apple.facetime" => "FaceTime",
                "com.apple.mobilecal" => "Календарь",
                "com.apple.reminders" => "Напоминания",
                "ph.telegra.telegraph" => "Telegram",
                "org.telegram.telegram-ios" => "Telegram",
                "net.whatsapp.whatsapp" => "WhatsApp",
                "com.vk.vkclient" => "ВКонтакте",
                "com.burbn.instagram" => "Instagram",
                "com.hammerandchisel.discord" => "Discord",
                "com.atebits.tweetie2" => "X",
                "com.google.gmail" => "Gmail",
                "com.google.ios.youtube" => "YouTube",
                "ru.sberbank.sberbankonline" => "Сбербанк",
                "com.tcsbank.c2c" => "Т-Банк",
                "ru.alfabank.oavdo.iphone" => "Альфа-Банк",
                "ru.yandex.mail" => "Яндекс Почта",
                _ => null
            };
        }

        public static string MapCategoryFallbackName(byte categoryId) => categoryId switch
        {
            1 => "Входящий вызов",
            2 => "Пропущенный вызов",
            3 => "Голосовая почта",
            4 => "Мессенджер",
            5 => "Календарь",
            6 => "Почта",
            7 => "Новости",
            8 => "Здоровье",
            9 => "Финансы / Бизнес",
            10 => "Локация",
            11 => "Медиа",
            _ => "iPhone"
        };

        public static string MapAccentHex(byte categoryId, string? appIdentifier)
        {
            string id = (appIdentifier ?? string.Empty).ToLowerInvariant();
            if (id.Contains("telegram")) return "#2AABEE";
            if (id.Contains("whatsapp") || id.Contains("mobilesms") || id.Contains("sberbank")) return "#30D158";
            if (id.Contains("vk")) return "#0077FF";
            if (id.Contains("discord")) return "#5865F2";
            if (id.Contains("instagram")) return "#E1306C";
            if (id.Contains("tcsbank")) return "#FFDD2D";

            return categoryId switch
            {
                1 or 2 => "#30D158",
                4 => "#5AC8FA",
                5 => "#FF9F0A",
                6 => "#8EA2FF",
                _ => "#8EA2FF"
            };
        }
    }

    public sealed class AncsDataAssembler
    {
        private enum ExpectedMode
        {
            None,
            Notification,
            App
        }

        private readonly List<byte> _buffer = new(1024);
        private ExpectedMode _mode = ExpectedMode.None;
        private uint _expectedUid;
        private int _expectedAttrCount = 4;
        private string _expectedAppId = string.Empty;

        public void ResetForNotification(uint uid, int expectedAttrCount = 4)
        {
            _buffer.Clear();
            _mode = ExpectedMode.Notification;
            _expectedUid = uid;
            _expectedAttrCount = Math.Max(1, expectedAttrCount);
            _expectedAppId = string.Empty;
        }

        public void ResetForApp(string appIdentifier)
        {
            _buffer.Clear();
            _mode = ExpectedMode.App;
            _expectedUid = 0;
            _expectedAppId = (appIdentifier ?? string.Empty).Trim();
        }

        public void Reset()
        {
            _buffer.Clear();
            _mode = ExpectedMode.None;
            _expectedUid = 0;
            _expectedAppId = string.Empty;
        }

        public void AppendChunk(ReadOnlySpan<byte> chunk)
        {
            if (_mode == ExpectedMode.None || chunk.IsEmpty)
                return;

            for (int i = 0; i < chunk.Length; i++)
            {
                _buffer.Add(chunk[i]);
            }

            if (_buffer.Count > 32 * 1024)
            {
                Reset();
            }
        }

        public bool TryCompleteNotification(out AncsNotificationDetails details)
        {
            details = default!;
            if (_mode != ExpectedMode.Notification || _buffer.Count < 5)
                return false;

            ReadOnlySpan<byte> span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer);
            if (span[0] != AncsProtocol.CommandGetNotificationAttributes)
                return false;

            uint uid = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(1, 4));
            if (uid != _expectedUid)
                return false;

            string appId = string.Empty;
            string title = string.Empty;
            string subtitle = string.Empty;
            string message = string.Empty;

            int offset = 5;
            for (int i = 0; i < _expectedAttrCount; i++)
            {
                if (offset + 3 > span.Length)
                    return false;

                byte attrId = span[offset];
                ushort len = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(offset + 1, 2));
                offset += 3;

                if (offset + len > span.Length)
                    return false;

                string value = len > 0 ? Encoding.UTF8.GetString(span.Slice(offset, len)) : string.Empty;
                offset += len;

                switch (attrId)
                {
                    case AncsProtocol.AttrAppIdentifier:
                        appId = value;
                        break;
                    case AncsProtocol.AttrTitle:
                        title = value;
                        break;
                    case AncsProtocol.AttrSubtitle:
                        subtitle = value;
                        break;
                    case AncsProtocol.AttrMessage:
                        message = value;
                        break;
                }
            }

            details = new AncsNotificationDetails(uid, appId, title, subtitle, message);
            Reset();
            return true;
        }

        public bool TryCompleteAppDisplayName(out string displayName)
        {
            displayName = string.Empty;
            if (_mode != ExpectedMode.App || _buffer.Count < 5)
                return false;

            ReadOnlySpan<byte> span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer);
            if (span[0] != AncsProtocol.CommandGetAppAttributes)
                return false;

            int nullIdx = -1;
            for (int i = 1; i < span.Length; i++)
            {
                if (span[i] == 0x00)
                {
                    nullIdx = i;
                    break;
                }
            }

            if (nullIdx < 1)
                return false;

            string returnedAppId = Encoding.UTF8.GetString(span.Slice(1, nullIdx - 1));
            if (!string.IsNullOrEmpty(_expectedAppId) &&
                !string.Equals(returnedAppId, _expectedAppId, StringComparison.Ordinal))
            {
                return false;
            }

            int pos = nullIdx + 1;
            if (pos + 3 > span.Length)
                return false;

            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos + 1, 2));
            pos += 3;
            if (pos + len > span.Length)
                return false;

            displayName = len > 0 ? Encoding.UTF8.GetString(span.Slice(pos, len)) : string.Empty;
            Reset();
            return true;
        }
    }

    public sealed class IphoneAncsService : IDisposable
    {
        public sealed record PairedBleDeviceInfo(string DeviceId, string Name, bool SupportsAncs);

        private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
        private readonly object _assemblerLock = new();
        private readonly AncsDataAssembler _assembler = new();
        private readonly ConcurrentDictionary<string, string> _appNameCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<uint, bool> _negativeActionUids = new();

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private Channel<AncsNotificationEvent>? _eventChannel;
        private TaskCompletionSource<AncsNotificationDetails?>? _pendingNotifTcs;
        private TaskCompletionSource<string?>? _pendingAppTcs;

        private BluetoothLEDevice? _bleDevice;
        private GattDeviceService? _ancsService;
        private GattCharacteristic? _notifChar;
        private GattCharacteristic? _dataChar;
        private GattCharacteristic? _controlChar;

        private string? _preferredDeviceId;
        private bool _disposed;

        public bool IsConnected { get; private set; }
        public string StatusText { get; private set; } = "Выключено";
        public string? ConnectedDeviceName { get; private set; }
        public string? ConnectedDeviceId { get; private set; }

        public event Action<bool, string, string?>? StatusChanged;
        public event Action<NotificationSyncPayload, string, string>? NotificationReceived;
        public event Action<string>? NotificationRemoved;

        public void Start(string? preferredDeviceId = null)
        {
            if (_disposed) return;
            _ = RestartInternalAsync(preferredDeviceId);
        }

        public void Reconnect(string? preferredDeviceId = null) => Start(preferredDeviceId);

        public async Task StopAsync()
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopInternalAsync().ConfigureAwait(false);
                PublishStatus(false, "Выключено", null);
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        private async Task RestartInternalAsync(string? preferredDeviceId)
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopInternalAsync().ConfigureAwait(false);
                _preferredDeviceId = string.IsNullOrWhiteSpace(preferredDeviceId) ? null : preferredDeviceId.Trim();
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                PublishStatus(false, "Поиск iPhone по Bluetooth...", null);
                _loopTask = Task.Run(() => RunConnectionLoopAsync(ct), ct);
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        private async Task StopInternalAsync()
        {
            if (_cts != null)
            {
                try { _cts.Cancel(); } catch { }
            }

            CleanupBleSession();

            if (_loopTask != null)
            {
                try { await _loopTask.ConfigureAwait(false); } catch { }
                _loopTask = null;
            }

            _cts?.Dispose();
            _cts = null;
            _negativeActionUids.Clear();
        }

        public async Task<(bool Ready, string Summary)> ProbeBluetoothReadinessAsync()
        {
            try
            {
                var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask().ConfigureAwait(false);
                if (adapter == null)
                    return (false, "Bluetooth-адаптер на ПК не найден");
                if (!adapter.IsLowEnergySupported)
                    return (false, "Адаптер не поддерживает Bluetooth Low Energy (BLE)");

                var radio = await adapter.GetRadioAsync().AsTask().ConfigureAwait(false);
                if (radio != null && radio.State != RadioState.On)
                    return (false, "Bluetooth на ПК выключен");

                return (true, "Bluetooth LE готов");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public async Task<List<PairedBleDeviceInfo>> ScanPairedDevicesAsync()
        {
            var result = new List<PairedBleDeviceInfo>();
            try
            {
                string selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
                var infos = await DeviceInformation.FindAllAsync(selector).AsTask().ConfigureAwait(false);

                foreach (var info in infos)
                {
                    bool hasAncs = false;
                    BluetoothLEDevice? dev = null;
                    try
                    {
                        dev = await BluetoothLEDevice.FromIdAsync(info.Id).AsTask().ConfigureAwait(false);
                        if (dev != null)
                        {
                            var svcRes = await dev.GetGattServicesForUuidAsync(AncsProtocol.ServiceUuid, BluetoothCacheMode.Uncached)
                                .AsTask()
                                .ConfigureAwait(false);
                            hasAncs = svcRes.Status == GattCommunicationStatus.Success && svcRes.Services.Count > 0;
                            foreach (var s in svcRes.Services) s.Dispose();
                        }
                    }
                    catch { }
                    finally
                    {
                        dev?.Dispose();
                    }

                    result.Add(new PairedBleDeviceInfo(
                        info.Id,
                        string.IsNullOrWhiteSpace(info.Name) ? "Bluetooth LE устройство" : info.Name,
                        hasAncs));
                }
            }
            catch { }

            return result
                .OrderByDescending(d => d.SupportsAncs)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public async Task<bool> DismissNotificationOnIphoneAsync(uint uid)
        {
            var ctrl = _controlChar;
            if (!IsConnected || ctrl == null)
                return false;

            if (_negativeActionUids.TryGetValue(uid, out bool canDismiss) && !canDismiss)
                return false;

            try
            {
                byte[] cmd = AncsProtocol.BuildPerformNotificationActionRequest(uid, positive: false);
                var status = await WriteControlPointAsync(ctrl, cmd).ConfigureAwait(false);
                if (status == GattCommunicationStatus.Success)
                {
                    _negativeActionUids.TryRemove(uid, out _);
                    return true;
                }
            }
            catch { }

            return false;
        }

        private async Task RunConnectionLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var (ready, reason) = await ProbeBluetoothReadinessAsync().ConfigureAwait(false);
                    if (!ready)
                    {
                        PublishStatus(false, reason, null);
                        await Task.Delay(5000, ct).ConfigureAwait(false);
                        continue;
                    }

                    bool attached = await TryConnectOnceAsync(ct).ConfigureAwait(false);
                    if (!attached)
                    {
                        await Task.Delay(6000, ct).ConfigureAwait(false);
                        continue;
                    }

                    while (!ct.IsCancellationRequested && _bleDevice?.ConnectionStatus == BluetoothConnectionStatus.Connected)
                    {
                        await Task.Delay(2500, ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    PublishStatus(false, $"Ошибка Bluetooth: {ex.Message}", null);
                }
                finally
                {
                    CleanupBleSession();
                }

                if (!ct.IsCancellationRequested)
                {
                    PublishStatus(false, "Ожидание подключения iPhone...", null);
                    try { await Task.Delay(4000, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private async Task<bool> TryConnectOnceAsync(CancellationToken ct)
        {
            string selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var paired = await DeviceInformation.FindAllAsync(selector).AsTask(ct).ConfigureAwait(false);
            if (paired.Count == 0)
            {
                PublishStatus(false, "Нет сопряжённых iPhone (откройте Bluetooth Windows)", null);
                return false;
            }

            var candidates = paired.OrderByDescending(d =>
            {
                int score = 0;
                if (!string.IsNullOrEmpty(_preferredDeviceId) &&
                    string.Equals(d.Id, _preferredDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    score += 1000;
                }
                string n = d.Name ?? string.Empty;
                if (n.Contains("iphone", StringComparison.OrdinalIgnoreCase)) score += 100;
                else if (n.Contains("ipad", StringComparison.OrdinalIgnoreCase)) score += 50;
                return score;
            });

            foreach (var info in candidates)
            {
                ct.ThrowIfCancellationRequested();

                BluetoothLEDevice? dev = null;
                GattDeviceService? svc = null;
                GattCharacteristic? notif = null;
                GattCharacteristic? data = null;
                GattCharacteristic? ctrl = null;

                try
                {
                    dev = await BluetoothLEDevice.FromIdAsync(info.Id).AsTask(ct).ConfigureAwait(false);
                    if (dev == null) continue;

                    var svcResult = await dev.GetGattServicesForUuidAsync(AncsProtocol.ServiceUuid, BluetoothCacheMode.Uncached)
                        .AsTask(ct)
                        .ConfigureAwait(false);
                    if (svcResult.Status != GattCommunicationStatus.Success || svcResult.Services.Count == 0)
                    {
                        dev.Dispose();
                        continue;
                    }

                    svc = svcResult.Services[0];
                    for (int i = 1; i < svcResult.Services.Count; i++) svcResult.Services[i].Dispose();

                    try
                    {
                        await svc.OpenAsync(GattSharingMode.SharedReadAndWrite).AsTask(ct).ConfigureAwait(false);
                    }
                    catch { }

                    var notifRes = await svc.GetCharacteristicsForUuidAsync(AncsProtocol.NotificationSourceUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
                    var dataRes = await svc.GetCharacteristicsForUuidAsync(AncsProtocol.DataSourceUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
                    var ctrlRes = await svc.GetCharacteristicsForUuidAsync(AncsProtocol.ControlPointUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);

                    notif = notifRes.Status == GattCommunicationStatus.Success ? notifRes.Characteristics.FirstOrDefault() : null;
                    data = dataRes.Status == GattCommunicationStatus.Success ? dataRes.Characteristics.FirstOrDefault() : null;
                    ctrl = ctrlRes.Status == GattCommunicationStatus.Success ? ctrlRes.Characteristics.FirstOrDefault() : null;

                    if (notif == null || data == null || ctrl == null)
                    {
                        svc.Dispose();
                        dev.Dispose();
                        continue;
                    }

                    notif.ProtectionLevel = GattProtectionLevel.EncryptionRequired;
                    data.ProtectionLevel = GattProtectionLevel.EncryptionRequired;
                    ctrl.ProtectionLevel = GattProtectionLevel.EncryptionRequired;

                    // Subscribe to Data Source FIRST so Control Point replies are never missed.
                    data.ValueChanged += OnDataSourceValueChanged;
                    var dataCccd = await data.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);

                    if (dataCccd != GattCommunicationStatus.Success)
                    {
                        data.ValueChanged -= OnDataSourceValueChanged;
                        svc.Dispose();
                        dev.Dispose();
                        PublishStatus(false, "Включите «Уведомления системы» в настройках Bluetooth на iPhone", null);
                        continue;
                    }

                    notif.ValueChanged += OnNotificationSourceValueChanged;
                    var notifCccd = await notif.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);

                    if (notifCccd != GattCommunicationStatus.Success)
                    {
                        notif.ValueChanged -= OnNotificationSourceValueChanged;
                        data.ValueChanged -= OnDataSourceValueChanged;
                        svc.Dispose();
                        dev.Dispose();
                        PublishStatus(false, "iPhone запретил чтение ANCS (проверьте «Уведомления системы»)", null);
                        continue;
                    }

                    _bleDevice = dev;
                    _ancsService = svc;
                    _notifChar = notif;
                    _dataChar = data;
                    _controlChar = ctrl;

                    ConnectedDeviceId = info.Id;
                    ConnectedDeviceName = string.IsNullOrWhiteSpace(dev.Name) ? info.Name : dev.Name;

                    _bleDevice.ConnectionStatusChanged += OnBleConnectionStatusChanged;

                    _eventChannel = Channel.CreateBounded<AncsNotificationEvent>(new BoundedChannelOptions(64)
                    {
                        FullMode = BoundedChannelFullMode.DropOldest,
                        SingleReader = true,
                        SingleWriter = false
                    });
                    _ = Task.Run(() => RunAttributeWorkerAsync(_eventChannel.Reader, ctrl, ct), ct);

                    PublishStatus(true, $"Подключено: {ConnectedDeviceName}", ConnectedDeviceName);
                    return true;
                }
                catch (OperationCanceledException)
                {
                    svc?.Dispose();
                    dev?.Dispose();
                    throw;
                }
                catch (Exception ex)
                {
                    svc?.Dispose();
                    dev?.Dispose();
                    if (ex.HResult == unchecked((int)0x80070005)) // E_ACCESSDENIED
                    {
                        PublishStatus(false, "Нет доступа к ANCS — включите «Уведомления системы» на iPhone", null);
                    }
                }
            }

            if (StatusText.StartsWith("Поиск", StringComparison.Ordinal))
            {
                PublishStatus(false, "iPhone с активным ANCS не найден (разблокируйте iPhone / включите Bluetooth)", null);
            }
            return false;
        }

        private void OnBleConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
            {
                PublishStatus(false, "iPhone отключился, ожидание возврата...", null);
            }
        }

        private void OnNotificationSourceValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            try
            {
                using var reader = DataReader.FromBuffer(args.CharacteristicValue);
                byte[] bytes = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(bytes);

                if (!AncsProtocol.TryParseNotificationSource(bytes, out var evt))
                    return;

                if (evt.IsRemoved)
                {
                    _negativeActionUids.TryRemove(evt.NotificationUid, out _);
                    NotificationRemoved?.Invoke($"ancs-{evt.NotificationUid}");
                    return;
                }

                // Skip old notifications already present at connect time or silent alerts.
                if (evt.IsPreExisting || evt.IsSilent)
                    return;

                _negativeActionUids[evt.NotificationUid] = evt.HasNegativeAction;
                if (_negativeActionUids.Count > 200)
                {
                    _negativeActionUids.Clear();
                    _negativeActionUids[evt.NotificationUid] = evt.HasNegativeAction;
                }

                _eventChannel?.Writer.TryWrite(evt);
            }
            catch { }
        }

        private void OnDataSourceValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            try
            {
                using var reader = DataReader.FromBuffer(args.CharacteristicValue);
                byte[] chunk = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(chunk);

                TaskCompletionSource<AncsNotificationDetails?>? notifTcs = null;
                AncsNotificationDetails notifResult = default!;
                TaskCompletionSource<string?>? appTcs = null;
                string appResult = string.Empty;

                lock (_assemblerLock)
                {
                    _assembler.AppendChunk(chunk);
                    if (_pendingNotifTcs != null && _assembler.TryCompleteNotification(out notifResult))
                    {
                        notifTcs = _pendingNotifTcs;
                        _pendingNotifTcs = null;
                    }
                    else if (_pendingAppTcs != null && _assembler.TryCompleteAppDisplayName(out appResult))
                    {
                        appTcs = _pendingAppTcs;
                        _pendingAppTcs = null;
                    }
                }

                notifTcs?.TrySetResult(notifResult);
                appTcs?.TrySetResult(appResult);
            }
            catch { }
        }

        private async Task RunAttributeWorkerAsync(
            ChannelReader<AncsNotificationEvent> reader,
            GattCharacteristic ctrl,
            CancellationToken ct)
        {
            await foreach (var evt in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    var details = await FetchNotificationDetailsAsync(ctrl, evt.NotificationUid, ct).ConfigureAwait(false);
                    if (details == null) continue;

                    string displayApp = await ResolveAppDisplayNameAsync(ctrl, details.AppIdentifier, evt.CategoryId, ct).ConfigureAwait(false);

                    string body = !string.IsNullOrWhiteSpace(details.Subtitle) && !string.IsNullOrWhiteSpace(details.Message)
                        ? $"{details.Subtitle}: {details.Message}"
                        : !string.IsNullOrWhiteSpace(details.Message)
                            ? details.Message
                            : details.Subtitle;

                    string? otp = SyncCryptoHelper.ExtractOtpCode(details.Title, body);

                    var payload = new NotificationSyncPayload
                    {
                        NotificationId = $"ancs-{evt.NotificationUid}",
                        AppPackage = details.AppIdentifier,
                        AppName = displayApp,
                        Title = string.IsNullOrWhiteSpace(details.Title) ? displayApp : details.Title,
                        Body = body,
                        CanReply = false,
                        OtpCode = otp,
                        AccentHex = AncsProtocol.MapAccentHex(evt.CategoryId, details.AppIdentifier),
                        TimestampUtc = DateTimeOffset.UtcNow
                    };

                    NotificationReceived?.Invoke(payload, "iphone-ancs", ConnectedDeviceName ?? "iPhone");
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch { }
            }
        }

        private async Task<AncsNotificationDetails?> FetchNotificationDetailsAsync(
            GattCharacteristic ctrl,
            uint uid,
            CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<AncsNotificationDetails?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_assemblerLock)
            {
                _pendingAppTcs?.TrySetCanceled();
                _pendingAppTcs = null;
                _pendingNotifTcs?.TrySetCanceled();
                _pendingNotifTcs = tcs;
                _assembler.ResetForNotification(uid, expectedAttrCount: 4);
            }

            try
            {
                byte[] cmd = AncsProtocol.BuildGetNotificationAttributesRequest(uid);
                var status = await WriteControlPointAsync(ctrl, cmd).ConfigureAwait(false);
                if (status != GattCommunicationStatus.Success)
                    return null;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(3000);
                using var reg = timeoutCts.Token.Register(() => tcs.TrySetResult(null));
                return await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                lock (_assemblerLock)
                {
                    if (ReferenceEquals(_pendingNotifTcs, tcs))
                    {
                        _pendingNotifTcs = null;
                        _assembler.Reset();
                    }
                }
            }
        }

        private async Task<string> ResolveAppDisplayNameAsync(
            GattCharacteristic ctrl,
            string appIdentifier,
            byte categoryId,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(appIdentifier))
                return AncsProtocol.MapCategoryFallbackName(categoryId);

            if (_appNameCache.TryGetValue(appIdentifier, out string? cached) && !string.IsNullOrWhiteSpace(cached))
                return cached;

            string? known = AncsProtocol.MapKnownAppName(appIdentifier);
            if (!string.IsNullOrWhiteSpace(known))
            {
                _appNameCache[appIdentifier] = known;
                return known;
            }

            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_assemblerLock)
            {
                _pendingNotifTcs?.TrySetCanceled();
                _pendingNotifTcs = null;
                _pendingAppTcs?.TrySetCanceled();
                _pendingAppTcs = tcs;
                _assembler.ResetForApp(appIdentifier);
            }

            try
            {
                byte[] cmd = AncsProtocol.BuildGetAppAttributesRequest(appIdentifier);
                var status = await WriteControlPointAsync(ctrl, cmd).ConfigureAwait(false);
                if (status == GattCommunicationStatus.Success)
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(2000);
                    using var reg = timeoutCts.Token.Register(() => tcs.TrySetResult(null));
                    string? resolved = await tcs.Task.ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(resolved))
                    {
                        _appNameCache[appIdentifier] = resolved.Trim();
                        return resolved.Trim();
                    }
                }
            }
            catch { }
            finally
            {
                lock (_assemblerLock)
                {
                    if (ReferenceEquals(_pendingAppTcs, tcs))
                    {
                        _pendingAppTcs = null;
                        _assembler.Reset();
                    }
                }
            }

            return AncsProtocol.MapCategoryFallbackName(categoryId);
        }

        private static async Task<GattCommunicationStatus> WriteControlPointAsync(GattCharacteristic ctrl, byte[] payload)
        {
            using var writer = new DataWriter();
            writer.WriteBytes(payload);
            var buffer = writer.DetachBuffer();
            return await ctrl.WriteValueAsync(buffer, GattWriteOption.WriteWithResponse).AsTask().ConfigureAwait(false);
        }

        private void CleanupBleSession()
        {
            IsConnected = false;
            ConnectedDeviceId = null;
            ConnectedDeviceName = null;

            try { _eventChannel?.Writer.TryComplete(); } catch { }
            _eventChannel = null;

            lock (_assemblerLock)
            {
                _pendingNotifTcs?.TrySetResult(null);
                _pendingNotifTcs = null;
                _pendingAppTcs?.TrySetResult(null);
                _pendingAppTcs = null;
                _assembler.Reset();
            }

            if (_notifChar != null)
            {
                try { _notifChar.ValueChanged -= OnNotificationSourceValueChanged; } catch { }
                _notifChar = null;
            }
            if (_dataChar != null)
            {
                try { _dataChar.ValueChanged -= OnDataSourceValueChanged; } catch { }
                _dataChar = null;
            }
            _controlChar = null;

            try { _ancsService?.Dispose(); } catch { }
            _ancsService = null;

            if (_bleDevice != null)
            {
                try { _bleDevice.ConnectionStatusChanged -= OnBleConnectionStatusChanged; } catch { }
                try { _bleDevice.Dispose(); } catch { }
                _bleDevice = null;
            }
        }

        private void PublishStatus(bool connected, string statusText, string? deviceName)
        {
            IsConnected = connected;
            StatusText = statusText;
            ConnectedDeviceName = deviceName;
            try { StatusChanged?.Invoke(connected, statusText, deviceName); } catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts?.Cancel(); } catch { }
            CleanupBleSession();
            _cts?.Dispose();
            _lifecycleLock.Dispose();
        }
    }
}
