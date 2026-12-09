package com.niobe.companion.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.os.BatteryManager
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.niobe.companion.MainActivity
import com.niobe.companion.R
import com.niobe.companion.sync.NiobeSyncClient
import com.niobe.companion.ui.ClipboardSendActivity

class NiobeForegroundService : Service() {

    private var lastBatteryPct: Int = -1
    private var lastCharging: Boolean? = null
    private var lastBatterySentMs: Long = 0L
    private var clipboardManager: ClipboardManager? = null
    private var screenshotWatcher: ScreenshotWatcher? = null

    private val clipboardListener = ClipboardManager.OnPrimaryClipChangedListener {
        NiobeSyncClient.getInstance(applicationContext).syncClipboardIfChanged(applicationContext)
    }

    private val batteryReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            if (intent == null) return
            val level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
            val scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, -1)
            val pct = if (level >= 0 && scale > 0) (level * 100) / scale else null
            val status = intent.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
            val charging = status == BatteryManager.BATTERY_STATUS_CHARGING ||
                status == BatteryManager.BATTERY_STATUS_FULL

            val now = System.currentTimeMillis()
            if (pct != null && (pct != lastBatteryPct || charging != lastCharging || now - lastBatterySentMs > 60_000L)) {
                lastBatteryPct = pct
                lastCharging = charging
                lastBatterySentMs = now
                NiobeSyncClient.getInstance(applicationContext).sendDeviceStatus(pct, charging)
            }
        }
    }

    override fun onCreate() {
        super.onCreate()
        createChannel()
        try {
            registerReceiver(batteryReceiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        } catch (_: Throwable) {
        }
        try {
            clipboardManager = getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
            clipboardManager?.addPrimaryClipChangedListener(clipboardListener)
        } catch (_: Throwable) {
        }
        try {
            screenshotWatcher = ScreenshotWatcher(applicationContext).also { it.start() }
        } catch (_: Throwable) {
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            NiobeSyncClient.getInstance(applicationContext).stop()
            stopSelf()
            return START_NOT_STICKY
        }

        val notification = buildNotification()
        ServiceCompat.startForeground(
            this,
            NOTIFICATION_ID,
            notification,
            ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
        )

        NiobeSyncClient.getInstance(applicationContext).startOrReconnect()
        return START_STICKY
    }

    override fun onDestroy() {
        try {
            screenshotWatcher?.stop()
        } catch (_: Throwable) {
        }
        try {
            clipboardManager?.removePrimaryClipChangedListener(clipboardListener)
        } catch (_: Throwable) {
        }
        try {
            unregisterReceiver(batteryReceiver)
        } catch (_: Throwable) {
        }
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun createChannel() {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
        val ch = NotificationChannel(
            CHANNEL_ID,
            "Фоновая синхронизация Niobe",
            NotificationManager.IMPORTANCE_LOW
        )
        ch.setShowBadge(false)
        nm.createNotificationChannel(ch)
    }

    private fun buildNotification(): Notification {
        val openIntent = Intent(this, MainActivity::class.java)
        val openPi = PendingIntent.getActivity(
            this,
            1,
            openIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        val clipIntent = Intent(this, ClipboardSendActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        }
        val clipPi = PendingIntent.getActivity(
            this,
            2,
            clipIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        val stopIntent = Intent(this, NiobeForegroundService::class.java).apply {
            action = ACTION_STOP
        }
        val stopPi = PendingIntent.getService(
            this,
            3,
            stopIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("Niobe Sync активен")
            .setContentText("Уведомления, буфер и DropTray синхронизируются")
            .setOngoing(true)
            .setSilent(true)
            .setContentIntent(openPi)
            .addAction(0, "Буфер → ПК", clipPi)
            .addAction(0, "Стоп", stopPi)
            .build()
    }

    companion object {
        private const val CHANNEL_ID = "niobe_sync_service_channel"
        private const val NOTIFICATION_ID = 1001
        private const val ACTION_STOP = "com.niobe.companion.STOP_SYNC"

        fun start(context: Context) {
            val intent = Intent(context, NiobeForegroundService::class.java)
            ContextCompat.startForegroundService(context, intent)
        }

        fun stop(context: Context) {
            val intent = Intent(context, NiobeForegroundService::class.java).apply {
                action = ACTION_STOP
            }
            try {
                context.startService(intent)
            } catch (_: Throwable) {
            }
        }
    }
}
