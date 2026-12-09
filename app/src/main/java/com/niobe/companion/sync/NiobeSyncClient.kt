package com.niobe.companion.sync

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.util.Base64
import androidx.core.app.NotificationCompat
import com.niobe.companion.BuildConfig
import com.niobe.companion.R
import com.niobe.companion.data.SettingsStore
import com.niobe.companion.data.SyncSettings
import com.niobe.companion.protocol.ClipboardHistoryItemDto
import com.niobe.companion.protocol.ClipboardHistoryPayload
import com.niobe.companion.protocol.ClipboardHistoryRequestPayload
import com.niobe.companion.protocol.ClipboardSyncPayload
import com.niobe.companion.protocol.DeviceStatusPayload
import com.niobe.companion.protocol.DevicesPayload
import com.niobe.companion.protocol.FileOfferPayload
import com.niobe.companion.protocol.HelloPayload
import com.niobe.companion.protocol.NotificationDismissPayload
import com.niobe.companion.protocol.NotificationReplyPayload
import com.niobe.companion.protocol.NotificationSyncPayload
import com.niobe.companion.protocol.OpenUrlPayload
import com.niobe.companion.protocol.SyncCrypto
import com.niobe.companion.protocol.SyncDeviceInfo
import com.niobe.companion.protocol.SyncEnvelope
import com.niobe.companion.protocol.SyncJson
import com.niobe.companion.protocol.SyncMessageTypes
import com.niobe.companion.service.NiobeNotificationListener
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.serialization.encodeToString
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.BufferedSink
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileOutputStream
import java.net.ConnectException
import java.net.SocketTimeoutException
import java.net.URLEncoder
import java.net.UnknownHostException
import java.security.MessageDigest
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resume

data class SyncConnectionState(
    val connected: Boolean = false,
    val statusText: String = "Отключено",
    val activeUrl: String? = null,
    val lastError: String? = null,
    val onlineDevices: List<SyncDeviceInfo> = emptyList(),
    val transferProgress: Float? = null,
    val transferLabel: String? = null,
    val remoteClipboardHistory: List<ClipboardHistoryItemDto> = emptyList()
)

class NiobeSyncClient private constructor(context: Context) {
    private val appContext = context.applicationContext
    val settingsStore = SettingsStore(appContext)
    private val mainHandler = Handler(Looper.getMainLooper())
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    private val wsClient = OkHttpClient.Builder()
        .pingInterval(25, TimeUnit.SECONDS)
        .connectTimeout(8, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.SECONDS)
        .writeTimeout(30, TimeUnit.SECONDS)
        .build()

    private val fileHttp = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(10, TimeUnit.MINUTES)
        .writeTimeout(10, TimeUnit.MINUTES)
        .build()

    private val probeHttp = OkHttpClient.Builder()
        .connectTimeout(550, TimeUnit.MILLISECONDS)
        .readTimeout(550, TimeUnit.MILLISECONDS)
        .build()

    private val _state = MutableStateFlow(SyncConnectionState())
    val state: StateFlow<SyncConnectionState> = _state.asStateFlow()

    @Volatile
    private var currentSocket: WebSocket? = null
    private var connectJob: Job? = null
    @Volatile
    private var lastRemoteClipHash: String = ""
    @Volatile
    private var lastRemoteClipUntilMs: Long = 0L
    @Volatile
    private var lastSentClipHash: String = ""
    @Volatile
    private var lastLanDiscoveryMs: Long = 0L

    fun startOrReconnect() {
        connectJob?.cancel()
        closeActiveSocket()

        val cfg = settingsStore.current
        if (!cfg.syncEnabled) {
            updateState(connected = false, statusText = "Отключено", activeUrl = null, lastError = null, onlineDevices = emptyList())
            return
        }
        if (cfg.syncSecret.isBlank()) {
            updateState(connected = false, statusText = "Нажмите «Найти ПК» или отсканируйте QR", activeUrl = null, lastError = null, onlineDevices = emptyList())
            return
        }

        connectJob = scope.launch {
            runConnectLoop()
        }
    }

    fun stop() {
        connectJob?.cancel()
        connectJob = null
        closeActiveSocket()
        updateState(connected = false, statusText = "Отключено", activeUrl = null, lastError = null, onlineDevices = emptyList())
    }

