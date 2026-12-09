using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Niobe.Sync.Protocol;

namespace Niobe.Services
{
    public sealed class NiobeSyncService : IDisposable
    {
        private const int MaxClipboardTextBytes = 100 * 1024;
        private const int MaxClipboardImageBytes = 6 * 1024 * 1024;

        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };
        private readonly HttpClient _probeHttp = new() { Timeout = TimeSpan.FromMilliseconds(900) };
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

        private CancellationTokenSource? _loopCts;
        private Task? _loopTask;
        private ClientWebSocket? _ws;

        private bool _enabled;
        private string _deviceId = string.Empty;
        private string _deviceName = Environment.MachineName;
        private string _serverUrl = string.Empty;
        private string _localServerUrl = string.Empty;
        private string _syncSecret = string.Empty;
        private bool _disposed;

        private IReadOnlyList<SyncDeviceInfo> _onlineDevices = Array.Empty<SyncDeviceInfo>();

        public bool IsConnected { get; private set; }
        public string StatusText { get; private set; } = "Отключено";
        public string? ActiveServerUrl { get; private set; }
        public IReadOnlyList<SyncDeviceInfo> OnlineDevices => _onlineDevices;

        public IReadOnlyList<SyncDeviceInfo> RemoteOnlineDevices =>
            _onlineDevices
                .Where(d => d.Online && !string.Equals(d.DeviceId, _deviceId, StringComparison.OrdinalIgnoreCase))
                .ToList();

        public event Action<bool, string, string?>? ConnectionStateChanged;
        public event Action<IReadOnlyList<SyncDeviceInfo>>? DevicesUpdated;
        public event Action<ClipboardSyncPayload, string>? ClipboardReceived;
        public event Action<NotificationSyncPayload, string, string>? NotificationReceived;
        public event Action<string>? NotificationDismissedRemotely;
        public event Action<FileOfferPayload, string, string>? FileOfferReceived;
        public event Action<string, string>? OpenUrlRequested;
        public event Action<string, int>? ClipboardHistoryRequested;
        public event Action<List<ClipboardHistoryItemDto>, string>? ClipboardHistoryReceived;

        public void Configure(NiobeSettings settings)
        {
            _enabled = settings.SyncEnabled;
            _deviceId = string.IsNullOrWhiteSpace(settings.SyncDeviceId)
                ? Guid.NewGuid().ToString("N")
                : settings.SyncDeviceId.Trim();
            _deviceName = string.IsNullOrWhiteSpace(settings.SyncDeviceName)
                ? Environment.MachineName
                : settings.SyncDeviceName.Trim();
            _serverUrl = NormalizeHttpBaseUrl(settings.SyncServerUrl);
            _localServerUrl = NormalizeHttpBaseUrl(settings.SyncLocalServerUrl);
            _syncSecret = (settings.SyncSecret ?? string.Empty).Trim();
        }

