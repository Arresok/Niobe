using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Niobe.Sync.Protocol;

namespace Niobe.SyncServer
{
    public sealed class SyncSession
    {
        public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
        public string RoomId { get; }
        public WebSocket Socket { get; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        public SyncDeviceInfo Device { get; set; } = new() { Online = true, LastSeenUtc = DateTimeOffset.UtcNow };

        public SyncSession(WebSocket socket, string roomId)
        {
            Socket = socket;
            RoomId = string.IsNullOrWhiteSpace(roomId) ? "default" : roomId;
        }
    }

    public sealed class SyncHub
    {
        private const int MaxWebSocketMessageBytes = 16 * 1024 * 1024;
        private readonly ConcurrentDictionary<string, SyncSession> _sessions = new();

        public IReadOnlyList<SyncDeviceInfo> GetOnlineDevicesSnapshot(string? roomId = null) =>
            _sessions.Values
                .Where(s =>
                    !string.IsNullOrWhiteSpace(s.Device.DeviceId) &&
                    s.Socket.State == WebSocketState.Open &&
                    (string.IsNullOrWhiteSpace(roomId) || string.Equals(s.RoomId, roomId, StringComparison.OrdinalIgnoreCase)))
                .Select(s => s.Device)
                .OrderBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                .ToList();

        public async Task HandleConnectionAsync(WebSocket socket, string roomId, CancellationToken ct)
        {
            var session = new SyncSession(socket, roomId);
            _sessions[session.ConnectionId] = session;

            var buffer = new byte[64 * 1024];
            try
            {
                while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            if (socket.State == WebSocketState.CloseReceived)
                            {
                                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None);
                            }
                            return;
                        }

                        if (ms.Length + result.Count > MaxWebSocketMessageBytes)
                        {
                            await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Payload too large", CancellationToken.None);
                            return;
                        }

                        ms.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0)
                        continue;

                    string json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    await ProcessMessageAsync(session, json, ct);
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
                    await BroadcastDevicesAsync(session.RoomId);
                }
            }
        }

        private async Task ProcessMessageAsync(SyncSession sender, string rawJson, CancellationToken ct)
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
                    if (string.IsNullOrWhiteSpace(devId))
                        devId = sender.ConnectionId;
                    if (string.IsNullOrWhiteSpace(devName))
                        devName = "Device";

                    // Close any stale duplicate socket with the same DeviceId in this room
                    foreach (var other in _sessions.Values)
                    {
                        if (other.ConnectionId != sender.ConnectionId &&
                            string.Equals(other.RoomId, sender.RoomId, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(other.Device.DeviceId, devId, StringComparison.OrdinalIgnoreCase))
                        {
                            _sessions.TryRemove(other.ConnectionId, out _);
                            try
                            {
                                if (other.Socket.State == WebSocketState.Open)
                                    await other.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Replaced by new session", CancellationToken.None);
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

                    await BroadcastDevicesAsync(sender.RoomId);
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
                                await BroadcastDevicesAsync(sender.RoomId);
                            }
                        }
                    }
                    catch { }
                    break;

                case SyncMessageTypes.Ping:
                    var pong = new SyncEnvelope
                    {
                        Type = SyncMessageTypes.Pong,
                        FromDeviceId = "server",
                        FromDeviceName = "Niobe SyncServer",
                        TimestampUtc = DateTimeOffset.UtcNow,
                        Encrypted = false,
                        Payload = "{}"
                    };
                    await SendToSessionAsync(sender, pong, ct);
                    break;

                default:
                    if (string.IsNullOrWhiteSpace(envelope.FromDeviceId))
                        envelope.FromDeviceId = sender.Device.DeviceId;
                    if (string.IsNullOrWhiteSpace(envelope.FromDeviceName))
                        envelope.FromDeviceName = sender.Device.DeviceName;

                    await RouteEnvelopeAsync(sender.ConnectionId, sender.RoomId, envelope, ct);
                    break;
            }
        }

        public async Task BroadcastServerMessageAsync(SyncEnvelope envelope, string roomId, CancellationToken ct = default)
        {
            await RouteEnvelopeAsync(senderConnectionId: string.Empty, roomId: roomId, envelope, ct);
        }

        private async Task RouteEnvelopeAsync(string senderConnectionId, string roomId, SyncEnvelope envelope, CancellationToken ct)
        {
            byte[] payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, SyncJson.Options));
            var targets = _sessions.Values.Where(s =>
                s.ConnectionId != senderConnectionId &&
                string.Equals(s.RoomId, roomId, StringComparison.OrdinalIgnoreCase) &&
                s.Socket.State == WebSocketState.Open &&
                (string.IsNullOrWhiteSpace(envelope.TargetDeviceId) ||
                 string.Equals(s.Device.DeviceId, envelope.TargetDeviceId, StringComparison.OrdinalIgnoreCase)));

            var tasks = targets.Select(target => SendBytesAsync(target, payloadBytes, ct));
            await Task.WhenAll(tasks);
        }

        private async Task BroadcastDevicesAsync(string roomId)
        {
            var devices = GetOnlineDevicesSnapshot(roomId).ToList();
            var envelope = new SyncEnvelope
            {
                Type = SyncMessageTypes.Devices,
                FromDeviceId = "server",
                FromDeviceName = "Niobe SyncServer",
                TimestampUtc = DateTimeOffset.UtcNow,
                Encrypted = false,
                Payload = JsonSerializer.Serialize(new DevicesPayload { Devices = devices }, SyncJson.Options)
            };

            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, SyncJson.Options));
            var tasks = _sessions.Values
                .Where(s => s.Socket.State == WebSocketState.Open && string.Equals(s.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
                .Select(s => SendBytesAsync(s, bytes, CancellationToken.None));
            await Task.WhenAll(tasks);
        }

        private static async Task SendToSessionAsync(SyncSession session, SyncEnvelope envelope, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, SyncJson.Options));
            await SendBytesAsync(session, bytes, ct);
        }

        private static async Task SendBytesAsync(SyncSession session, byte[] utf8Bytes, CancellationToken ct)
        {
            if (session.Socket.State != WebSocketState.Open) return;

            try
            {
                await session.SendLock.WaitAsync(ct);
                try
                {
                    if (session.Socket.State == WebSocketState.Open)
                    {
                        await session.Socket.SendAsync(new ArraySegment<byte>(utf8Bytes), WebSocketMessageType.Text, true, ct);
                    }
                }
                finally
                {
                    session.SendLock.Release();
                }
            }
            catch { }
        }
    }
}
