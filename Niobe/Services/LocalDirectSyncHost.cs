using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Niobe.Sync.Protocol;

namespace Niobe.Services
{
    public sealed class LocalDirectSyncHost : IDisposable
    {
        private const int DiscoveryUdpPort = 7891;
        private const long MaxFileBytes = 250L * 1024 * 1024;
        private const int MaxPairingBodyBytes = 16 * 1024;
        private const int MaxWebSocketMessageBytes = 16 * 1024 * 1024;
        private const int FileTtlMinutes = 30;
        private static readonly Regex SafeIdRegex = new(@"^[a-zA-Z0-9]{1,64}$", RegexOptions.Compiled);

        public sealed record DirectPairingRequestInfo(
            string RequestId,
            string DeviceName,
            string RemoteIp,
            string VerificationCode,
            DateTimeOffset ExpiresAtUtc);

        private sealed class PendingPairingRequest
        {
            public string RequestId { get; init; } = string.Empty;
            public string DeviceName { get; init; } = string.Empty;
            public string RemoteIp { get; init; } = string.Empty;
            public string VerificationCode { get; init; } = string.Empty;
            public string PairingKeyHex { get; init; } = string.Empty;
            public string Status { get; set; } = "pending";
            public string? EncryptedConfig { get; set; }
            public DateTimeOffset ExpiresAtUtc { get; set; }
            public readonly object Gate = new();
        }

        private sealed class PairRequestBody
        {
            public string DeviceName { get; set; } = string.Empty;
            public string Platform { get; set; } = string.Empty;
            public string ClientPublicKey { get; set; } = string.Empty;
        }

        private sealed class DirectSession
        {
            public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
            public WebSocket Socket { get; }
            public SemaphoreSlim SendLock { get; } = new(1, 1);
            public SyncDeviceInfo Device { get; set; } = new() { Online = true, LastSeenUtc = DateTimeOffset.UtcNow };

            public DirectSession(WebSocket socket)
            {
                Socket = socket;
            }
        }

        private sealed class StoredDirectFile
        {
            public string FileId { get; init; } = string.Empty;
            public string FileName { get; init; } = string.Empty;
            public string MimeType { get; init; } = "application/octet-stream";
            public long SizeBytes { get; init; }
            public string DiskPath { get; init; } = string.Empty;
            public DateTimeOffset ExpiresAtUtc { get; init; }
        }

        private readonly ConcurrentDictionary<string, DirectSession> _sessions = new();
        private readonly ConcurrentDictionary<string, StoredDirectFile> _files = new();
        private readonly ConcurrentDictionary<string, PendingPairingRequest> _pairingRequests = new();
        private readonly string _uploadsDir;
        private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

        public event Action<DirectPairingRequestInfo>? PairingRequested;

        private TcpListener? _tcpListener;
        private UdpClient? _udpListener;
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private Task? _udpTask;
        private Task? _cleanupTask;

        private string _secret = string.Empty;
        private string _fallbackRelayUrl = string.Empty;
        private byte[] _expectedAuthBytes = Array.Empty<byte>();
        private string _deviceName = Environment.MachineName;
        private int _port = 7890;
        private bool _disposed;

        public bool IsRunning { get; private set; }
        public int Port => _port;
        public string LocalUrl { get; private set; } = string.Empty;
        public string? LastError { get; private set; }

        public LocalDirectSyncHost()
        {
            _uploadsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Niobe",
                "SyncDirectUploads");
            Directory.CreateDirectory(_uploadsDir);
        }