        public void Start()
        {
            if (_disposed) return;

            _ = Task.Run(async () =>
            {
                await _lifecycleLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    await StopInternalAsync().ConfigureAwait(false);

                    if (!_enabled)
                    {
                        UpdateConnectionState(false, "Отключено", null);
                        return;
                    }

                    if ((string.IsNullOrEmpty(_serverUrl) && string.IsNullOrEmpty(_localServerUrl)) ||
                        string.IsNullOrEmpty(_syncSecret))
                    {
                        UpdateConnectionState(false, "Укажите адрес сервера и ключ", null);
                        return;
                    }

                    _loopCts = new CancellationTokenSource();
                    var token = _loopCts.Token;
                    _loopTask = Task.Run(() => RunConnectionLoopAsync(token), token);
                }
                finally
                {
                    _lifecycleLock.Release();
                }
            });
        }

        public async Task StopAsync()
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopInternalAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        public async Task ReconnectAsync(NiobeSettings? updatedSettings = null)
        {
            if (_disposed) return;

            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (updatedSettings != null)
                {
                    Configure(updatedSettings);
                }

                await StopInternalAsync().ConfigureAwait(false);

                if (!_enabled)
                {
                    UpdateConnectionState(false, "Отключено", null);
                    return;
                }

                if ((string.IsNullOrEmpty(_serverUrl) && string.IsNullOrEmpty(_localServerUrl)) ||
                    string.IsNullOrEmpty(_syncSecret))
                {
                    UpdateConnectionState(false, "Укажите адрес сервера и ключ", null);
                    return;
                }

                _loopCts = new CancellationTokenSource();
                var token = _loopCts.Token;
                _loopTask = Task.Run(() => RunConnectionLoopAsync(token), token);
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        private async Task StopInternalAsync()
        {
            if (_loopCts != null)
            {
                try { _loopCts.Cancel(); } catch { }
                if (_loopTask != null)
                {
                    try { await _loopTask.ConfigureAwait(false); } catch { }
                }
                _loopCts.Dispose();
                _loopCts = null;
                _loopTask = null;
            }

            if (_ws != null)
            {
                try
                {
                    if (_ws.State == WebSocketState.Open || _ws.State == WebSocketState.CloseReceived)
                        await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Stopped", CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
                _ws.Dispose();
                _ws = null;
            }

            _onlineDevices = Array.Empty<SyncDeviceInfo>();
            DevicesUpdated?.Invoke(_onlineDevices);
            UpdateConnectionState(false, _enabled ? "Ожидание подключения" : "Отключено", null);
        }

        private async Task RunConnectionLoopAsync(CancellationToken ct)
        {
            int[] backoffsMs = { 1000, 2000, 5000, 10000 };
            int attempt = 0;

            while (!ct.IsCancellationRequested)
            {
                string? activeBase = null;
                ClientWebSocket? socket = null;

                try
                {
                    UpdateConnectionState(false, "Поиск сервера...", null);
                    activeBase = await ResolveBestBaseUrlAsync(ct).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(activeBase))
                    {
                        UpdateConnectionState(false, "Адрес сервера не задан", null);
                        break;
                    }

                    UpdateConnectionState(false, "Подключение...", activeBase);
                    string authKey = SyncCryptoHelper.ComputeAuthKey(_syncSecret);
                    Uri wsUri = BuildWebSocketUri(activeBase, authKey);

                    socket = new ClientWebSocket();
                    socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
                    await socket.ConnectAsync(wsUri, ct).ConfigureAwait(false);

                    _ws = socket;
                    attempt = 0;

                    string appVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.4.0";
                    var helloPayload = new HelloPayload
                    {
                        DeviceId = _deviceId,
                        DeviceName = _deviceName,
                        Platform = "windows",
                        AppVersion = appVersion
                    };

                    var helloEnvelope = new SyncEnvelope
                    {
                        Type = SyncMessageTypes.Hello,
                        FromDeviceId = _deviceId,
                        FromDeviceName = _deviceName,
                        TimestampUtc = DateTimeOffset.UtcNow,
                        Encrypted = false,
                        Payload = JsonSerializer.Serialize(helloPayload, SyncJson.Options)
                    };

                    await SendEnvelopeAsync(helloEnvelope, ct).ConfigureAwait(false);
                    UpdateConnectionState(true, "Подключено", activeBase);

                    using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    Task pingTask = RunPingLoopAsync(sessionCts.Token);
                    try
                    {
                        await ReceiveLoopAsync(socket, sessionCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        sessionCts.Cancel();
                        try { await pingTask.ConfigureAwait(false); } catch { }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    UpdateConnectionState(false, $"Ошибка сети: {ShortError(ex)}", activeBase);
                }
                finally
                {
                    if (ReferenceEquals(_ws, socket))
                    {
                        _ws = null;
                    }
                    try { socket?.Dispose(); } catch { }

                    _onlineDevices = Array.Empty<SyncDeviceInfo>();
                    DevicesUpdated?.Invoke(_onlineDevices);
                }

                if (ct.IsCancellationRequested) break;

                int delayMs = backoffsMs[Math.Min(attempt, backoffsMs.Length - 1)];
                attempt++;
                UpdateConnectionState(false, $"Переподключение через {delayMs / 1000}с...", activeBase);
                try
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task<string> ResolveBestBaseUrlAsync(CancellationToken ct)
        {
            if (!string.IsNullOrEmpty(_localServerUrl))
            {
                try
                {
                    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    probeCts.CancelAfter(450);
                    using var resp = await _probeHttp.GetAsync(_localServerUrl + "/health", probeCts.Token).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        return _localServerUrl;
                    }
                }
                catch { }
            }

            return !string.IsNullOrEmpty(_serverUrl) ? _serverUrl : _localServerUrl;
        }

        private async Task RunPingLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(25), ct).ConfigureAwait(false);
                var ping = new SyncEnvelope
                {
                    Type = SyncMessageTypes.Ping,
                    FromDeviceId = _deviceId,
                    FromDeviceName = _deviceName,
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Encrypted = false,
                    Payload = "{}"
                };
                await SendEnvelopeAsync(ping, ct).ConfigureAwait(false);
            }
        }

        private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
        {
            byte[] buffer = new byte[64 * 1024];
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0)
                    continue;

                string rawJson = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                HandleIncomingRawMessage(rawJson);
            }
        }

        private void HandleIncomingRawMessage(string rawJson)
        {
            SyncEnvelope? env;
            try
            {
                env = JsonSerializer.Deserialize<SyncEnvelope>(rawJson, SyncJson.Options);
            }
            catch
            {
                return;
            }

            if (env == null || string.IsNullOrWhiteSpace(env.Type))
                return;

            string payloadJson = env.Payload ?? string.Empty;
            if (env.Encrypted)
            {
                if (!SyncCryptoHelper.TryDecryptString(payloadJson, _syncSecret, out string decrypted))
                    return;
                payloadJson = decrypted;
            }

            switch (env.Type)
            {
                case SyncMessageTypes.Devices:
                    try
                    {
                        var devPayload = JsonSerializer.Deserialize<DevicesPayload>(payloadJson, SyncJson.Options);
                        _onlineDevices = devPayload?.Devices ?? new List<SyncDeviceInfo>();
                        DevicesUpdated?.Invoke(_onlineDevices);
                    }
                    catch { }
                    break;

                case SyncMessageTypes.Clipboard:
                    try
                    {
                        var clip = JsonSerializer.Deserialize<ClipboardSyncPayload>(payloadJson, SyncJson.Options);
                        if (clip != null)
                        {
                            ClipboardReceived?.Invoke(clip, string.IsNullOrWhiteSpace(env.FromDeviceName) ? "Устройство" : env.FromDeviceName);
                        }
                    }
                    catch { }
                    break;

                case SyncMessageTypes.Notification:
                    try
                    {
                        var notif = JsonSerializer.Deserialize<NotificationSyncPayload>(payloadJson, SyncJson.Options);
                        if (notif != null)
                        {
                            NotificationReceived?.Invoke(
                                notif,
                                env.FromDeviceId ?? string.Empty,
                                string.IsNullOrWhiteSpace(env.FromDeviceName) ? "Телефон" : env.FromDeviceName);
                        }
                    }
                    catch { }
                    break;

                case SyncMessageTypes.NotificationDismiss:
                    try
                    {
                        var dismiss = JsonSerializer.Deserialize<NotificationDismissPayload>(payloadJson, SyncJson.Options);
                        if (!string.IsNullOrWhiteSpace(dismiss?.NotificationId))
                        {
                            NotificationDismissedRemotely?.Invoke(dismiss.NotificationId);
                        }
                    }
                    catch { }
                    break;

                case SyncMessageTypes.FileOffer:
                    try
                    {
                        var offer = JsonSerializer.Deserialize<FileOfferPayload>(payloadJson, SyncJson.Options);
                        if (offer != null && !string.IsNullOrWhiteSpace(offer.FileId))
                        {
                            FileOfferReceived?.Invoke(
                                offer,
                                env.FromDeviceId ?? string.Empty,
                                string.IsNullOrWhiteSpace(env.FromDeviceName) ? "Устройство" : env.FromDeviceName);
                        }
                    }
                    catch { }
                    break;

                case SyncMessageTypes.OpenUrl:
                    try
                    {
                        var openUrl = JsonSerializer.Deserialize<OpenUrlPayload>(payloadJson, SyncJson.Options);
                        if (!string.IsNullOrWhiteSpace(openUrl?.Url))
                        {
                            OpenUrlRequested?.Invoke(openUrl.Url, string.IsNullOrWhiteSpace(env.FromDeviceName) ? "Устройство" : env.FromDeviceName);
                        }
                    }
                    catch { }
                    break;

                case SyncMessageTypes.ClipboardHistoryRequest:
                    try
                    {
                        var req = JsonSerializer.Deserialize<ClipboardHistoryRequestPayload>(payloadJson, SyncJson.Options);
                        ClipboardHistoryRequested?.Invoke(env.FromDeviceId ?? string.Empty, req?.Limit ?? 15);
                    }
                    catch { }
                    break;

                case SyncMessageTypes.ClipboardHistory:
                    try
                    {
                        var hist = JsonSerializer.Deserialize<ClipboardHistoryPayload>(payloadJson, SyncJson.Options);
                        if (hist != null)
                        {
                            ClipboardHistoryReceived?.Invoke(
                                hist.Items ?? new List<ClipboardHistoryItemDto>(),
                                string.IsNullOrWhiteSpace(env.FromDeviceName) ? "Устройство" : env.FromDeviceName);
                        }
                    }
                    catch { }
                    break;
            }
        }

        public async Task<bool> SendClipboardTextAsync(string text)
        {
            if (!IsConnected || string.IsNullOrEmpty(text)) return false;
            if (Encoding.UTF8.GetByteCount(text) > MaxClipboardTextBytes) return false;

            var payload = new ClipboardSyncPayload
            {
                Kind = "text",
                Text = text,
                ContentHash = SyncCryptoHelper.ComputeSha256Hex(text)
            };

            return await SendEncryptedAsync(SyncMessageTypes.Clipboard, payload, null).ConfigureAwait(false);
        }

        public async Task<bool> SendClipboardImageAsync(byte[] pngBytes, int width, int height)
        {
            if (!IsConnected || pngBytes == null || pngBytes.Length == 0) return false;
            if (pngBytes.Length > MaxClipboardImageBytes) return false;

            var payload = new ClipboardSyncPayload
            {
                Kind = "image",
                ImageBase64 = Convert.ToBase64String(pngBytes),
                ImageWidth = width,
                ImageHeight = height,
                ContentHash = SyncCryptoHelper.ComputeSha256Hex(pngBytes)
            };

            return await SendEncryptedAsync(SyncMessageTypes.Clipboard, payload, null).ConfigureAwait(false);
        }

        public async Task<bool> SendClipboardHistoryAsync(List<ClipboardHistoryItemDto> items, string? targetDeviceId = null)
        {
            if (!IsConnected || items == null) return false;
            var payload = new ClipboardHistoryPayload { Items = items };
            return await SendEncryptedAsync(
                SyncMessageTypes.ClipboardHistory,
                payload,
                string.IsNullOrWhiteSpace(targetDeviceId) ? null : targetDeviceId).ConfigureAwait(false);
        }

        public async Task<bool> RequestClipboardHistoryAsync(int limit = 15, string? targetDeviceId = null)
        {
            if (!IsConnected) return false;
            var payload = new ClipboardHistoryRequestPayload { Limit = Math.Clamp(limit, 1, 20) };
            return await SendEncryptedAsync(
                SyncMessageTypes.ClipboardHistoryRequest,
                payload,
                string.IsNullOrWhiteSpace(targetDeviceId) ? null : targetDeviceId).ConfigureAwait(false);
        }

        public async Task<bool> SendOpenUrlAsync(string url, string? targetDeviceId = null)
        {
            if (!IsConnected || string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return false;
            }

            var payload = new OpenUrlPayload { Url = uri.AbsoluteUri };
            return await SendEncryptedAsync(
                SyncMessageTypes.OpenUrl,
                payload,
                string.IsNullOrWhiteSpace(targetDeviceId) ? null : targetDeviceId).ConfigureAwait(false);
        }

        public async Task<bool> SendNotificationReplyAsync(string targetDeviceId, string notificationId, string replyText)
        {
            if (!IsConnected || string.IsNullOrWhiteSpace(replyText)) return false;

            var payload = new NotificationReplyPayload
            {
                NotificationId = notificationId,
                ReplyText = replyText
            };

            return await SendEncryptedAsync(
                SyncMessageTypes.NotificationReply,
                payload,
                string.IsNullOrWhiteSpace(targetDeviceId) ? null : targetDeviceId).ConfigureAwait(false);
        }

        public async Task<bool> SendNotificationDismissAsync(string targetDeviceId, string notificationId)
        {
            if (!IsConnected || string.IsNullOrWhiteSpace(notificationId)) return false;

            var payload = new NotificationDismissPayload
            {
                NotificationId = notificationId
            };

            return await SendEncryptedAsync(
                SyncMessageTypes.NotificationDismiss,
                payload,
                string.IsNullOrWhiteSpace(targetDeviceId) ? null : targetDeviceId).ConfigureAwait(false);
        }

        public async Task<bool> SendFileAsync(string localFilePath, string? targetDeviceId, Action<double>? onProgress = null, CancellationToken ct = default)
        {
            if (!IsConnected || string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath))
                return false;

            string? baseUrl = ActiveServerUrl ?? (!string.IsNullOrEmpty(_localServerUrl) ? _localServerUrl : _serverUrl);
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(_syncSecret))
                return false;

            string fileName = Path.GetFileName(localFilePath);
            string mimeType = GuessMimeType(fileName);
            string authKey = SyncCryptoHelper.ComputeAuthKey(_syncSecret);

            FileOfferPayload? offer;
            await using (var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, useAsync: true))
            {
                using var content = new ProgressStreamContent(fs, onProgress);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/files/upload")
                {
                    Content = content
                };
                req.Headers.Add("X-Niobe-Key", authKey);
                req.Headers.Add("X-File-Name", Uri.EscapeDataString(fileName));
                req.Headers.Add("X-Mime-Type", mimeType);

                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return false;

                string respJson = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                offer = JsonSerializer.Deserialize<FileOfferPayload>(respJson, SyncJson.Options);
            }

            if (offer == null || string.IsNullOrWhiteSpace(offer.FileId))
                return false;

            return await SendEncryptedAsync(SyncMessageTypes.FileOffer, offer, targetDeviceId, ct).ConfigureAwait(false);
        }

        public async Task<string?> DownloadFileAsync(FileOfferPayload offer, string destinationFolder, Action<double>? onProgress = null, CancellationToken ct = default)
        {
            if (offer == null || string.IsNullOrWhiteSpace(offer.FileId) || string.IsNullOrWhiteSpace(destinationFolder))
                return null;

            string? baseUrl = ActiveServerUrl ?? (!string.IsNullOrEmpty(_localServerUrl) ? _localServerUrl : _serverUrl);
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(_syncSecret))
                return null;

            Directory.CreateDirectory(destinationFolder);
            string safeName = Path.GetFileName(string.IsNullOrWhiteSpace(offer.FileName) ? $"file_{offer.FileId}.bin" : offer.FileName);
            string finalPath = GetUniqueDestinationPath(destinationFolder, safeName);
            string tempPath = finalPath + ".part";

            string path = string.IsNullOrWhiteSpace(offer.DownloadPath) ? $"/files/{offer.FileId}" : offer.DownloadPath;
            string url = path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? path
                : baseUrl + (path.StartsWith('/') ? path : "/" + path);

            string authKey = SyncCryptoHelper.ComputeAuthKey(_syncSecret);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("X-Niobe-Key", authKey);

            try
            {
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return null;

                long totalExpected = resp.Content.Headers.ContentLength ?? offer.SizeBytes;
                long totalRead = 0;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[64 * 1024];

                await using (var remoteStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var localFs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    while (true)
                    {
                        int read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                        if (read <= 0) break;

                        sha.AppendData(buffer, 0, read);
                        await localFs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        totalRead += read;

                        if (totalExpected > 0)
                        {
                            onProgress?.Invoke(Math.Clamp((double)totalRead / totalExpected, 0.0, 1.0));
                        }
                    }
                }

                string actualSha = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(offer.Sha256) &&
                    !string.Equals(actualSha, offer.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tempPath); } catch { }
                    return null;
                }

                File.Move(tempPath, finalPath, overwrite: true);
                onProgress?.Invoke(1.0);
                return finalPath;
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return null;
            }
        }

        public async Task<(bool Success, string Message)> SendTestNotificationAsync(
            string? title = null,
            string? body = null,
            string? appName = null,
            bool canReply = true)
        {
            string? baseUrl = ActiveServerUrl ?? (!string.IsNullOrEmpty(_localServerUrl) ? _localServerUrl : _serverUrl);
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(_syncSecret))
                return (false, "Сервер не настроен");

            try
            {
                string authKey = SyncCryptoHelper.ComputeAuthKey(_syncSecret);
                string jsonBody = JsonSerializer.Serialize(new
                {
                    appName = appName ?? "Android SMS",
                    title = title ?? "Код подтверждения",
                    body = body ?? "Niobe Auth: код 482910 для входа на устройство.",
                    canReply,
                    fromDeviceName = _deviceName
                }, SyncJson.Options);

                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/test-notification")
                {
                    Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
                };
                req.Headers.Add("X-Niobe-Key", authKey);

                using var resp = await _probeHttp.SendAsync(req).ConfigureAwait(false);
                return resp.IsSuccessStatusCode
                    ? (true, "Тестовое уведомление отправлено через сервер")
                    : (false, $"HTTP {(int)resp.StatusCode}");
            }
            catch (Exception ex)
            {
                return (false, ShortError(ex));
            }
        }

        private async Task<bool> SendEncryptedAsync<T>(string type, T payloadObj, string? targetDeviceId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(_syncSecret)) return false;

            string plainJson = JsonSerializer.Serialize(payloadObj, SyncJson.Options);
            string encrypted = SyncCryptoHelper.EncryptString(plainJson, _syncSecret);

            var envelope = new SyncEnvelope
            {
                Type = type,
                FromDeviceId = _deviceId,
                FromDeviceName = _deviceName,
                TargetDeviceId = targetDeviceId,
                TimestampUtc = DateTimeOffset.UtcNow,
                Encrypted = true,
                Payload = encrypted
            };

            return await SendEnvelopeAsync(envelope, ct).ConfigureAwait(false);
        }

        private async Task<bool> SendEnvelopeAsync(SyncEnvelope envelope, CancellationToken ct)
        {
            var socket = _ws;
            if (socket == null || socket.State != WebSocketState.Open)
                return false;

            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, SyncJson.Options));
            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                socket = _ws;
                if (socket == null || socket.State != WebSocketState.Open)
                    return false;

                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private void UpdateConnectionState(bool connected, string statusText, string? activeUrl)
        {
            IsConnected = connected;
            StatusText = statusText;
            ActiveServerUrl = activeUrl;
            ConnectionStateChanged?.Invoke(connected, statusText, activeUrl);
        }

        private static string NormalizeHttpBaseUrl(string? raw)
        {
            string trimmed = (raw ?? string.Empty).Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(trimmed)) return string.Empty;

            if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "http://" + trimmed;
            }

            return trimmed;
        }

        private static Uri BuildWebSocketUri(string httpBaseUrl, string authKey)
        {
            string wsBase = httpBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? "wss://" + httpBaseUrl["https://".Length..]
                : httpBaseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    ? "ws://" + httpBaseUrl["http://".Length..]
                    : "ws://" + httpBaseUrl;

            return new Uri($"{wsBase.TrimEnd('/')}/ws?key={Uri.EscapeDataString(authKey)}");
        }

        private static string GetUniqueDestinationPath(string folder, string fileName)
        {
            string candidate = Path.Combine(folder, fileName);
            if (!File.Exists(candidate)) return candidate;

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int i = 2; i < 10000; i++)
            {
                string next = Path.Combine(folder, $"{stem} ({i}){ext}");
                if (!File.Exists(next)) return next;
            }

            return Path.Combine(folder, $"{stem}_{Guid.NewGuid().ToString("N")[..6]}{ext}");
        }

        private static string GuessMimeType(string fileName) =>
            Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                ".pdf" => "application/pdf",
                ".txt" or ".log" => "text/plain",
                ".json" => "application/json",
                ".zip" => "application/zip",
                ".mp4" => "video/mp4",
                ".mp3" => "audio/mpeg",
                _ => "application/octet-stream"
            };

        private static string ShortError(Exception ex)
        {
            string msg = ex.InnerException?.Message ?? ex.Message;
            return msg.Length > 48 ? msg[..48] + "…" : msg;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _loopCts?.Cancel(); } catch { }
            try { _ws?.Dispose(); } catch { }
            _http.Dispose();
            _probeHttp.Dispose();
            _sendLock.Dispose();
            _lifecycleLock.Dispose();
        }

        private sealed class ProgressStreamContent : HttpContent
        {
            private readonly Stream _source;
            private readonly long _length;
            private readonly Action<double>? _onProgress;

            public ProgressStreamContent(Stream source, Action<double>? onProgress)
            {
                _source = source;
                _length = source.CanSeek ? source.Length : -1;
                _onProgress = onProgress;
            }

            protected override bool TryComputeLength(out long length)
            {
                if (_length >= 0)
                {
                    length = _length;
                    return true;
                }
                length = 0;
                return false;
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                byte[] buffer = new byte[64 * 1024];
                long totalSent = 0;
                while (true)
                {
                    int read = await _source.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read <= 0) break;

                    await stream.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                    totalSent += read;

                    if (_length > 0)
                    {
                        _onProgress?.Invoke(Math.Clamp((double)totalSent / _length, 0.0, 1.0));
                    }
                }
                _onProgress?.Invoke(1.0);
            }
        }
    }
}
