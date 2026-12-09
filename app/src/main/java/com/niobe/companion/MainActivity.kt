package com.niobe.companion

import android.Manifest
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Computer
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.ContentPasteGo
import androidx.compose.material.icons.rounded.Image
import androidx.compose.material.icons.rounded.Link
import androidx.compose.material.icons.rounded.Notifications
import androidx.compose.material.icons.rounded.OpenInNew
import androidx.compose.material.icons.rounded.PhoneAndroid
import androidx.compose.material.icons.rounded.QrCodeScanner
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Sync
import androidx.compose.material.icons.rounded.UploadFile
import androidx.compose.material.icons.rounded.Warning
import androidx.compose.material.icons.rounded.Wifi
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import com.niobe.companion.protocol.ClipboardHistoryItemDto
import com.niobe.companion.protocol.PairingQrPayload
import com.niobe.companion.protocol.SyncJson
import com.niobe.companion.service.NiobeForegroundService
import com.niobe.companion.service.ScreenshotWatcher
import com.niobe.companion.sync.DiscoveredPc
import com.niobe.companion.sync.LanDiscovery
import com.niobe.companion.sync.LanPairingClient
import com.niobe.companion.sync.NiobeSyncClient
import com.niobe.companion.sync.PairingResult
import com.niobe.companion.update.AppUpdater
import com.niobe.companion.update.UpdateInfo
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val syncClient = NiobeSyncClient.getInstance(applicationContext)
        if (syncClient.settingsStore.current.syncEnabled) {
            syncClient.startOrReconnect()
            try {
                NiobeForegroundService.start(this)
            } catch (_: Throwable) {
            }
        }

        val scheme = darkColorScheme(
            primary = Color(0xFF8EA2FF),
            background = Color(0xFF0A0A0E),
            surface = Color(0xFF14141A),
            onPrimary = Color(0xFF090A10),
            onBackground = Color(0xFFF2F2F7),
            onSurface = Color(0xFFF2F2F7)
        )

        setContent {
            MaterialTheme(colorScheme = scheme) {
                NiobeCompanionScreen(syncClient)
            }
        }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            NiobeSyncClient.getInstance(applicationContext).syncClipboardIfChanged(this)
        }
    }
}