    suspend fun testServerConnection(): String = withContext(Dispatchers.IO) {
        val cfg = settingsStore.current
        if (cfg.syncSecret.isBlank()) {
            return@withContext "Сначала выберите ПК через автопоиск или вставьте ключ SyncSecret"
        }

        val candidates = listOf(cfg.localServerUrl, cfg.serverUrl)
            .map { it.trim().trimEnd('/') }
            .filter { it.isNotBlank() }
            .distinct()

        val authKey = SyncCrypto.computeAuthKey(cfg.syncSecret)
        val diagHttp = OkHttpClient.Builder()
            .connectTimeout(2500, TimeUnit.MILLISECONDS)
            .readTimeout(2500, TimeUnit.MILLISECONDS)
            .build()

        val errors = mutableListOf<String>()
        for (base in candidates) {
            try {
                diagHttp.newCall(Request.Builder().url("$base/health").get().build()).execute().use { hResp ->
                    if (!hResp.isSuccessful) {
                        errors += "$base: /health HTTP ${hResp.code}"
                        return@use
                    }
                    val devReq = Request.Builder()
                        .url("$base/api/devices")
                        .header("X-Niobe-Key", authKey)
                        .get()
                        .build()
                    diagHttp.newCall(devReq).execute().use { dResp ->
                        return@withContext when {
                            dResp.isSuccessful -> "OK: сервер $base доступен, ключ верный"
                            dResp.code == 401 -> "Сервер $base доступен, но ключ SyncSecret неверный (HTTP 401)"
                            else -> "Сервер $base ответил HTTP ${dResp.code}"
                        }
                    }
                }
            } catch (ex: Throwable) {
                errors += "$base: ${describeError(base, ex)}"
            }
        }

        val discovered = LanDiscovery.discoverPcs(timeoutMs = 1100)
        for (pc in discovered) {
            if (LanPairingClient.probeAuth(pc.localUrl, cfg.syncSecret)) {
                settingsStore.update { it.copy(localServerUrl = pc.localUrl) }
                return@withContext "OK: найден новый IP ПК ${pc.localUrl}, ключ верный"
            }
        }

        errors.joinToString("\n").ifBlank { "ПК или сервер недоступен" }
    }

    private fun closeActiveSocket() {
        currentSocket?.let { ws ->
            try {
                ws.close(1000, "Stopped")
            } catch (_: Throwable) {
            }
        }
        currentSocket = null
    }

    private suspend fun runConnectLoop() {
        val backoffs = longArrayOf(1500L, 3000L, 5000L, 10000L)
        var attempt = 0

        while (scope.isActive) {
            val cfg = settingsStore.current
            if (!cfg.syncEnabled) break

            updateState(connected = false, statusText = "Поиск ПК / сервера...", activeUrl = null, lastError = _state.value.lastError, onlineDevices = emptyList())
            val activeBase = resolveBestBaseUrl(cfg)
            if (activeBase.isBlank()) {
                updateState(connected = false, statusText = "ПК не найден, повтор через 5с...", activeUrl = null, lastError = null, onlineDevices = emptyList())
                delay(5000L)
                continue
            }

            updateState(connected = false, statusText = "Подключение к $activeBase...", activeUrl = activeBase, lastError = _state.value.lastError, onlineDevices = emptyList())
            val disconnectedNormally = runSingleSession(cfg, activeBase)

            closeActiveSocket()
            if (!scope.isActive || !settingsStore.current.syncEnabled) break

            val delayMs = backoffs[minOf(attempt, backoffs.lastIndex)]
            attempt = if (disconnectedNormally) 0 else attempt + 1
            updateState(
                connected = false,
                statusText = "Переподключение через ${delayMs / 1000}с...",
                activeUrl = activeBase,
                lastError = _state.value.lastError,
                onlineDevices = emptyList()
            )
            delay(delayMs)
        }
    }

