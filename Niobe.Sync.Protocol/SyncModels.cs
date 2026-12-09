using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Niobe.Sync.Protocol
{
    public static class SyncMessageTypes
    {
        public const string Hello = "hello";
        public const string Devices = "devices";
        public const string Clipboard = "clipboard";
        public const string Notification = "notification";
        public const string NotificationReply = "notification_reply";
        public const string NotificationDismiss = "notification_dismiss";
        public const string FileOffer = "file_offer";
        public const string DeviceStatus = "device_status";
        public const string OpenUrl = "open_url";
        public const string ClipboardHistoryRequest = "clipboard_history_request";
        public const string ClipboardHistory = "clipboard_history";
        public const string Ping = "ping";
        public const string Pong = "pong";
    }

    public static class SyncJson
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };
    }

    public sealed class SyncDeviceInfo
    {
        public string DeviceId { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string Platform { get; set; } = string.Empty;
        public bool Online { get; set; }
        public int? BatteryPercent { get; set; }
        public bool? IsCharging { get; set; }
        public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    public sealed class SyncEnvelope
    {
        public string Type { get; set; } = string.Empty;
        public string MessageId { get; set; } = Guid.NewGuid().ToString("N");
        public string FromDeviceId { get; set; } = string.Empty;
        public string FromDeviceName { get; set; } = string.Empty;
        public string? TargetDeviceId { get; set; }
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public bool Encrypted { get; set; }
        public string Payload { get; set; } = string.Empty;
    }

    public sealed class HelloPayload
    {
        public string DeviceId { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string Platform { get; set; } = string.Empty;
        public string AppVersion { get; set; } = string.Empty;
    }

    public sealed class DevicesPayload
    {
        public List<SyncDeviceInfo> Devices { get; set; } = new();
    }

    public sealed class ClipboardSyncPayload
    {
        public string Kind { get; set; } = "text";
        public string? Text { get; set; }
        public string? ImageBase64 { get; set; }
        public int ImageWidth { get; set; }
        public int ImageHeight { get; set; }
        public string ContentHash { get; set; } = string.Empty;
    }

    public sealed class NotificationSyncPayload
    {
        public string NotificationId { get; set; } = Guid.NewGuid().ToString("N");
        public string AppPackage { get; set; } = string.Empty;
        public string AppName { get; set; } = string.Empty;
        public string? AppIconBase64 { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public bool CanReply { get; set; }
        public string? OtpCode { get; set; }
        public string? AccentHex { get; set; }
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    public sealed class NotificationReplyPayload
    {
        public string NotificationId { get; set; } = string.Empty;
        public string ReplyText { get; set; } = string.Empty;
    }

    public sealed class NotificationDismissPayload
    {
        public string NotificationId { get; set; } = string.Empty;
    }

    public sealed class FileOfferPayload
    {
        public string FileId { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string MimeType { get; set; } = "application/octet-stream";
        public string DownloadPath { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
    }

    public sealed class DeviceStatusPayload
    {
        public int? BatteryPercent { get; set; }
        public bool? IsCharging { get; set; }
    }

    public sealed class OpenUrlPayload
    {
        public string Url { get; set; } = string.Empty;
    }

    public sealed class ClipboardHistoryRequestPayload
    {
        public int Limit { get; set; } = 15;
    }

    public sealed class ClipboardHistoryItemDto
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = "text";
        public string? Text { get; set; }
        public string Preview { get; set; } = string.Empty;
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public string? SourceDeviceName { get; set; }
    }

    public sealed class ClipboardHistoryPayload
    {
        public List<ClipboardHistoryItemDto> Items { get; set; } = new();
    }

    public sealed class PairingQrPayload
    {
        public string ServerUrl { get; set; } = string.Empty;
        public string LocalServerUrl { get; set; } = string.Empty;
        public string SyncSecret { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
    }
}
