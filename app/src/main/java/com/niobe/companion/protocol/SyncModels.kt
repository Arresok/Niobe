package com.niobe.companion.protocol

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.time.Instant
import java.util.UUID

object SyncMessageTypes {
    const val HELLO = "hello"
    const val DEVICES = "devices"
    const val CLIPBOARD = "clipboard"
    const val NOTIFICATION = "notification"
    const val NOTIFICATION_REPLY = "notification_reply"
    const val NOTIFICATION_DISMISS = "notification_dismiss"
    const val FILE_OFFER = "file_offer"
    const val DEVICE_STATUS = "device_status"
    const val OPEN_URL = "open_url"
    const val CLIPBOARD_HISTORY_REQUEST = "clipboard_history_request"
    const val CLIPBOARD_HISTORY = "clipboard_history"
    const val PING = "ping"
    const val PONG = "pong"
}

object SyncJson {
    val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        isLenient = true
    }
}

@Serializable
data class SyncDeviceInfo(
    val deviceId: String = "",
    val deviceName: String = "",
    val platform: String = "",
    val online: Boolean = false,
    val batteryPercent: Int? = null,
    val isCharging: Boolean? = null,
    val lastSeenUtc: String = ""
)

@Serializable
data class SyncEnvelope(
    val type: String = "",
    val messageId: String = UUID.randomUUID().toString().replace("-", ""),
    val fromDeviceId: String = "",
    val fromDeviceName: String = "",
    val targetDeviceId: String? = null,
    val timestampUtc: String = Instant.now().toString(),
    val encrypted: Boolean = false,
    val payload: String = ""
)

@Serializable
data class HelloPayload(
    val deviceId: String = "",
    val deviceName: String = "",
    val platform: String = "android",
    val appVersion: String = ""
)

@Serializable
data class DevicesPayload(
    val devices: List<SyncDeviceInfo> = emptyList()
)

@Serializable
data class ClipboardSyncPayload(
    val kind: String = "text",
    val text: String? = null,
    val imageBase64: String? = null,
    val imageWidth: Int = 0,
    val imageHeight: Int = 0,
    val contentHash: String = ""
)

@Serializable
data class NotificationSyncPayload(
    val notificationId: String = UUID.randomUUID().toString().replace("-", ""),
    val appPackage: String = "",
    val appName: String = "",
    val appIconBase64: String? = null,
    val title: String = "",
    val body: String = "",
    val canReply: Boolean = false,
    val otpCode: String? = null,
    val accentHex: String? = null,
    val timestampUtc: String = Instant.now().toString()
)

@Serializable
data class NotificationReplyPayload(
    val notificationId: String = "",
    val replyText: String = ""
)

@Serializable
data class NotificationDismissPayload(
    val notificationId: String = ""
)

@Serializable
data class FileOfferPayload(
    val fileId: String = "",
    val fileName: String = "",
    val sizeBytes: Long = 0L,
    val mimeType: String = "application/octet-stream",
    val downloadPath: String = "",
    val sha256: String = ""
)

@Serializable
data class DeviceStatusPayload(
    val batteryPercent: Int? = null,
    val isCharging: Boolean? = null
)

@Serializable
data class OpenUrlPayload(
    val url: String = ""
)

@Serializable
data class ClipboardHistoryRequestPayload(
    val limit: Int = 15
)

@Serializable
data class ClipboardHistoryItemDto(
    val id: String = "",
    val kind: String = "text",
    val text: String? = null,
    val preview: String = "",
    val timestampUtc: String = "",
    val sourceDeviceName: String? = null
)

@Serializable
data class ClipboardHistoryPayload(
    val items: List<ClipboardHistoryItemDto> = emptyList()
)

@Serializable
data class PairingQrPayload(
    val serverUrl: String = "",
    val localServerUrl: String = "",
    val syncSecret: String = "",
    val version: String = ""
)