    private suspend fun runSingleSession(cfg: SyncSettings, baseUrl: String): Boolean = suspendCancellableCoroutine { cont ->
        var resumed = false
        fun finish(clean: Boolean) {
            if (!resumed && cont.isActive) {
                resumed = true
                cont.resume(clean)
            }
        }

        val authKey = SyncCrypto.computeAuthKey(cfg.syncSecret)
        val wsUrl = buildWsUrl(baseUrl, authKey)
        val req = Request.Builder().url(wsUrl).build()

        val ws = wsClient.newWebSocket(req, object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                currentSocket = webSocket
                val hello = HelloPayload(
                    deviceId = cfg.deviceId,
                    deviceName = cfg.deviceName,
                    platform = "android",
                    appVersion = BuildConfig.VERSION_NAME
                )
                val env = SyncEnvelope(
                    type = SyncMessageTypes.HELLO,
                    fromDeviceId = cfg.deviceId,
                    fromDeviceName = cfg.deviceName,
                    encrypted = false,
                    payload = SyncJson.json.encodeToString(hello)
                )
                webSocket.send(SyncJson.json.encodeToString(env))
                updateState(connected = true, statusText = "Подключено", activeUrl = baseUrl, lastError = null)
                syncClipboardIfChanged(appContext)
                requestClipboardHistory(15)
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                handleIncomingMessage(text, settingsStore.current)
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                finish(true)
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                val errText = when (response?.code) {
                    401 -> "Неверный ключ SyncSecret (HTTP 401)"
                    else -> describeError(baseUrl, t)
                }
                updateState(
                    connected = false,
                    statusText = "Нет подключения",
                    activeUrl = baseUrl,
                    lastError = errText,
                    onlineDevices = emptyList()
                )
                finish(false)
            }
        })
        currentSocket = ws
        cont.invokeOnCancellation {
            try {
                ws.cancel()
            } catch (_: Throwable) {
            }
        }
    }

    private fun describeError(baseUrl: String, t: Throwable): String = when (t) {
        is UnknownHostException -> "Не найден адрес $baseUrl"
        is ConnectException, is SocketTimeoutException -> "Нет доступа к $baseUrl (проверьте Wi-Fi и порт 7890 на ноутбуке)"
        else -> (t.message ?: t.javaClass.simpleName).take(90)
    }

    private suspend fun resolveBestBaseUrl(cfg: SyncSettings): String {
        val local = cfg.localServerUrl
        if (local.isNotBlank()) {
            try {
                val req = Request.Builder().url("$local/health").get().build()
                probeHttp.newCall(req).execute().use { resp ->
                    if (resp.isSuccessful) return local
                }
            } catch (_: Throwable) {
            }
        }

        val now = System.currentTimeMillis()
        if (cfg.syncSecret.isNotBlank() && now - lastLanDiscoveryMs >= 10_000L) {
            lastLanDiscoveryMs = now
            val discovered = LanDiscovery.discoverPcs(timeoutMs = 900)
            for (pc in discovered) {
                if (LanPairingClient.probeAuth(pc.localUrl, cfg.syncSecret)) {
                    settingsStore.update { it.copy(localServerUrl = pc.localUrl) }
                    return pc.localUrl
                }
            }
        }

        return cfg.serverUrl.ifBlank { local }
    }

    private fun handleIncomingMessage(rawJson: String, cfg: SyncSettings) {
        val env = try {
            SyncJson.json.decodeFromString<SyncEnvelope>(rawJson)
        } catch (_: Throwable) {
            return
        }

        val payloadJson = if (env.encrypted) {
            SyncCrypto.tryDecryptString(env.payload, cfg.syncSecret) ?: return
        } else {
            env.payload
        }

        when (env.type) {
            SyncMessageTypes.DEVICES -> {
                try {
                    val list = SyncJson.json.decodeFromString<DevicesPayload>(payloadJson).devices
                    _state.value = _state.value.copy(onlineDevices = list)
                } catch (_: Throwable) {
                }
            }

            SyncMessageTypes.CLIPBOARD -> {
                if (!cfg.syncEnabled || !cfg.syncClipboard) return
                try {
                    val clip = SyncJson.json.decodeFromString<ClipboardSyncPayload>(payloadJson)
                    applyRemoteClipboard(clip, env.fromDeviceName.ifBlank { "ПК" })
                } catch (_: Throwable) {
                }
            }

            SyncMessageTypes.NOTIFICATION_REPLY -> {
                try {
                    val reply = SyncJson.json.decodeFromString<NotificationReplyPayload>(payloadJson)
                    NiobeNotificationListener.sendInlineReply(reply.notificationId, reply.replyText)
                } catch (_: Throwable) {
                }
            }

            SyncMessageTypes.NOTIFICATION_DISMISS -> {
                try {
                    val dismiss = SyncJson.json.decodeFromString<NotificationDismissPayload>(payloadJson)
                    NiobeNotificationListener.dismissRemoteNotification(dismiss.notificationId)
                } catch (_: Throwable) {
                }
            }

            SyncMessageTypes.FILE_OFFER -> {
                if (!cfg.syncEnabled || !cfg.syncFiles) return
                try {
                    val offer = SyncJson.json.decodeFromString<FileOfferPayload>(payloadJson)
                    if (offer.fileId.isNotBlank()) {
                        scope.launch {
                            downloadOfferToDownloads(offer, env.fromDeviceName.ifBlank { "ПК" })
                        }
                    }
                } catch (_: Throwable) {
                }
            }

            SyncMessageTypes.OPEN_URL -> {
                try {
                    val open = SyncJson.json.decodeFromString<OpenUrlPayload>(payloadJson)
                    val fromName = env.fromDeviceName.ifBlank { "ПК" }
                    if (open.url.startsWith("http://", true) || open.url.startsWith("https://", true)) {
                        showOpenUrlNotification(open.url, fromName)
                        mainHandler.post {
                            try {
                                val intent = Intent(Intent.ACTION_VIEW, Uri.parse(open.url)).apply {
                                    addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                }
                                appContext.startActivity(intent)
                            } catch (_: Throwable) {
                            }
                        }
                    }
                } catch (_: Throwable) {
                }
            }

            SyncMessageTypes.CLIPBOARD_HISTORY -> {
                try {
                    val hist = SyncJson.json.decodeFromString<ClipboardHistoryPayload>(payloadJson)
                    _state.value = _state.value.copy(remoteClipboardHistory = hist.items)
                } catch (_: Throwable) {
                }
            }
        }
    }

    private fun applyRemoteClipboard(payload: ClipboardSyncPayload, fromName: String) {
        if (payload.kind.equals("image", ignoreCase = true) && !payload.imageBase64.isNullOrBlank()) {
            try {
                val bytes = android.util.Base64.decode(payload.imageBase64, android.util.Base64.DEFAULT)
                val hash = payload.contentHash.ifBlank { SyncCrypto.sha256Hex(bytes) }
                lastRemoteClipHash = hash
                lastRemoteClipUntilMs = System.currentTimeMillis() + 3000L

                val name = "Niobe_${System.currentTimeMillis()}.png"
                val savedUri = saveBytesToDownloads(bytes, name, "image/png")
                if (savedUri != null) {
                    showDownloadNotification("Картинка из буфера $fromName", name, savedUri, "image/png")
                }
            } catch (_: Throwable) {
            }
            return
        }

        val text = payload.text ?: return
        if (text.isBlank()) return

        val hash = payload.contentHash.ifBlank { SyncCrypto.sha256Hex(text) }
        lastRemoteClipHash = hash
        lastRemoteClipUntilMs = System.currentTimeMillis() + 3000L

        mainHandler.post {
            try {
                val cm = appContext.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
                cm?.setPrimaryClip(ClipData.newPlainText("Niobe ($fromName)", text))
            } catch (_: Throwable) {
            }
        }
    }

    fun sendNotification(payload: NotificationSyncPayload) {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || !cfg.syncNotifications || currentSocket == null) return
        sendEncrypted(SyncMessageTypes.NOTIFICATION, SyncJson.json.encodeToString(payload), null)
    }

    fun sendNotificationDismiss(notificationId: String) {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || !cfg.syncNotifications || currentSocket == null) return
        val payload = NotificationDismissPayload(notificationId = notificationId)
        sendEncrypted(SyncMessageTypes.NOTIFICATION_DISMISS, SyncJson.json.encodeToString(payload), null)
    }

    fun sendDeviceStatus(batteryPercent: Int?, isCharging: Boolean?) {
        val cfg = settingsStore.current
        val ws = currentSocket ?: return
        if (!cfg.syncEnabled) return

        val payload = DeviceStatusPayload(batteryPercent = batteryPercent, isCharging = isCharging)
        val env = SyncEnvelope(
            type = SyncMessageTypes.DEVICE_STATUS,
            fromDeviceId = cfg.deviceId,
            fromDeviceName = cfg.deviceName,
            encrypted = false,
            payload = SyncJson.json.encodeToString(payload)
        )
        ws.send(SyncJson.json.encodeToString(env))
    }

    fun sendClipboardText(text: String, force: Boolean = false): Boolean {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || !cfg.syncClipboard || currentSocket == null || text.isBlank()) return false
        if (text.toByteArray(Charsets.UTF_8).size > 100 * 1024) return false

        val hash = SyncCrypto.sha256Hex(text)
        if (System.currentTimeMillis() <= lastRemoteClipUntilMs && hash.equals(lastRemoteClipHash, true)) {
            return true
        }
        if (!force && hash.equals(lastSentClipHash, true)) {
            return false
        }

        val payload = ClipboardSyncPayload(kind = "text", text = text, contentHash = hash)
        val ok = sendEncrypted(SyncMessageTypes.CLIPBOARD, SyncJson.json.encodeToString(payload), null)
        if (ok) {
            lastSentClipHash = hash
        }
        return ok
    }

    fun sendClipboardImageUri(context: Context, uri: Uri, force: Boolean = false): Boolean {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || !cfg.syncClipboard || currentSocket == null) return false

        return try {
            val stream = context.contentResolver.openInputStream(uri) ?: return false
            val rawBytes = stream.use { input ->
                val out = ByteArrayOutputStream()
                val buf = ByteArray(32 * 1024)
                var total = 0
                while (true) {
                    val read = input.read(buf)
                    if (read <= 0) break
                    total += read
                    if (total > 12 * 1024 * 1024) return false
                    out.write(buf, 0, read)
                }
                out.toByteArray()
            }

            val bmp = BitmapFactory.decodeByteArray(rawBytes, 0, rawBytes.size) ?: return false
            val width = bmp.width
            val height = bmp.height
            val finalBytes = if (rawBytes.size > 5_500_000) {
                val compressed = ByteArrayOutputStream()
                bmp.compress(Bitmap.CompressFormat.JPEG, 88, compressed)
                compressed.toByteArray()
            } else {
                rawBytes
            }
            bmp.recycle()

            if (finalBytes.isEmpty() || finalBytes.size > 5_500_000) return false

            val hash = SyncCrypto.sha256Hex(finalBytes)
            if (System.currentTimeMillis() <= lastRemoteClipUntilMs && hash.equals(lastRemoteClipHash, true)) {
                return true
            }
            if (!force && hash.equals(lastSentClipHash, true)) {
                return false
            }

            val payload = ClipboardSyncPayload(
                kind = "image",
                imageBase64 = Base64.encodeToString(finalBytes, Base64.NO_WRAP),
                imageWidth = width,
                imageHeight = height,
                contentHash = hash
            )
            val ok = sendEncrypted(SyncMessageTypes.CLIPBOARD, SyncJson.json.encodeToString(payload), null)
            if (ok) {
                lastSentClipHash = hash
            }
            ok
        } catch (_: Throwable) {
            false
        }
    }

    fun syncClipboardIfChanged(context: Context): Boolean {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || !cfg.syncClipboard || currentSocket == null) return false

        return try {
            val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager ?: return false
            val clip = cm.primaryClip ?: return false
            if (clip.itemCount <= 0) return false

            val item = clip.getItemAt(0)
            val uri = item.uri
            val isImage = uri != null && (
                clip.description.hasMimeType("image/*") ||
                    context.contentResolver.getType(uri)?.startsWith("image/", ignoreCase = true) == true
                )
            if (isImage && uri != null) {
                scope.launch {
                    sendClipboardImageUri(context.applicationContext, uri, force = false)
                }
                return true
            }

            val text = item.coerceToText(context)?.toString().orEmpty()
            if (text.isBlank()) return false
            sendClipboardText(text, force = false)
        } catch (_: Throwable) {
            false
        }
    }

    fun sendCurrentClipboard(context: Context): String {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || currentSocket == null) return "Нет подключения к серверу"

        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
            ?: return "Буфер недоступен"
        val clip = cm.primaryClip ?: return "Буфер обмена пуст"
        if (clip.itemCount <= 0) return "Буфер обмена пуст"

        val item = clip.getItemAt(0)
        val uri = item.uri
        val isImage = uri != null && (
            clip.description.hasMimeType("image/*") ||
                context.contentResolver.getType(uri)?.startsWith("image/", ignoreCase = true) == true
            )
        if (isImage && uri != null) {
            scope.launch {
                sendClipboardImageUri(context.applicationContext, uri, force = true)
            }
            return "Картинка из буфера отправляется на ПК"
        }

        val text = item.coerceToText(context)?.toString().orEmpty()
        if (text.isBlank()) return "В буфере нет текста"

        return if (sendClipboardText(text, force = true)) {
            "Буфер отправлен (${text.length} симв.)"
        } else {
            "Нет подключения к серверу"
        }
    }

    fun requestClipboardHistory(limit: Int = 15): Boolean {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || currentSocket == null) return false
        val payload = ClipboardHistoryRequestPayload(limit = limit.coerceIn(1, 20))
        return sendEncrypted(SyncMessageTypes.CLIPBOARD_HISTORY_REQUEST, SyncJson.json.encodeToString(payload), null)
    }

    fun copyFromRemoteHistory(item: ClipboardHistoryItemDto): Boolean {
        val text = item.text ?: return false
        if (text.isBlank()) return false

        val hash = SyncCrypto.sha256Hex(text)
        lastRemoteClipHash = hash
        lastRemoteClipUntilMs = System.currentTimeMillis() + 3000L
        lastSentClipHash = hash

        return try {
            val cm = appContext.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager ?: return false
            cm.setPrimaryClip(ClipData.newPlainText("Niobe (${item.sourceDeviceName ?: "ПК"})", text))
            true
        } catch (_: Throwable) {
            false
        }
    }

    fun sendOpenUrl(rawText: String, targetDeviceId: String? = null): Boolean {
        val cfg = settingsStore.current
        if (!cfg.syncEnabled || currentSocket == null) return false
        val url = extractHttpUrl(rawText) ?: return false
        val payload = OpenUrlPayload(url = url)
        return sendEncrypted(SyncMessageTypes.OPEN_URL, SyncJson.json.encodeToString(payload), targetDeviceId)
    }

    fun sendCurrentClipboardUrl(context: Context): String {
        if (!settingsStore.current.syncEnabled || currentSocket == null) {
            return "Нет подключения к серверу"
        }
        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
            ?: return "Буфер недоступен"
        val clip = cm.primaryClip ?: return "В буфере нет ссылки"
        if (clip.itemCount <= 0) return "В буфере нет ссылки"
        val text = clip.getItemAt(0).coerceToText(context)?.toString().orEmpty()
        val url = extractHttpUrl(text) ?: return "В буфере не найдена ссылка (http/https)"
        return if (sendOpenUrl(url)) {
            "Ссылка открывается на ПК"
        } else {
            "Нет подключения к серверу"
        }
    }

    private fun showOpenUrlNotification(url: String, fromName: String) {
        val nm = appContext.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
        val chId = "niobe_links_channel"
        val channel = NotificationChannel(chId, "Ссылки с ПК Niobe", NotificationManager.IMPORTANCE_HIGH)
        nm.createNotificationChannel(channel)

        val openIntent = Intent(Intent.ACTION_VIEW, Uri.parse(url)).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        val pi = PendingIntent.getActivity(
            appContext,
            url.hashCode(),
            openIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        val notif = NotificationCompat.Builder(appContext, chId)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("Ссылка с $fromName")
            .setContentText(url)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(pi)
            .build()

        try {
            nm.notify(url.hashCode(), notif)
        } catch (_: SecurityException) {
        }
    }

    suspend fun sendFileUri(uri: Uri, targetDeviceId: String? = null): Boolean {
        val cfg = settingsStore.current
        val baseUrl = _state.value.activeUrl ?: cfg.localServerUrl.ifBlank { cfg.serverUrl }
        if (!cfg.syncEnabled || baseUrl.isBlank() || cfg.syncSecret.isBlank()) return false

        val (fileName, fileSize) = queryUriMeta(uri)
        val mimeType = appContext.contentResolver.getType(uri) ?: "application/octet-stream"
        val authKey = SyncCrypto.computeAuthKey(cfg.syncSecret)

        updateTransfer(0f, "Отправка: $fileName")
        return try {
            val body = object : RequestBody() {
                override fun contentType() = "application/octet-stream".toMediaType()
                override fun isOneShot() = true
                override fun contentLength() = if (fileSize > 0L) fileSize else -1L

                override fun writeTo(sink: BufferedSink) {
                    val input = appContext.contentResolver.openInputStream(uri)
                        ?: throw IllegalStateException("Cannot open URI")
                    input.use { stream ->
                        val buf = ByteArray(64 * 1024)
                        var sent = 0L
                        while (true) {
                            val read = stream.read(buf)
                            if (read <= 0) break
                            sink.write(buf, 0, read)
                            sent += read
                            if (fileSize > 0L) {
                                updateTransfer((sent.toFloat() / fileSize).coerceIn(0f, 1f), "Отправка: $fileName")
                            }
                        }
                    }
                }
            }

            val encodedName = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20")
            val req = Request.Builder()
                .url("$baseUrl/files/upload")
                .header("X-Niobe-Key", authKey)
                .header("X-File-Name", encodedName)
                .header("X-Mime-Type", mimeType)
                .post(body)
                .build()

            val offer = fileHttp.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@use null
                val jsonStr = resp.body?.string() ?: return@use null
                SyncJson.json.decodeFromString<FileOfferPayload>(jsonStr)
            } ?: return false

            sendEncrypted(SyncMessageTypes.FILE_OFFER, SyncJson.json.encodeToString(offer), targetDeviceId)
        } catch (_: Throwable) {
            false
        } finally {
            updateTransfer(null, null)
        }
    }

    private fun downloadOfferToDownloads(offer: FileOfferPayload, fromName: String) {
        val cfg = settingsStore.current
        val baseUrl = _state.value.activeUrl ?: cfg.localServerUrl.ifBlank { cfg.serverUrl }
        if (baseUrl.isBlank() || cfg.syncSecret.isBlank()) return

        val authKey = SyncCrypto.computeAuthKey(cfg.syncSecret)
        val path = offer.downloadPath.ifBlank { "/files/${offer.fileId}" }
        val fullUrl = if (path.startsWith("http", true)) path else baseUrl + (if (path.startsWith("/")) path else "/$path")
        val safeName = File(offer.fileName.ifBlank { "file_${offer.fileId}.bin" }).name

        updateTransfer(0f, "Загрузка: $safeName")
        try {
            val req = Request.Builder()
                .url(fullUrl)
                .header("X-Niobe-Key", authKey)
                .get()
                .build()

            fileHttp.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return
                val respBody = resp.body ?: return
                val total = respBody.contentLength().takeIf { it > 0 } ?: offer.sizeBytes
                val sha = MessageDigest.getInstance("SHA-256")
                val tmpFile = File(appContext.cacheDir, "dl_${offer.fileId}.part")

                FileOutputStream(tmpFile).use { fos ->
                    respBody.byteStream().use { input ->
                        val buf = ByteArray(64 * 1024)
                        var readTotal = 0L
                        while (true) {
                            val read = input.read(buf)
                            if (read <= 0) break
                            sha.update(buf, 0, read)
                            fos.write(buf, 0, read)
                            readTotal += read
                            if (total > 0) {
                                updateTransfer((readTotal.toFloat() / total).coerceIn(0f, 1f), "Загрузка: $safeName")
                            }
                        }
                    }
                }

                val actualSha = sha.digest().joinToString("") { "%02x".format(it) }
                if (offer.sha256.isNotBlank() && !offer.sha256.equals(actualSha, ignoreCase = true)) {
                    tmpFile.delete()
                    return
                }

                val savedUri = moveTempFileToDownloads(tmpFile, safeName, offer.mimeType)
                if (savedUri != null) {
                    showDownloadNotification("Файл от $fromName", safeName, savedUri, offer.mimeType)
                }
            }
        } catch (_: Throwable) {
        } finally {
            updateTransfer(null, null)
        }
    }

    private fun moveTempFileToDownloads(tmpFile: File, fileName: String, mimeType: String): Uri? {
        return try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val values = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, fileName)
                    put(MediaStore.Downloads.MIME_TYPE, mimeType.ifBlank { "application/octet-stream" })
                    put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/Niobe")
                    put(MediaStore.Downloads.IS_PENDING, 1)
                }
                val resolver = appContext.contentResolver
                val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                    ?: return null
                resolver.openOutputStream(uri)?.use { out ->
                    tmpFile.inputStream().use { it.copyTo(out) }
                }
                values.clear()
                values.put(MediaStore.Downloads.IS_PENDING, 0)
                resolver.update(uri, values, null, null)
                tmpFile.delete()
                uri
            } else {
                @Suppress("DEPRECATION")
                val dlDir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "Niobe")
                dlDir.mkdirs()
                val dst = File(dlDir, fileName)
                tmpFile.copyTo(dst, overwrite = true)
                tmpFile.delete()
                Uri.fromFile(dst)
            }
        } catch (_: Throwable) {
            tmpFile.delete()
            null
        }
    }

    private fun saveBytesToDownloads(bytes: ByteArray, fileName: String, mimeType: String): Uri? {
        val tmp = File(appContext.cacheDir, "tmp_${System.currentTimeMillis()}")
        return try {
            tmp.writeBytes(bytes)
            moveTempFileToDownloads(tmp, fileName, mimeType)
        } catch (_: Throwable) {
            tmp.delete()
            null
        }
    }

    private fun showDownloadNotification(title: String, body: String, fileUri: Uri, mimeType: String) {
        val nm = appContext.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
        val chId = "niobe_downloads_channel"
        val channel = NotificationChannel(chId, "Файлы Niobe", NotificationManager.IMPORTANCE_DEFAULT)
        nm.createNotificationChannel(channel)

        val openIntent = Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(fileUri, mimeType.ifBlank { "*/*" })
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        val pi = PendingIntent.getActivity(
            appContext,
            fileUri.hashCode(),
            openIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        val notif = NotificationCompat.Builder(appContext, chId)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(body)
            .setAutoCancel(true)
            .setContentIntent(pi)
            .build()

        try {
            nm.notify(fileUri.hashCode(), notif)
        } catch (_: SecurityException) {
        }
    }

    private fun queryUriMeta(uri: Uri): Pair<String, Long> {
        var name = "file_${System.currentTimeMillis()}"
        var size = -1L
        try {
            appContext.contentResolver.query(uri, null, null, null, null)?.use { cursor ->
                if (cursor.moveToFirst()) {
                    val nameIdx = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    if (nameIdx >= 0) {
                        cursor.getString(nameIdx)?.takeIf { it.isNotBlank() }?.let { name = it }
                    }
                    val sizeIdx = cursor.getColumnIndex(OpenableColumns.SIZE)
                    if (sizeIdx >= 0 && !cursor.isNull(sizeIdx)) {
                        size = cursor.getLong(sizeIdx)
                    }
                }
            }
        } catch (_: Throwable) {
        }
        return name to size
    }

    private fun sendEncrypted(type: String, plainJson: String, targetDeviceId: String?): Boolean {
        val ws = currentSocket ?: return false
        val cfg = settingsStore.current
        if (cfg.syncSecret.isBlank()) return false

        val encrypted = SyncCrypto.encryptString(plainJson, cfg.syncSecret)
        val env = SyncEnvelope(
            type = type,
            fromDeviceId = cfg.deviceId,
            fromDeviceName = cfg.deviceName,
            targetDeviceId = targetDeviceId,
            encrypted = true,
            payload = encrypted
        )
        return ws.send(SyncJson.json.encodeToString(env))
    }

    private fun buildWsUrl(httpBaseUrl: String, authKey: String): String {
        val wsBase = when {
            httpBaseUrl.startsWith("https://", true) -> "wss://" + httpBaseUrl.substring(8)
            httpBaseUrl.startsWith("http://", true) -> "ws://" + httpBaseUrl.substring(7)
            else -> "ws://$httpBaseUrl"
        }
        return "${wsBase.trimEnd('/')}/ws?key=${URLEncoder.encode(authKey, "UTF-8")}"
    }

    private fun updateState(
        connected: Boolean = _state.value.connected,
        statusText: String = _state.value.statusText,
        activeUrl: String? = _state.value.activeUrl,
        lastError: String? = _state.value.lastError,
        onlineDevices: List<SyncDeviceInfo> = _state.value.onlineDevices
    ) {
        _state.value = _state.value.copy(
            connected = connected,
            statusText = statusText,
            activeUrl = activeUrl,
            lastError = lastError,
            onlineDevices = onlineDevices
        )
    }

    private fun updateTransfer(progress: Float?, label: String?) {
        _state.value = _state.value.copy(transferProgress = progress, transferLabel = label)
    }

    companion object {
        private val urlRegex = Regex("""https?://[^\s<>"'\]\)]+""", RegexOption.IGNORE_CASE)

        fun extractHttpUrl(raw: String?): String? {
            if (raw.isNullOrBlank()) return null
            val m = urlRegex.find(raw.trim()) ?: return null
            return m.value.trimEnd('.', ',', ';', '!', '?')
        }

        @Volatile
        private var instance: NiobeSyncClient? = null

        fun getInstance(context: Context): NiobeSyncClient =
            instance ?: synchronized(this) {
                instance ?: NiobeSyncClient(context).also { instance = it }
            }
    }
}