@Composable
private fun NiobeCompanionScreen(client: NiobeSyncClient) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val scope = rememberCoroutineScope()

    val settings by client.settingsStore.state.collectAsState()
    val syncState by client.state.collectAsState()

    var nameInput by remember(settings.deviceName) { mutableStateOf(settings.deviceName) }
    var serverInput by remember(settings.serverUrl) { mutableStateOf(settings.serverUrl) }
    var localServerInput by remember(settings.localServerUrl) { mutableStateOf(settings.localServerUrl) }
    var secretInput by remember(settings.syncSecret) { mutableStateOf(settings.syncSecret) }
    var diagMessage by remember { mutableStateOf<String?>(null) }
    var availableUpdate by remember { mutableStateOf<UpdateInfo?>(null) }
    var updateStatusText by remember { mutableStateOf<String?>(null) }
    var isUpdating by remember { mutableStateOf(false) }
    var updateProgress by remember { mutableFloatStateOf(0f) }
    var discoveredPcs by remember { mutableStateOf<List<DiscoveredPc>>(emptyList()) }
    var isScanningLan by remember { mutableStateOf(false) }
    var pairingPc by remember { mutableStateOf<DiscoveredPc?>(null) }
    var pairingCode by remember { mutableStateOf<String?>(null) }
    var pairingStatusText by remember { mutableStateOf<String?>(null) }
    var pairingJob by remember { mutableStateOf<Job?>(null) }
    var showAllHistory by remember { mutableStateOf(false) }
    var permTick by remember { mutableIntStateOf(0) }

    DisposableEffect(Unit) {
        onDispose {
            pairingJob?.cancel()
        }
    }

    LaunchedEffect(Unit) {
        val outcome = AppUpdater.checkForUpdate()
        if (outcome.updateAvailable && outcome.info != null) {
            availableUpdate = outcome.info
        }
    }

    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                permTick++
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    val notifAccessGranted = remember(permTick) {
        NotificationManagerCompat.getEnabledListenerPackages(context).contains(context.packageName)
    }
    val postNotifGranted = remember(permTick) {
        Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED
    }
    val batteryIgnored = remember(permTick) {
        val pm = context.getSystemService(Context.POWER_SERVICE) as? PowerManager
        pm?.isIgnoringBatteryOptimizations(context.packageName) ?: true
    }

    val qrLauncher = rememberLauncherForActivityResult(ScanContract()) { result ->
        val raw = result.contents ?: return@rememberLauncherForActivityResult
        try {
            val payload = SyncJson.json.decodeFromString<PairingQrPayload>(raw)
            serverInput = payload.serverUrl
            localServerInput = payload.localServerUrl
            secretInput = payload.syncSecret
            client.settingsStore.update {
                it.copy(
                    syncEnabled = true,
                    deviceName = nameInput.ifBlank { it.deviceName },
                    serverUrl = payload.serverUrl,
                    localServerUrl = payload.localServerUrl,
                    syncSecret = payload.syncSecret
                )
            }
            client.startOrReconnect()
            try {
                NiobeForegroundService.start(context)
            } catch (_: Throwable) {
            }
            Toast.makeText(context, "Конфиг синхронизации применён", Toast.LENGTH_SHORT).show()
        } catch (_: Throwable) {
            Toast.makeText(context, "Неверный QR-код Niobe", Toast.LENGTH_SHORT).show()
        }
    }

    val cameraPermLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) {
            qrLauncher.launch(buildScanOptions())
        } else {
            Toast.makeText(context, "Нужно разрешение на камеру для QR", Toast.LENGTH_SHORT).show()
        }
    }

    val postNotifLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        permTick++
    }

    val mediaPermLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        permTick++
        if (!granted) {
            client.settingsStore.update { it.copy(syncScreenshots = false) }
            Toast.makeText(context, "Нужно разрешение на фото для автоотправки скриншотов", Toast.LENGTH_SHORT).show()
        } else {
            Toast.makeText(context, "Автоотправка скриншотов включена", Toast.LENGTH_SHORT).show()
        }
    }

    val filePickerLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        if (uris.isEmpty()) return@rememberLauncherForActivityResult
        scope.launch(Dispatchers.IO) {
            var ok = 0
            for (uri in uris) {
                if (client.sendFileUri(uri)) ok++
            }
            withContext(Dispatchers.Main) {
                Toast.makeText(
                    context,
                    if (ok > 0) "Отправлено файлов в DropTray: $ok" else "Не удалось отправить файлы",
                    Toast.LENGTH_SHORT
                ).show()
            }
        }
    }

    val remoteDevices = syncState.onlineDevices.filter { it.online && it.deviceId != settings.deviceId }

    Scaffold(containerColor = Color(0xFF0A0A0E)) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 16.dp, vertical = 14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            availableUpdate?.let { upd ->
                ObsidianCard {
                    Text(
                        text = "Доступно обновление v${upd.version}",
                        color = Color(0xFF7EE098),
                        fontSize = 14.sp,
                        fontWeight = FontWeight.Bold
                    )
                    if (upd.releaseNotes.isNotBlank()) {
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = upd.releaseNotes,
                            color = Color(0xFFC0C0D2),
                            fontSize = 11.5.sp,
                            maxLines = 4,
                            overflow = TextOverflow.Ellipsis
                        )
                    }
                    if (isUpdating) {
                        Spacer(Modifier.height(8.dp))
                        LinearProgressIndicator(
                            progress = { updateProgress },
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(5.dp),
                            color = Color(0xFF30D158),
                            trackColor = Color(0xFF242432)
                        )
                    } else {
                        Spacer(Modifier.height(8.dp))
                        Button(
                            onClick = {
                                isUpdating = true
                                updateProgress = 0f
                                updateStatusText = null
                                scope.launch {
                                    val err = AppUpdater.downloadAndInstall(context, upd) { p ->
                                        updateProgress = p
                                    }
                                    isUpdating = false
                                    if (err != null) {
                                        updateStatusText = err
                                    }
                                }
                            },
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(10.dp),
                            colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF30D158), contentColor = Color(0xFF06160D))
                        ) {
                            Text("Скачать и обновить", fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }

            // Header + Status Card
            ObsidianCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.weight(1f)) {
                        Box(
                            modifier = Modifier
                                .size(10.dp)
                                .clip(CircleShape)
                                .background(if (syncState.connected) Color(0xFF30D158) else Color(0xFFFF9F0A))
                        )
                        Spacer(Modifier.width(10.dp))
                        Column {
                            Text(
                                text = "Niobe Companion v${BuildConfig.VERSION_NAME}",
                                color = Color.White,
                                fontSize = 16.sp,
                                fontWeight = FontWeight.Bold
                            )
                            Text(
                                text = syncState.statusText,
                                color = if (syncState.connected) Color(0xFF7EE098) else Color(0xFFB4B4C6),
                                fontSize = 12.sp
                            )
                            syncState.activeUrl?.let { url ->
                                Text(
                                    text = url,
                                    color = Color(0xFF7E7E94),
                                    fontSize = 11.sp,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                            }
                        }
                    }

                    Switch(
                        checked = settings.syncEnabled,
                        onCheckedChange = { enabled ->
                            client.settingsStore.update {
                                it.copy(
                                    syncEnabled = enabled,
                                    deviceName = nameInput,
                                    serverUrl = serverInput,
                                    localServerUrl = localServerInput,
                                    syncSecret = secretInput
                                )
                            }
                            if (enabled) {
                                client.startOrReconnect()
                                try {
                                    NiobeForegroundService.start(context)
                                } catch (_: Throwable) {
                                }
                            } else {
                                client.stop()
                                NiobeForegroundService.stop(context)
                            }
                        },
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = Color.White,
                            checkedTrackColor = Color(0xFF30D158)
                        )
                    )
                }

                syncState.lastError?.let { err ->
                    Spacer(Modifier.height(8.dp))
                    Text(
                        text = err,
                        color = Color(0xFFFF6961),
                        fontSize = 11.5.sp,
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(Color(0xFF261216), RoundedCornerShape(10.dp))
                            .border(1.dp, Color(0xFF5A252C), RoundedCornerShape(10.dp))
                            .padding(horizontal = 10.dp, vertical = 7.dp)
                    )
                }

                diagMessage?.let { diag ->
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = diag,
                        color = if (diag.startsWith("OK:")) Color(0xFF7EE098) else Color(0xFFFFB340),
                        fontSize = 11.5.sp,
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(Color(0xFF1A1B24), RoundedCornerShape(10.dp))
                            .border(1.dp, Color(0xFF2E3042), RoundedCornerShape(10.dp))
                            .padding(horizontal = 10.dp, vertical = 7.dp)
                    )
                }

                updateStatusText?.let { uMsg ->
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = uMsg,
                        color = Color(0xFF9EB0FF),
                        fontSize = 11.5.sp
                    )
                }

                Spacer(Modifier.height(8.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(
                        onClick = {
                            client.settingsStore.update {
                                it.copy(
                                    deviceName = nameInput,
                                    serverUrl = serverInput,
                                    localServerUrl = localServerInput,
                                    syncSecret = secretInput
                                )
                            }
                            diagMessage = "Проверка связи..."
                            scope.launch {
                                diagMessage = client.testServerConnection()
                            }
                        },
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier.weight(1f)
                    ) {
                        Text("Проверить связь", fontSize = 12.sp)
                    }

                    OutlinedButton(
                        onClick = {
                            updateStatusText = "Поиск обновлений..."
                            scope.launch {
                                val res = AppUpdater.checkForUpdate()
                                if (res.updateAvailable && res.info != null) {
                                    availableUpdate = res.info
                                    updateStatusText = "Найдена v${res.latestVersion}"
                                } else {
                                    updateStatusText = res.error ?: "Установлена последняя версия (v${res.currentVersion})"
                                }
                            }
                        },
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier.weight(1f)
                    ) {
                        Text("Обновления", fontSize = 12.sp)
                    }
                }

                if (syncState.transferProgress != null) {
                    Spacer(Modifier.height(10.dp))
                    Text(
                        text = syncState.transferLabel ?: "Передача...",
                        color = Color(0xFF8EA2FF),
                        fontSize = 11.5.sp
                    )
                    Spacer(Modifier.height(4.dp))
                    LinearProgressIndicator(
                        progress = { syncState.transferProgress ?: 0f },
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(5.dp),
                        color = Color(0xFF8EA2FF),
                        trackColor = Color(0xFF242432)
                    )
                }

                Spacer(Modifier.height(12.dp))
                Text(
                    text = if (remoteDevices.isEmpty()) {
                        "Других устройств в сети пока нет"
                    } else {
                        "Устройства онлайн (${remoteDevices.size}):"
                    },
                    color = Color(0xFF8E8EA2),
                    fontSize = 11.sp
                )
                if (remoteDevices.isNotEmpty()) {
                    Spacer(Modifier.height(6.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        remoteDevices.forEach { dev ->
                            val icon = if (dev.platform.equals("android", true)) {
                                Icons.Rounded.PhoneAndroid
                            } else {
                                Icons.Rounded.Computer
                            }
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .background(Color(0xFF1B1B24), RoundedCornerShape(10.dp))
                                    .border(1.dp, Color(0xFF2B2B3A), RoundedCornerShape(10.dp))
                                    .padding(horizontal = 10.dp, vertical = 8.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Icon(icon, contentDescription = null, tint = Color(0xFF8EA2FF), modifier = Modifier.size(16.dp))
                                Spacer(Modifier.width(8.dp))
                                Text(dev.deviceName, color = Color.White, fontSize = 13.sp, fontWeight = FontWeight.Medium, modifier = Modifier.weight(1f))
                                Text(
                                    text = dev.batteryPercent?.let { "$it%" } ?: dev.platform,
                                    color = Color(0xFF7EE098),
                                    fontSize = 11.sp
                                )
                            }
                        }
                    }
                }
            }

            // Quick Actions
            ObsidianCard {
                Text("БЫСТРЫЕ ДЕЙСТВИЯ", color = Color(0xFF8E8EA2), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(8.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Button(
                        onClick = {
                            val msg = client.sendCurrentClipboard(context)
                            Toast.makeText(context, msg, Toast.LENGTH_SHORT).show()
                        },
                        modifier = Modifier.weight(1f),
                        shape = RoundedCornerShape(12.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF8EA2FF))
                    ) {
                        Icon(Icons.Rounded.ContentPasteGo, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("Буфер → ПК", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                    }

                    Button(
                        onClick = { filePickerLauncher.launch(arrayOf("*/*")) },
                        modifier = Modifier.weight(1f),
                        shape = RoundedCornerShape(12.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF252736), contentColor = Color.White)
                    ) {
                        Icon(Icons.Rounded.UploadFile, contentDescription = null, tint = Color(0xFF30D158), modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("Файл в DropTray", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                    }
                }

                Spacer(Modifier.height(8.dp))
                OutlinedButton(
                    onClick = {
                        val msg = client.sendCurrentClipboardUrl(context)
                        Toast.makeText(context, msg, Toast.LENGTH_SHORT).show()
                    },
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(12.dp)
                ) {
                    Icon(Icons.Rounded.Link, contentDescription = null, tint = Color(0xFF8EA2FF), modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("Открыть ссылку из буфера на ПК", fontSize = 12.sp)
                }
            }

            // PC Clipboard History (#5)
            ObsidianCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Text("БУФЕР ОБМЕНА ПК", color = Color(0xFF8E8EA2), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                    IconButton(
                        onClick = {
                            if (!client.requestClipboardHistory(15)) {
                                Toast.makeText(context, "Нет подключения к ПК", Toast.LENGTH_SHORT).show()
                            }
                        },
                        modifier = Modifier.size(28.dp)
                    ) {
                        Icon(Icons.Rounded.Refresh, contentDescription = "Обновить", tint = Color(0xFF8EA2FF), modifier = Modifier.size(17.dp))
                    }
                }

                val historyItems = syncState.remoteClipboardHistory
                if (historyItems.isEmpty()) {
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = if (syncState.connected) "История буфера ПК пуста или обновляется..." else "Подключитесь к ПК, чтобы видеть историю буфера",
                        color = Color(0xFF828298),
                        fontSize = 11.5.sp
                    )
                } else {
                    Spacer(Modifier.height(6.dp))
                    val visibleItems = if (showAllHistory) historyItems else historyItems.take(5)
                    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        visibleItems.forEach { item: ClipboardHistoryItemDto ->
                            val isImg = item.kind.equals("image", ignoreCase = true)
                            val itemText = item.text.orEmpty()
                            val detectedUrl = if (!isImg) NiobeSyncClient.extractHttpUrl(itemText) else null

                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(10.dp))
                                    .background(Color(0xFF1A1B23))
                                    .border(1.dp, Color(0xFF2B2C3B), RoundedCornerShape(10.dp))
                                    .clickable {
                                        if (isImg || itemText.isBlank()) {
                                            Toast.makeText(context, "Картинки передаются автоматически при копировании", Toast.LENGTH_SHORT).show()
                                        } else if (client.copyFromRemoteHistory(item)) {
                                            Toast.makeText(context, "Скопировано в буфер телефона", Toast.LENGTH_SHORT).show()
                                        }
                                    }
                                    .padding(horizontal = 10.dp, vertical = 8.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Icon(
                                    imageVector = when {
                                        isImg -> Icons.Rounded.Image
                                        detectedUrl != null -> Icons.Rounded.Link
                                        else -> Icons.Rounded.ContentCopy
                                    },
                                    contentDescription = null,
                                    tint = when {
                                        isImg -> Color(0xFFFF9F0A)
                                        detectedUrl != null -> Color(0xFF30D158)
                                        else -> Color(0xFF8EA2FF)
                                    },
                                    modifier = Modifier.size(16.dp)
                                )
                                Spacer(Modifier.width(8.dp))
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(
                                        text = item.preview.ifBlank { itemText }.ifBlank { "Запись буфера" },
                                        color = Color.White,
                                        fontSize = 12.sp,
                                        maxLines = 2,
                                        overflow = TextOverflow.Ellipsis
                                    )
                                    item.sourceDeviceName?.takeIf { it.isNotBlank() }?.let { src ->
                                        Text(
                                            text = "от $src",
                                            color = Color(0xFF7EE098),
                                            fontSize = 10.sp
                                        )
                                    }
                                }
                                if (detectedUrl != null) {
                                    IconButton(
                                        onClick = {
                                            try {
                                                context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(detectedUrl)))
                                            } catch (_: Throwable) {
                                            }
                                        },
                                        modifier = Modifier.size(28.dp)
                                    ) {
                                        Icon(
                                            Icons.Rounded.OpenInNew,
                                            contentDescription = "Открыть ссылку",
                                            tint = Color(0xFF30D158),
                                            modifier = Modifier.size(15.dp)
                                        )
                                    }
                                }
                            }
                        }
                    }

                    if (historyItems.size > 5) {
                        Spacer(Modifier.height(6.dp))
                        OutlinedButton(
                            onClick = { showAllHistory = !showAllHistory },
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(10.dp)
                        ) {
                            Text(
                                text = if (showAllHistory) "Свернуть" else "Показать все (${historyItems.size})",
                                fontSize = 11.5.sp
                            )
                        }
                    }
                }
            }

            // Permissions
            ObsidianCard {
                Text("РАЗРЕШЕНИЯ ANDROID", color = Color(0xFF8E8EA2), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(8.dp))
                PermissionRow(
                    title = "Чтение уведомлений",
                    subtitle = if (notifAccessGranted) "Включено — все уведомления уходят на ПК" else "Нажмите, чтобы разрешить Niobe Sync",
                    granted = notifAccessGranted,
                    icon = Icons.Rounded.Notifications,
                    onClick = {
                        context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
                    }
                )
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    Spacer(Modifier.height(6.dp))
                    PermissionRow(
                        title = "Показ фонового сервиса",
                        subtitle = if (postNotifGranted) "Разрешено" else "Нажмите для запроса POST_NOTIFICATIONS",
                        granted = postNotifGranted,
                        icon = Icons.Rounded.Sync,
                        onClick = {
                            postNotifLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                        }
                    )
                }
                Spacer(Modifier.height(6.dp))
                PermissionRow(
                    title = "Работа в фоне без ограничений",
                    subtitle = if (batteryIgnored) "Исключение оптимизации батареи активно" else "Отключить сон системы для мгновенной доставки",
                    granted = batteryIgnored,
                    icon = Icons.Rounded.PhoneAndroid,
                    onClick = {
                        try {
                            val intent = Intent(
                                Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
                                Uri.parse("package:${context.packageName}")
                            )
                            context.startActivity(intent)
                        } catch (_: Throwable) {
                            context.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
                        }
                    }
                )
            }

            // Connection & QR
            ObsidianCard {
                Text("СЕРВЕР И ПРИВЯЗКА", color = Color(0xFF8E8EA2), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(8.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(
                        onClick = {
                            if (ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) {
                                qrLauncher.launch(buildScanOptions())
                            } else {
                                cameraPermLauncher.launch(Manifest.permission.CAMERA)
                            }
                        },
                        modifier = Modifier.weight(1f),
                        shape = RoundedCornerShape(10.dp)
                    ) {
                        Icon(Icons.Rounded.QrCodeScanner, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("Скан QR", fontSize = 12.sp)
                    }

                    OutlinedButton(
                        onClick = {
                            try {
                                val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
                                val raw = cm?.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString()?.trim().orEmpty()
                                val payload = SyncJson.json.decodeFromString<PairingQrPayload>(raw)
                                serverInput = payload.serverUrl
                                localServerInput = payload.localServerUrl
                                secretInput = payload.syncSecret
                                diagMessage = null
                                client.settingsStore.update {
                                    it.copy(
                                        syncEnabled = true,
                                        deviceName = nameInput.ifBlank { it.deviceName },
                                        serverUrl = payload.serverUrl,
                                        localServerUrl = payload.localServerUrl,
                                        syncSecret = payload.syncSecret
                                    )
                                }
                                client.startOrReconnect()
                                try {
                                    NiobeForegroundService.start(context)
                                } catch (_: Throwable) {
                                }
                                Toast.makeText(context, "Конфиг из буфера применён", Toast.LENGTH_SHORT).show()
                            } catch (_: Throwable) {
                                Toast.makeText(context, "Скопируйте JSON-конфиг в Niobe на ПК", Toast.LENGTH_SHORT).show()
                            }
                        },
                        modifier = Modifier.weight(1f),
                        shape = RoundedCornerShape(10.dp)
                    ) {
                        Icon(Icons.Rounded.ContentPasteGo, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("Вставить конфиг", fontSize = 12.sp)
                    }
                }

                Spacer(Modifier.height(6.dp))
                OutlinedButton(
                    onClick = {
                        if (isScanningLan) return@OutlinedButton
                        isScanningLan = true
                        scope.launch {
                            val list = LanDiscovery.discoverPcs()
                            discoveredPcs = list
                            isScanningLan = false
                            if (list.isEmpty()) {
                                Toast.makeText(context, "ПК в Wi-Fi не найдены (включите синхронизацию в Niobe на ПК)", Toast.LENGTH_SHORT).show()
                            }
                        }
                    },
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(10.dp)
                ) {
                    Icon(Icons.Rounded.Wifi, contentDescription = null, tint = Color(0xFF30D158), modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(6.dp))
                    Text(if (isScanningLan) "Поиск ПК в Wi-Fi..." else "Найти ПК в Wi-Fi (Direct Mode)", fontSize = 12.sp)
                }

                if (discoveredPcs.isNotEmpty()) {
                    Spacer(Modifier.height(6.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
                        discoveredPcs.forEach { pc ->
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(10.dp))
                                    .background(Color(0xFF1A222E))
                                    .border(1.dp, Color(0xFF324668), RoundedCornerShape(10.dp))
                                    .clickable {
                                        pairingJob?.cancel()
                                        pairingPc = pc
                                        pairingCode = null
                                        pairingStatusText = "Отправка запроса на ${pc.deviceName.ifBlank { "ПК" }}..."
                                        pairingJob = scope.launch {
                                            val currentSecret = secretInput.trim()
                                            if (currentSecret.isNotBlank() && LanPairingClient.probeAuth(pc.localUrl, currentSecret)) {
                                                localServerInput = pc.localUrl
                                                diagMessage = null
                                                pairingPc = null
                                                pairingCode = null
                                                pairingStatusText = null
                                                discoveredPcs = emptyList()
                                                client.settingsStore.update {
                                                    it.copy(
                                                        syncEnabled = true,
                                                        deviceName = nameInput.ifBlank { it.deviceName },
                                                        serverUrl = serverInput,
                                                        localServerUrl = pc.localUrl,
                                                        syncSecret = currentSecret
                                                    )
                                                }
                                                client.startOrReconnect()
                                                try {
                                                    NiobeForegroundService.start(context)
                                                } catch (_: Throwable) {
                                                }
                                                Toast.makeText(context, "Подключено к ${pc.deviceName} (${pc.localUrl})", Toast.LENGTH_SHORT).show()
                                                return@launch
                                            }

                                            when (val res = LanPairingClient.pairWithPc(
                                                pc = pc,
                                                myDeviceName = nameInput.ifBlank { settings.deviceName },
                                                onCodeReady = { code ->
                                                    pairingCode = code
                                                    pairingStatusText = "Сверьте код и нажмите «Разрешить» на ПК"
                                                }
                                            )) {
                                                is PairingResult.Approved -> {
                                                    val p = res.payload
                                                    serverInput = p.serverUrl
                                                    localServerInput = p.localServerUrl
                                                    secretInput = p.syncSecret
                                                    diagMessage = null
                                                    pairingPc = null
                                                    pairingCode = null
                                                    pairingStatusText = null
                                                    discoveredPcs = emptyList()
                                                    client.settingsStore.update {
                                                        it.copy(
                                                            syncEnabled = true,
                                                            deviceName = nameInput.ifBlank { it.deviceName },
                                                            serverUrl = p.serverUrl,
                                                            localServerUrl = p.localServerUrl,
                                                            syncSecret = p.syncSecret
                                                        )
                                                    }
                                                    client.startOrReconnect()
                                                    try {
                                                        NiobeForegroundService.start(context)
                                                    } catch (_: Throwable) {
                                                    }
                                                    Toast.makeText(context, "Сопряжение с ${pc.deviceName} завершено!", Toast.LENGTH_SHORT).show()
                                                }

                                                is PairingResult.Rejected -> {
                                                    pairingPc = null
                                                    pairingCode = null
                                                    pairingStatusText = null
                                                    Toast.makeText(context, "Запрос отклонён на ПК", Toast.LENGTH_SHORT).show()
                                                }

                                                is PairingResult.Expired -> {
                                                    pairingPc = null
                                                    pairingCode = null
                                                    pairingStatusText = null
                                                    Toast.makeText(context, "Время подтверждения истекло", Toast.LENGTH_SHORT).show()
                                                }

                                                is PairingResult.Error -> {
                                                    pairingPc = null
                                                    pairingCode = null
                                                    pairingStatusText = null
                                                    Toast.makeText(context, res.message, Toast.LENGTH_SHORT).show()
                                                }
                                            }
                                        }
                                    }
                                    .padding(horizontal = 10.dp, vertical = 8.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Icon(Icons.Rounded.Computer, contentDescription = null, tint = Color(0xFF8EA2FF), modifier = Modifier.size(16.dp))
                                Spacer(Modifier.width(8.dp))
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(pc.deviceName.ifBlank { "Niobe ПК" }, color = Color.White, fontSize = 12.5.sp, fontWeight = FontWeight.SemiBold)
                                    Text(pc.localUrl, color = Color(0xFF7EE098), fontSize = 11.sp)
                                }
                                Text("Подключить", color = Color(0xFF8EA2FF), fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
                            }
                        }
                    }
                }

                pairingPc?.let { activePc ->
                    Spacer(Modifier.height(8.dp))
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(12.dp))
                            .background(Color(0xFF14221B))
                            .border(1.dp, Color(0xFF30D158), RoundedCornerShape(12.dp))
                            .padding(12.dp),
                        horizontalAlignment = Alignment.CenterHorizontally
                    ) {
                        Text(
                            text = "Подключение к ${activePc.deviceName.ifBlank { "ПК" }}",
                            color = Color.White,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                        pairingCode?.let { code ->
                            Spacer(Modifier.height(6.dp))
                            Text(
                                text = code,
                                color = Color(0xFF7EE098),
                                fontSize = 26.sp,
                                fontWeight = FontWeight.Bold,
                                textAlign = TextAlign.Center
                            )
                        }
                        pairingStatusText?.let { statusMsg ->
                            Spacer(Modifier.height(4.dp))
                            Text(
                                text = statusMsg,
                                color = Color(0xFFC2D2C8),
                                fontSize = 11.5.sp,
                                textAlign = TextAlign.Center
                            )
                        }
                        Spacer(Modifier.height(8.dp))
                        OutlinedButton(
                            onClick = {
                                pairingJob?.cancel()
                                pairingJob = null
                                pairingPc = null
                                pairingCode = null
                                pairingStatusText = null
                            },
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text("Отмена", fontSize = 12.sp)
                        }
                    }
                }

                Spacer(Modifier.height(8.dp))
                DarkTextField("Имя телефона", nameInput) { nameInput = it }
                Spacer(Modifier.height(8.dp))
                DarkTextField("Адрес сервера (Tailscale / домен)", serverInput) { serverInput = it }
                Spacer(Modifier.height(8.dp))
                DarkTextField("Локальный адрес Wi-Fi (http://192.168.x.x:7890)", localServerInput) { localServerInput = it }
                Spacer(Modifier.height(8.dp))
                DarkTextField("Секретный ключ E2EE (SyncSecret)", secretInput) { secretInput = it }
                Spacer(Modifier.height(10.dp))

                Button(
                    onClick = {
                        diagMessage = null
                        client.settingsStore.update {
                            it.copy(
                                syncEnabled = true,
                                deviceName = nameInput,
                                serverUrl = serverInput,
                                localServerUrl = localServerInput,
                                syncSecret = secretInput
                            )
                        }
                        client.startOrReconnect()
                        try {
                            NiobeForegroundService.start(context)
                        } catch (_: Throwable) {
                        }
                        Toast.makeText(context, "Сохранено, подключаюсь...", Toast.LENGTH_SHORT).show()
                    },
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(12.dp),
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF8EA2FF))
                ) {
                    Text("Сохранить и подключить", fontWeight = FontWeight.Bold)
                }
            }

            // Feature Switches
            ObsidianCard {
                Text("МОДУЛИ СИНХРОНИЗАЦИИ", color = Color(0xFF8E8EA2), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(6.dp))
                ModuleToggle("Передавать уведомления на ПК", settings.syncNotifications) { v ->
                    client.settingsStore.update { it.copy(syncNotifications = v) }
                }
                ModuleToggle("Общий буфер обмена", settings.syncClipboard) { v ->
                    client.settingsStore.update { it.copy(syncClipboard = v) }
                }
                ModuleToggle("Приём файлов в Downloads/Niobe", settings.syncFiles) { v ->
                    client.settingsStore.update { it.copy(syncFiles = v) }
                }
                ModuleToggle("Автоотправка скриншотов в DropTray", settings.syncScreenshots) { v ->
                    client.settingsStore.update { it.copy(syncScreenshots = v) }
                    if (v && !ScreenshotWatcher.hasMediaPermission(context)) {
                        mediaPermLauncher.launch(ScreenshotWatcher.requiredPermission())
                    }
                }
            }
        }
    }
}

