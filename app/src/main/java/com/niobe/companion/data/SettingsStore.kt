package com.niobe.companion.data

import android.content.Context
import android.os.Build
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.UUID

data class SyncSettings(
    val syncEnabled: Boolean = false,
    val deviceId: String = "",
    val deviceName: String = Build.MODEL ?: "Android",
    val serverUrl: String = "",
    val localServerUrl: String = "",
    val syncSecret: String = "",
    val syncNotifications: Boolean = true,
    val syncClipboard: Boolean = true,
    val syncFiles: Boolean = true,
    val syncScreenshots: Boolean = false
)

class SettingsStore(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences("niobe_sync_prefs", Context.MODE_PRIVATE)
    private val _state = MutableStateFlow(load())
    val state: StateFlow<SyncSettings> = _state.asStateFlow()

    val current: SyncSettings get() = _state.value

    private fun load(): SyncSettings {
        var devId = prefs.getString("device_id", "") ?: ""
        if (devId.isBlank()) {
            devId = UUID.randomUUID().toString().replace("-", "")
            prefs.edit().putString("device_id", devId).apply()
        }
        val modelFallback = (Build.MODEL ?: "Android").ifBlank { "Android" }
        val devName = (prefs.getString("device_name", "") ?: "").ifBlank { modelFallback }

        return SyncSettings(
            syncEnabled = prefs.getBoolean("sync_enabled", false),
            deviceId = devId,
            deviceName = devName,
            serverUrl = prefs.getString("server_url", "") ?: "",
            localServerUrl = prefs.getString("local_server_url", "") ?: "",
            syncSecret = prefs.getString("sync_secret", "") ?: "",
            syncNotifications = prefs.getBoolean("sync_notifications", true),
            syncClipboard = prefs.getBoolean("sync_clipboard", true),
            syncFiles = prefs.getBoolean("sync_files", true),
            syncScreenshots = prefs.getBoolean("sync_screenshots", false)
        )
    }

    fun update(transform: (SyncSettings) -> SyncSettings): SyncSettings {
        val next = transform(_state.value).let { s ->
            s.copy(
                deviceName = s.deviceName.trim().ifBlank { Build.MODEL ?: "Android" },
                serverUrl = normalizeUrl(s.serverUrl),
                localServerUrl = normalizeUrl(s.localServerUrl),
                syncSecret = s.syncSecret.trim()
            )
        }
        prefs.edit()
            .putBoolean("sync_enabled", next.syncEnabled)
            .putString("device_id", next.deviceId)
            .putString("device_name", next.deviceName)
            .putString("server_url", next.serverUrl)
            .putString("local_server_url", next.localServerUrl)
            .putString("sync_secret", next.syncSecret)
            .putBoolean("sync_notifications", next.syncNotifications)
            .putBoolean("sync_clipboard", next.syncClipboard)
            .putBoolean("sync_files", next.syncFiles)
            .putBoolean("sync_screenshots", next.syncScreenshots)
            .apply()
        _state.value = next
        return next
    }

    companion object {
        fun normalizeUrl(raw: String): String {
            val trimmed = raw.trim().trimEnd('/')
            if (trimmed.isEmpty()) return ""
            return if (trimmed.startsWith("http://", ignoreCase = true) ||
                trimmed.startsWith("https://", ignoreCase = true)
            ) {
                trimmed
            } else {
                "http://$trimmed"
            }
        }
    }
}