        public async Task StartAsync(int port, string syncSecret, string deviceName, string? fallbackRelayUrl = null)
        {
            if (_disposed) return;

            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopInternalAsync().ConfigureAwait(false);

                _port = Math.Clamp(port, 1024, 65535);
                _secret = (syncSecret ?? string.Empty).Trim();
                _fallbackRelayUrl = (fallbackRelayUrl ?? string.Empty).Trim();
                _deviceName = string.IsNullOrWhiteSpace(deviceName) ? Environment.MachineName : deviceName.Trim();
                _expectedAuthBytes = Encoding.UTF8.GetBytes(SyncCryptoHelper.ComputeAuthKey(_secret));
                LastError = null;

                string? lanIp = GetPreferredLanIpAddress();
                LocalUrl = !string.IsNullOrEmpty(lanIp)
                    ? $"http://{lanIp}:{_port}"
                    : $"http://127.0.0.1:{_port}";

                _cts = new CancellationTokenSource();
                var ct = _cts.Token;

                _tcpListener = new TcpListener(IPAddress.Any, _port);
                _tcpListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _tcpListener.Start(64);
                IsRunning = true;

                try
                {
                    _udpListener = new UdpClient();
                    _udpListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    _udpListener.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryUdpPort));
                    _udpListener.EnableBroadcast = true;
                    _udpTask = Task.Run(() => RunUdpDiscoveryLoopAsync(_udpListener, ct), ct);
                }
                catch
                {
                    // UDP discovery port 7891 might already be bound by another instance; HTTP/WS continues normally
                }

                _acceptTask = Task.Run(() => RunAcceptLoopAsync(_tcpListener, ct), ct);
                _cleanupTask = Task.Run(() => RunCleanupLoopAsync(ct), ct);
            }
            catch (Exception ex)
            {
                IsRunning = false;
                LastError = ex.InnerException?.Message ?? ex.Message;
                await StopInternalAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifecycleLock.Release();
            }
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

        private async Task StopInternalAsync()
        {
            IsRunning = false;

            if (_cts != null)
            {
                try { _cts.Cancel(); } catch { }
            }

            try { _tcpListener?.Stop(); } catch { }
            _tcpListener = null;

            try { _udpListener?.Close(); } catch { }
            try { _udpListener?.Dispose(); } catch { }
            _udpListener = null;

            foreach (var session in _sessions.Values)
            {
                try
                {
                    if (session.Socket.State == WebSocketState.Open)
                    {
                        await session.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Host stopped", CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch { }
                try { session.Socket.Dispose(); } catch { }
            }
            _sessions.Clear();
            _pairingRequests.Clear();

            if (_acceptTask != null)
            {
                try { await _acceptTask.ConfigureAwait(false); } catch { }
                _acceptTask = null;
            }
            if (_udpTask != null)
            {
                try { await _udpTask.ConfigureAwait(false); } catch { }
                _udpTask = null;
            }
            if (_cleanupTask != null)
            {
                try { await _cleanupTask.ConfigureAwait(false); } catch { }
                _cleanupTask = null;
            }

            _cts?.Dispose();
            _cts = null;
        }

        private async Task RunUdpDiscoveryLoopAsync(UdpClient udp, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                    string msg = Encoding.UTF8.GetString(res.Buffer).Trim();
                    if (!string.Equals(msg, "NIOBE_DISCOVER_V1", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string? lanIp = GetPreferredLanIpAddress();
                    string url = !string.IsNullOrEmpty(lanIp) ? $"http://{lanIp}:{_port}" : LocalUrl;
                    string payload = JsonSerializer.Serialize(new
                    {
                        deviceName = _deviceName,
                        localUrl = url,
                        port = _port,
                        version = UpdateService.GetCurrentVersionString()
                    }, SyncJson.Options);

                    byte[] reply = Encoding.UTF8.GetBytes(payload);
                    await udp.SendAsync(reply, res.RemoteEndPoint, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                }
            }
        }

        private async Task RunAcceptLoopAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    tcp.NoDelay = true;
                    _ = Task.Run(() => HandleTcpClientAsync(tcp, ct), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                }
            }
        }

        private async Task HandleTcpClientAsync(TcpClient tcp, CancellationToken ct)
        {
            using (tcp)
            await using (var netStream = tcp.GetStream())
            {
                try
                {
                    var req = await ReadHttpRequestHeadAsync(netStream, ct).ConfigureAwait(false);
                    if (req == null) return;

                    if (req.Headers.TryGetValue("Expect", out string? expect) &&
                        expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteAsciiAsync(netStream, "HTTP/1.1 100 Continue\r\n\r\n", ct).ConfigureAwait(false);
                    }

                    if (req.Method == "GET" && req.Path == "/health")
                    {
                        string json = JsonSerializer.Serialize(new
                        {
                            status = "ok",
                            mode = "direct",
                            version = UpdateService.GetCurrentVersionString(),
                            deviceName = _deviceName,
                            onlineDevices = GetOnlineDevicesSnapshot().Count
                        }, SyncJson.Options);
                        await WriteJsonResponseAsync(netStream, 200, "OK", json, ct).ConfigureAwait(false);
                        return;
                    }

                    if (req.Method == "POST" && req.Path == "/pair/request")
                    {
                        await HandlePairRequestAsync(tcp, netStream, req, ct).ConfigureAwait(false);
                        return;
                    }

                    if (req.Method == "GET" && req.Path == "/pair/status")
                    {
                        await HandlePairStatusAsync(netStream, req, ct).ConfigureAwait(false);
                        return;
                    }

                    if (!IsAuthorized(req))
                    {
                        await WriteSimpleResponseAsync(netStream, 401, "Unauthorized", "Unauthorized", ct).ConfigureAwait(false);
                        return;
                    }

                    if (req.Method == "GET" && req.Path == "/api/devices")
                    {
                        string json = JsonSerializer.Serialize(GetOnlineDevicesSnapshot(), SyncJson.Options);
                        await WriteJsonResponseAsync(netStream, 200, "OK", json, ct).ConfigureAwait(false);
                        return;
                    }

                    if (req.Method == "GET" && req.Path == "/ws")
                    {
                        if (!req.Headers.TryGetValue("Sec-WebSocket-Key", out string? wsKey) || string.IsNullOrWhiteSpace(wsKey))
                        {
                            await WriteSimpleResponseAsync(netStream, 400, "Bad Request", "Missing Sec-WebSocket-Key", ct).ConfigureAwait(false);
                            return;
                        }

                        string accept = ComputeWebSocketAccept(wsKey.Trim());
                        string handshake =
                            "HTTP/1.1 101 Switching Protocols\r\n" +
                            "Upgrade: websocket\r\n" +
                            "Connection: Upgrade\r\n" +
                            $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
                        await WriteAsciiAsync(netStream, handshake, ct).ConfigureAwait(false);

                        using var ws = WebSocket.CreateFromStream(netStream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(25));
                        await HandleWebSocketSessionAsync(ws, ct).ConfigureAwait(false);
                        return;
                    }

                    if (req.Method == "POST" && req.Path == "/files/upload")
                    {
                        await HandleFileUploadAsync(netStream, req, ct).ConfigureAwait(false);
                        return;
                    }

                    if (req.Method == "GET" && req.Path.StartsWith("/files/", StringComparison.OrdinalIgnoreCase))
                    {
                        string fileId = req.Path["/files/".Length..].Trim('/');
                        await HandleFileDownloadAsync(netStream, fileId, ct).ConfigureAwait(false);
                        return;
                    }

                    await WriteSimpleResponseAsync(netStream, 404, "Not Found", "Not Found", ct).ConfigureAwait(false);
                }
                catch { }
            }
        }

        private async Task HandleFileUploadAsync(NetworkStream netStream, HttpRequestHead req, CancellationToken ct)
        {
            req.Headers.TryGetValue("X-File-Name", out string? encodedName);
            string safeName = string.IsNullOrWhiteSpace(encodedName)
                ? $"file_{DateTime.UtcNow:yyyyMMdd_HHmmss}.bin"
                : Path.GetFileName(Uri.UnescapeDataString(encodedName.Trim()));
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "file.bin";

            req.Headers.TryGetValue("X-Mime-Type", out string? mimeType);
            string resolvedMime = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType.Trim();

            bool isChunked = req.Headers.TryGetValue("Transfer-Encoding", out string? te) &&
                             te.Contains("chunked", StringComparison.OrdinalIgnoreCase);

            long contentLength = -1;
            if (!isChunked &&
                req.Headers.TryGetValue("Content-Length", out string? clStr) &&
                long.TryParse(clStr, out long parsedCl))
            {
                contentLength = parsedCl;
            }

            if (!isChunked && contentLength < 0)
            {
                await WriteSimpleResponseAsync(netStream, 411, "Length Required", "Content-Length required", ct).ConfigureAwait(false);
                return;
            }

            if (contentLength > MaxFileBytes)
            {
                await WriteSimpleResponseAsync(netStream, 413, "Payload Too Large", "File too large", ct).ConfigureAwait(false);
                return;
            }

            string fileId = Guid.NewGuid().ToString("N");
            string diskPath = Path.Combine(_uploadsDir, fileId + ".bin");

            await using var bodyStream = new PrefixedNetworkStream(netStream, req.BodyPrefix);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long totalWritten = 0;

            try
            {
                await using (var fs = new FileStream(diskPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    if (isChunked)
                    {
                        totalWritten = await CopyChunkedBodyAsync(bodyStream, fs, sha, MaxFileBytes, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        totalWritten = await CopyFixedBodyAsync(bodyStream, fs, sha, contentLength, ct).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                try { if (File.Exists(diskPath)) File.Delete(diskPath); } catch { }
                await WriteSimpleResponseAsync(netStream, 400, "Bad Request", "Upload failed", ct).ConfigureAwait(false);
                return;
            }

            string shaHex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            _files[fileId] = new StoredDirectFile
            {
                FileId = fileId,
                FileName = safeName,
                MimeType = resolvedMime,
                SizeBytes = totalWritten,
                DiskPath = diskPath,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(FileTtlMinutes)
            };

            var offer = new FileOfferPayload
            {
                FileId = fileId,
                FileName = safeName,
                SizeBytes = totalWritten,
                MimeType = resolvedMime,
                DownloadPath = $"/files/{fileId}",
                Sha256 = shaHex
            };

            string json = JsonSerializer.Serialize(offer, SyncJson.Options);
            await WriteJsonResponseAsync(netStream, 200, "OK", json, ct).ConfigureAwait(false);
        }

        public bool ApprovePairing(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId) || !_pairingRequests.TryGetValue(requestId, out var entry))
                return false;

            lock (entry.Gate)
            {
                if (entry.ExpiresAtUtc <= DateTimeOffset.UtcNow || !string.Equals(entry.Status, "pending", StringComparison.Ordinal))
                    return false;

                string? lanIp = GetPreferredLanIpAddress();
                if (!string.IsNullOrEmpty(lanIp))
                {
                    LocalUrl = $"http://{lanIp}:{_port}";
                }
                string effectiveLocalUrl = !string.IsNullOrEmpty(lanIp) ? $"http://{lanIp}:{_port}" : LocalUrl;

                var qrPayload = new PairingQrPayload
                {
                    ServerUrl = _fallbackRelayUrl,
                    LocalServerUrl = effectiveLocalUrl,
                    SyncSecret = _secret,
                    Version = UpdateService.GetCurrentVersionString()
                };
                string plainJson = JsonSerializer.Serialize(qrPayload, SyncJson.Options);
                entry.EncryptedConfig = SyncCryptoHelper.EncryptString(plainJson, entry.PairingKeyHex);
                entry.Status = "approved";
                entry.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(20);
                return true;
            }
        }

        public bool RejectPairing(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId) || !_pairingRequests.TryGetValue(requestId, out var entry))
                return false;

            lock (entry.Gate)
            {
                if (!string.Equals(entry.Status, "pending", StringComparison.Ordinal))
                    return false;

                entry.Status = "rejected";
                entry.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(15);
                return true;
            }
        }

        private async Task HandlePairRequestAsync(TcpClient tcp, NetworkStream netStream, HttpRequestHead req, CancellationToken ct)
        {
            PurgeExpiredPairingRequests();
            if (_pairingRequests.Count >= 3)
            {
                await WriteSimpleResponseAsync(netStream, 429, "Too Many Requests", "Too many active pairing requests", ct).ConfigureAwait(false);
                return;
            }

            if (string.IsNullOrWhiteSpace(_secret))
            {
                await WriteSimpleResponseAsync(netStream, 503, "Service Unavailable", "SyncSecret is not configured", ct).ConfigureAwait(false);
                return;
            }

            byte[]? bodyBytes = await ReadBoundedRequestBodyAsync(netStream, req, MaxPairingBodyBytes, ct).ConfigureAwait(false);
            if (bodyBytes == null)
            {
                await WriteSimpleResponseAsync(netStream, 400, "Bad Request", "Invalid pairing request body", ct).ConfigureAwait(false);
                return;
            }

            PairRequestBody? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<PairRequestBody>(bodyBytes, SyncJson.Options);
            }
            catch
            {
                parsed = null;
            }

            if (parsed == null || string.IsNullOrWhiteSpace(parsed.ClientPublicKey))
            {
                await WriteSimpleResponseAsync(netStream, 400, "Bad Request", "Missing clientPublicKey", ct).ConfigureAwait(false);
                return;
            }

            string canonicalClientPub;
            string serverPubB64;
            byte[] sharedSecretZ;
            try
            {
                byte[] clientPubBytes = Convert.FromBase64String(parsed.ClientPublicKey.Trim());
                canonicalClientPub = Convert.ToBase64String(clientPubBytes);
                using var phoneEcdh = ECDiffieHellman.Create();
                phoneEcdh.ImportSubjectPublicKeyInfo(clientPubBytes, out _);

                using var pcEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                serverPubB64 = Convert.ToBase64String(pcEcdh.PublicKey.ExportSubjectPublicKeyInfo());
                sharedSecretZ = pcEcdh.DeriveRawSecretAgreement(phoneEcdh.PublicKey);
            }
            catch
            {
                await WriteSimpleResponseAsync(netStream, 400, "Bad Request", "Invalid ECDH P-256 public key", ct).ConfigureAwait(false);
                return;
            }

            string requestId = Guid.NewGuid().ToString("N");
            string pairingKeyHex;
            string verificationCode;
            try
            {
                byte[] pairInput = CombineBytes(
                    Encoding.UTF8.GetBytes("niobe-pair-v1:"),
                    sharedSecretZ,
                    Encoding.UTF8.GetBytes(":" + requestId));
                pairingKeyHex = Convert.ToHexString(SHA256.HashData(pairInput)).ToLowerInvariant();

                byte[] sasInput = CombineBytes(
                    Encoding.UTF8.GetBytes("niobe-sas-v1:"),
                    sharedSecretZ,
                    Encoding.UTF8.GetBytes($":{requestId}:{canonicalClientPub}:{serverPubB64}"));
                byte[] sasHash = SHA256.HashData(sasInput);
                uint sasVal = (uint)(((sasHash[0] & 0x7F) << 24) | (sasHash[1] << 16) | (sasHash[2] << 8) | sasHash[3]);
                verificationCode = (sasVal % 1_000_000U).ToString("D6", CultureInfo.InvariantCulture);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sharedSecretZ);
            }

            string safeDeviceName = string.IsNullOrWhiteSpace(parsed.DeviceName)
                ? "Android"
                : parsed.DeviceName.Trim();
            if (safeDeviceName.Length > 64) safeDeviceName = safeDeviceName[..64];

            string remoteIp = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
            var expiresAt = DateTimeOffset.UtcNow.AddSeconds(60);

            var pending = new PendingPairingRequest
            {
                RequestId = requestId,
                DeviceName = safeDeviceName,
                RemoteIp = remoteIp,
                VerificationCode = verificationCode,
                PairingKeyHex = pairingKeyHex,
                Status = "pending",
                ExpiresAtUtc = expiresAt
            };
            _pairingRequests[requestId] = pending;

            try
            {
                PairingRequested?.Invoke(new DirectPairingRequestInfo(
                    requestId,
                    safeDeviceName,
                    remoteIp,
                    verificationCode,
                    expiresAt));
            }
            catch { }

            string responseJson = JsonSerializer.Serialize(new
            {
                requestId,
                pcName = _deviceName,
                serverPublicKey = serverPubB64,
                expiresInSeconds = 60
            }, SyncJson.Options);
            await WriteJsonResponseAsync(netStream, 200, "OK", responseJson, ct).ConfigureAwait(false);
        }

        private async Task HandlePairStatusAsync(NetworkStream netStream, HttpRequestHead req, CancellationToken ct)
        {
            if (!req.Query.TryGetValue("id", out string? requestId) ||
                string.IsNullOrWhiteSpace(requestId) ||
                !SafeIdRegex.IsMatch(requestId) ||
                !_pairingRequests.TryGetValue(requestId, out var entry))
            {
                string expiredJson = JsonSerializer.Serialize(new { status = "expired", encryptedConfig = (string?)null }, SyncJson.Options);
                await WriteJsonResponseAsync(netStream, 200, "OK", expiredJson, ct).ConfigureAwait(false);
                return;
            }

            string respStatus;
            string? encCfg = null;
            lock (entry.Gate)
            {
                if (entry.ExpiresAtUtc <= DateTimeOffset.UtcNow)
                {
                    _pairingRequests.TryRemove(requestId, out _);
                    respStatus = "expired";
                }
                else if (string.Equals(entry.Status, "approved", StringComparison.Ordinal))
                {
                    _pairingRequests.TryRemove(requestId, out _);
                    respStatus = "approved";
                    encCfg = entry.EncryptedConfig;
                }
                else if (string.Equals(entry.Status, "rejected", StringComparison.Ordinal))
                {
                    _pairingRequests.TryRemove(requestId, out _);
                    respStatus = "rejected";
                }
                else
                {
                    respStatus = "pending";
                }
            }

            string json = JsonSerializer.Serialize(new { status = respStatus, encryptedConfig = encCfg }, SyncJson.Options);
            await WriteJsonResponseAsync(netStream, 200, "OK", json, ct).ConfigureAwait(false);
        }

        private async Task<byte[]?> ReadBoundedRequestBodyAsync(NetworkStream netStream, HttpRequestHead req, int maxBytes, CancellationToken ct)
        {
            bool isChunked = req.Headers.TryGetValue("Transfer-Encoding", out string? te) &&
                             te.Contains("chunked", StringComparison.OrdinalIgnoreCase);

            long contentLength = -1;
            if (!isChunked &&
                req.Headers.TryGetValue("Content-Length", out string? clStr) &&
                long.TryParse(clStr, out long parsedCl))
            {
                contentLength = parsedCl;
            }

            if (!isChunked && (contentLength <= 0 || contentLength > maxBytes))
                return null;

            try
            {
                await using var bodyStream = new PrefixedNetworkStream(netStream, req.BodyPrefix);
                using var ms = new MemoryStream();
                if (isChunked)
                {
                    await CopyChunkedBodyAsync(bodyStream, ms, sha: null, maxBytes, ct).ConfigureAwait(false);
                }
                else
                {
                    await CopyFixedBodyAsync(bodyStream, ms, sha: null, contentLength, ct).ConfigureAwait(false);
                }
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private void PurgeExpiredPairingRequests()
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var kv in _pairingRequests)
            {
                if (kv.Value.ExpiresAtUtc <= now)
                {
                    _pairingRequests.TryRemove(kv.Key, out _);
                }
            }
        }

        private static byte[] CombineBytes(params byte[][] arrays)
        {
            int len = 0;
            foreach (var a in arrays) len += a.Length;
            byte[] res = new byte[len];
            int offset = 0;
            foreach (var a in arrays)
            {
                Buffer.BlockCopy(a, 0, res, offset, a.Length);
                offset += a.Length;
            }
            return res;
        }

        private async Task HandleFileDownloadAsync(NetworkStream netStream, string fileId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(fileId) ||
                !SafeIdRegex.IsMatch(fileId) ||
                !_files.TryGetValue(fileId, out var meta) ||
                meta.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
                !File.Exists(meta.DiskPath))
            {
                await WriteSimpleResponseAsync(netStream, 404, "Not Found", "File not found", ct).ConfigureAwait(false);
                return;
            }

            long length = new FileInfo(meta.DiskPath).Length;
            string encodedFileName = Uri.EscapeDataString(meta.FileName);
            string header =
                "HTTP/1.1 200 OK\r\n" +
                $"Content-Type: {meta.MimeType}\r\n" +
                $"Content-Length: {length}\r\n" +
                $"Content-Disposition: attachment; filename*=UTF-8''{encodedFileName}\r\n" +
                "Connection: close\r\n\r\n";

            await WriteAsciiAsync(netStream, header, ct).ConfigureAwait(false);
            await using var fs = new FileStream(meta.DiskPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            await fs.CopyToAsync(netStream, 64 * 1024, ct).ConfigureAwait(false);
            await netStream.FlushAsync(ct).ConfigureAwait(false);
        }

        private async Task HandleWebSocketSessionAsync(WebSocket socket, CancellationToken ct)
        {
            var session = new DirectSession(socket);
            _sessions[session.ConnectionId] = session;

            byte[] buffer = new byte[64 * 1024];
            try
            {
                while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            if (socket.State == WebSocketState.CloseReceived)
                            {
                                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None).ConfigureAwait(false);
                            }
                            return;
                        }

                        if (ms.Length + result.Count > MaxWebSocketMessageBytes)
                        {
                            await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Too large", CancellationToken.None).ConfigureAwait(false);
                            return;
                        }

                        ms.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0)
                        continue;

                    string rawJson = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    await ProcessSocketMessageAsync(session, rawJson, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            finally
            {
                _sessions.TryRemove(session.ConnectionId, out _);
                session.SendLock.Dispose();
                if (!string.IsNullOrWhiteSpace(session.Device.DeviceId))
                {
                    await BroadcastDevicesAsync().ConfigureAwait(false);
                }
            }
        }

        private async Task ProcessSocketMessageAsync(DirectSession sender, string rawJson, CancellationToken ct)
        {
            SyncEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize<SyncEnvelope>(rawJson, SyncJson.Options);
            }
            catch
            {
                return;
            }

            if (envelope == null || string.IsNullOrWhiteSpace(envelope.Type))
                return;

            sender.Device.LastSeenUtc = DateTimeOffset.UtcNow;

            switch (envelope.Type)
            {
                case SyncMessageTypes.Hello:
                    HelloPayload? hello = null;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(envelope.Payload))
                            hello = JsonSerializer.Deserialize<HelloPayload>(envelope.Payload, SyncJson.Options);
                    }
                    catch { }

                    string devId = !string.IsNullOrWhiteSpace(hello?.DeviceId) ? hello.DeviceId : envelope.FromDeviceId;
                    string devName = !string.IsNullOrWhiteSpace(hello?.DeviceName) ? hello.DeviceName : envelope.FromDeviceName;
                    if (string.IsNullOrWhiteSpace(devId)) devId = sender.ConnectionId;
                    if (string.IsNullOrWhiteSpace(devName)) devName = "Device";

                    foreach (var other in _sessions.Values)
                    {
                        if (other.ConnectionId != sender.ConnectionId &&
                            string.Equals(other.Device.DeviceId, devId, StringComparison.OrdinalIgnoreCase))
                        {
                            _sessions.TryRemove(other.ConnectionId, out _);
                            try
                            {
                                if (other.Socket.State == WebSocketState.Open)
                                    await other.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Replaced", CancellationToken.None).ConfigureAwait(false);
                            }
                            catch { }
                        }
                    }

                    sender.Device = new SyncDeviceInfo
                    {
                        DeviceId = devId,
                        DeviceName = devName,
                        Platform = string.IsNullOrWhiteSpace(hello?.Platform) ? "unknown" : hello.Platform,
                        Online = true,
                        LastSeenUtc = DateTimeOffset.UtcNow
                    };

                    await BroadcastDevicesAsync().ConfigureAwait(false);
                    break;

                case SyncMessageTypes.DeviceStatus:
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(envelope.Payload))
                        {
                            var status = JsonSerializer.Deserialize<DeviceStatusPayload>(envelope.Payload, SyncJson.Options);
                            if (status != null)
                            {
                                sender.Device.BatteryPercent = status.BatteryPercent;
                                sender.Device.IsCharging = status.IsCharging;
                                await BroadcastDevicesAsync().ConfigureAwait(false);
                            }
                        }
                    }
                    catch { }
                    break;

                case SyncMessageTypes.Ping:
                    var pong = new SyncEnvelope
                    {
                        Type = SyncMessageTypes.Pong,
                        FromDeviceId = "direct-host",
                        FromDeviceName = _deviceName,
                        TimestampUtc = DateTimeOffset.UtcNow,
                        Encrypted = false,
                        Payload = "{}"
                    };
                    byte[] pongBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(pong, SyncJson.Options));
                    await SendBytesAsync(sender, pongBytes, ct).ConfigureAwait(false);
                    break;

                default:
                    if (string.IsNullOrWhiteSpace(envelope.FromDeviceId))
                        envelope.FromDeviceId = sender.Device.DeviceId;
                    if (string.IsNullOrWhiteSpace(envelope.FromDeviceName))
                        envelope.FromDeviceName = sender.Device.DeviceName;

                    byte[] payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, SyncJson.Options));
                    var targets = _sessions.Values.Where(s =>
                        s.ConnectionId != sender.ConnectionId &&
                        s.Socket.State == WebSocketState.Open &&
                        (string.IsNullOrWhiteSpace(envelope.TargetDeviceId) ||
                         string.Equals(s.Device.DeviceId, envelope.TargetDeviceId, StringComparison.OrdinalIgnoreCase)));

                    await Task.WhenAll(targets.Select(t => SendBytesAsync(t, payloadBytes, ct))).ConfigureAwait(false);
                    break;
            }
        }

        private async Task BroadcastDevicesAsync()
        {
            var devices = GetOnlineDevicesSnapshot();
            var envelope = new SyncEnvelope
            {
                Type = SyncMessageTypes.Devices,
                FromDeviceId = "direct-host",
                FromDeviceName = _deviceName,
                TimestampUtc = DateTimeOffset.UtcNow,
                Encrypted = false,
                Payload = JsonSerializer.Serialize(new DevicesPayload { Devices = devices }, SyncJson.Options)
            };

            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, SyncJson.Options));
            var targets = _sessions.Values.Where(s => s.Socket.State == WebSocketState.Open);
            await Task.WhenAll(targets.Select(s => SendBytesAsync(s, bytes, CancellationToken.None))).ConfigureAwait(false);
        }

        private List<SyncDeviceInfo> GetOnlineDevicesSnapshot() =>
            _sessions.Values
                .Where(s => !string.IsNullOrWhiteSpace(s.Device.DeviceId) && s.Socket.State == WebSocketState.Open)
                .Select(s => s.Device)
                .OrderBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                .ToList();

        private static async Task SendBytesAsync(DirectSession session, byte[] utf8Bytes, CancellationToken ct)
        {
            if (session.Socket.State != WebSocketState.Open) return;
            try
            {
                await session.SendLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (session.Socket.State == WebSocketState.Open)
                    {
                        await session.Socket.SendAsync(new ArraySegment<byte>(utf8Bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    session.SendLock.Release();
                }
            }
            catch { }
        }

        private async Task RunCleanupLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
                    var now = DateTimeOffset.UtcNow;
                    foreach (var kv in _files)
                    {
                        if (kv.Value.ExpiresAtUtc <= now || !File.Exists(kv.Value.DiskPath))
                        {
                            _files.TryRemove(kv.Key, out _);
                            try { if (File.Exists(kv.Value.DiskPath)) File.Delete(kv.Value.DiskPath); } catch { }
                        }
                    }
                    PurgeExpiredPairingRequests();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch { }
            }
        }

        private bool IsAuthorized(HttpRequestHead req)
        {
            if (_expectedAuthBytes.Length == 0) return false;

            if (!req.Headers.TryGetValue("X-Niobe-Key", out string? supplied) || string.IsNullOrWhiteSpace(supplied))
            {
                req.Query.TryGetValue("key", out supplied);
            }
            if (string.IsNullOrWhiteSpace(supplied)) return false;

            byte[] suppliedBytes = Encoding.UTF8.GetBytes(supplied.Trim());
            return suppliedBytes.Length == _expectedAuthBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(suppliedBytes, _expectedAuthBytes);
        }

        private static string ComputeWebSocketAccept(string secKey)
        {
            byte[] combined = Encoding.ASCII.GetBytes(secKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11");
            return Convert.ToBase64String(SHA1.HashData(combined));
        }

        public static string? GetPreferredLanIpAddress()
        {
            try
            {
                var candidates = new List<(int Score, string Ip)>();
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;

                    string nameDesc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                    if (nameDesc.Contains("hyper-v") || nameDesc.Contains("vethernet") ||
                        nameDesc.Contains("wsl") || nameDesc.Contains("vmware") ||
                        nameDesc.Contains("virtualbox") || nameDesc.Contains("tailscale") ||
                        nameDesc.Contains("wireguard") || nameDesc.Contains("zerotier") ||
                        nameDesc.Contains("docker") || nameDesc.Contains("radmin") ||
                        nameDesc.Contains("hamachi") || nameDesc.Contains("tap-") ||
                        nameDesc.Contains("loopback"))
                    {
                        continue;
                    }

                    var props = ni.GetIPProperties();
                    bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);

                    foreach (var unicast in props.UnicastAddresses)
                    {
                        var addr = unicast.Address;
                        if (addr.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(addr))
                            continue;

                        byte[] bytes = addr.GetAddressBytes();
                        if (bytes[0] == 169 && bytes[1] == 254)
                            continue;

                        int score = hasGateway ? 100 : 10;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 20;
                        else if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) score += 15;
                        candidates.Add((score, addr.ToString()));
                    }
                }

                return candidates.OrderByDescending(c => c.Score).FirstOrDefault().Ip;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<HttpRequestHead?> ReadHttpRequestHeadAsync(NetworkStream stream, CancellationToken ct)
        {
            const int MaxHeaderBytes = 64 * 1024;
            byte[] acc = new byte[MaxHeaderBytes];
            int total = 0;
            int headerEndIndex = -1;

            while (total < MaxHeaderBytes)
            {
                int read = await stream.ReadAsync(acc.AsMemory(total, MaxHeaderBytes - total), ct).ConfigureAwait(false);
                if (read <= 0) return null;
                total += read;

                headerEndIndex = IndexOfHeaderEnd(acc, total);
                if (headerEndIndex >= 0) break;
            }

            if (headerEndIndex < 0) return null;

            string rawHead = Encoding.ASCII.GetString(acc, 0, headerEndIndex);
            string[] lines = rawHead.Split("\r\n", StringSplitOptions.None);
            if (lines.Length == 0) return null;

            string[] reqParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (reqParts.Length < 2) return null;

            string method = reqParts[0].ToUpperInvariant();
            string rawTarget = reqParts[1];
            string path = rawTarget;
            var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawTarget[..qIdx];
                string qStr = rawTarget[(qIdx + 1)..];
                foreach (string pair in qStr.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eqIdx = pair.IndexOf('=');
                    if (eqIdx > 0)
                    {
                        string k = Uri.UnescapeDataString(pair[..eqIdx]);
                        string v = Uri.UnescapeDataString(pair[(eqIdx + 1)..]);
                        query[k] = v;
                    }
                }
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
                }
            }

            int bodyStart = headerEndIndex + 4;
            int prefixLen = total - bodyStart;
            byte[] prefix = prefixLen > 0 ? acc[bodyStart..total] : Array.Empty<byte>();
            return new HttpRequestHead(method, path, query, headers, prefix);
        }

        private static int IndexOfHeaderEnd(byte[] buf, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static async Task<long> CopyFixedBodyAsync(
            PrefixedNetworkStream src,
            Stream dst,
            IncrementalHash? sha,
            long length,
            CancellationToken ct)
        {
            byte[] buf = new byte[64 * 1024];
            long remaining = length;
            long written = 0;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buf.Length, remaining);
                int read = await src.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                if (read <= 0) throw new EndOfStreamException();
                sha?.AppendData(buf, 0, read);
                await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                remaining -= read;
                written += read;
            }
            return written;
        }

        private static async Task<long> CopyChunkedBodyAsync(
            PrefixedNetworkStream src,
            Stream dst,
            IncrementalHash? sha,
            long maxBytes,
            CancellationToken ct)
        {
            byte[] buf = new byte[64 * 1024];
            long written = 0;

            while (true)
            {
                string sizeLine = await ReadAsciiLineAsync(src, ct).ConfigureAwait(false);
                int semi = sizeLine.IndexOf(';');
                if (semi >= 0) sizeLine = sizeLine[..semi];
                if (!int.TryParse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize) || chunkSize < 0)
                    throw new InvalidDataException("Invalid chunk header");

                if (chunkSize == 0)
                {
                    while (true)
                    {
                        string trailer = await ReadAsciiLineAsync(src, ct).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(trailer)) break;
                    }
                    break;
                }

                if (written + chunkSize > maxBytes)
                    throw new InvalidOperationException("Upload exceeds maximum size");

                int remaining = chunkSize;
                while (remaining > 0)
                {
                    int toRead = Math.Min(buf.Length, remaining);
                    int read = await src.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read <= 0) throw new EndOfStreamException();
                    sha?.AppendData(buf, 0, read);
                    await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    remaining -= read;
                    written += read;
                }

                // Consume trailing CRLF after each chunk
                await ReadAsciiLineAsync(src, ct).ConfigureAwait(false);
            }

            return written;
        }

        private static async Task<string> ReadAsciiLineAsync(PrefixedNetworkStream src, CancellationToken ct)
        {
            var ms = new MemoryStream();
            byte[] b = new byte[1];
            while (true)
            {
                int read = await src.ReadAsync(b.AsMemory(0, 1), ct).ConfigureAwait(false);
                if (read <= 0) throw new EndOfStreamException();
                if (b[0] == '\n') break;
                if (b[0] != '\r') ms.WriteByte(b[0]);
                if (ms.Length > 4096) throw new InvalidDataException("Line too long");
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        private static async Task WriteJsonResponseAsync(NetworkStream stream, int code, string reason, string json, CancellationToken ct)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            string head =
                $"HTTP/1.1 {code} {reason}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Connection: close\r\n\r\n";
            await WriteAsciiAsync(stream, head, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        private static async Task WriteSimpleResponseAsync(NetworkStream stream, int code, string reason, string text, CancellationToken ct)
        {
            byte[] body = Encoding.UTF8.GetBytes(text);
            string head =
                $"HTTP/1.1 {code} {reason}\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Connection: close\r\n\r\n";
            await WriteAsciiAsync(stream, head, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        private static async Task WriteAsciiAsync(NetworkStream stream, string ascii, CancellationToken ct)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(ascii);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts?.Cancel(); } catch { }
            try { _tcpListener?.Stop(); } catch { }
            try { _udpListener?.Dispose(); } catch { }
            _lifecycleLock.Dispose();
        }

        private sealed record HttpRequestHead(
            string Method,
            string Path,
            Dictionary<string, string> Query,
            Dictionary<string, string> Headers,
            byte[] BodyPrefix);

        private sealed class PrefixedNetworkStream : Stream
        {
            private readonly NetworkStream _inner;
            private readonly byte[] _prefix;
            private int _prefixOffset;

            public PrefixedNetworkStream(NetworkStream inner, byte[] prefix)
            {
                _inner = inner;
                _prefix = prefix;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_prefixOffset < _prefix.Length)
                {
                    int avail = Math.Min(count, _prefix.Length - _prefixOffset);
                    Buffer.BlockCopy(_prefix, _prefixOffset, buffer, offset, avail);
                    _prefixOffset += avail;
                    return avail;
                }
                return _inner.Read(buffer, offset, count);
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_prefixOffset < _prefix.Length)
                {
                    int avail = Math.Min(buffer.Length, _prefix.Length - _prefixOffset);
                    _prefix.AsMemory(_prefixOffset, avail).CopyTo(buffer);
                    _prefixOffset += avail;
                    return avail;
                }
                return await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