private fun buildScanOptions(): ScanOptions = ScanOptions().apply {
    setDesiredBarcodeFormats(ScanOptions.QR_CODE)
    setPrompt("Наведите камеру на QR-код в Niobe на ПК")
    setBeepEnabled(true)
    setOrientationLocked(true)
}

@Composable
private fun ObsidianCard(content: @Composable () -> Unit) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(Color(0xFF14141A), RoundedCornerShape(16.dp))
            .border(1.dp, Color(0xFF252530), RoundedCornerShape(16.dp))
            .padding(14.dp)
    ) {
        content()
    }
}

@Composable
private fun DarkTextField(label: String, value: String, onValueChange: (String) -> Unit) {
    OutlinedTextField(
        value = value,
        onValueChange = onValueChange,
        label = { Text(label, fontSize = 11.sp) },
        singleLine = true,
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(11.dp),
        colors = OutlinedTextFieldDefaults.colors(
            focusedBorderColor = Color(0xFF8EA2FF),
            unfocusedBorderColor = Color(0xFF2E2E3C),
            focusedContainerColor = Color(0xFF0E0E14),
            unfocusedContainerColor = Color(0xFF0E0E14),
            focusedTextColor = Color.White,
            unfocusedTextColor = Color.White,
            focusedLabelColor = Color(0xFF8EA2FF),
            unfocusedLabelColor = Color(0xFF8A8AA0)
        )
    )
}

@Composable
private fun PermissionRow(
    title: String,
    subtitle: String,
    granted: Boolean,
    icon: ImageVector,
    onClick: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(Color(0xFF1A1A22))
            .border(1.dp, if (granted) Color(0xFF274A36) else Color(0xFF4A3B22), RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(10.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Icon(icon, contentDescription = null, tint = Color(0xFF8EA2FF), modifier = Modifier.size(18.dp))
        Spacer(Modifier.width(10.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(title, color = Color.White, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
            Text(subtitle, color = Color(0xFF9494A8), fontSize = 11.sp)
        }
        Icon(
            imageVector = if (granted) Icons.Rounded.CheckCircle else Icons.Rounded.Warning,
            contentDescription = null,
            tint = if (granted) Color(0xFF30D158) else Color(0xFFFF9F0A),
            modifier = Modifier.size(18.dp)
        )
    }
}

@Composable
private fun ModuleToggle(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(vertical = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(label, color = Color(0xFFEAEAF4), fontSize = 13.sp, modifier = Modifier.weight(1f))
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            colors = SwitchDefaults.colors(
                checkedThumbColor = Color.White,
                checkedTrackColor = Color(0xFF8EA2FF)
            )
        )
    }
}
