package com.niobe.companion.service

import android.app.Notification
import android.app.PendingIntent
import android.app.RemoteInput
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.drawable.Drawable
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Base64
import android.util.LruCache
import com.niobe.companion.protocol.NotificationSyncPayload
import com.niobe.companion.protocol.SyncCrypto
import com.niobe.companion.sync.NiobeSyncClient
import java.io.ByteArrayOutputStream
import java.lang.ref.WeakReference
import java.time.Instant
import java.util.concurrent.ConcurrentHashMap

class NiobeNotificationListener : NotificationListenerService() {

    private data class ReplyTarget(
        val sbnKey: String,
        val actionIntent: PendingIntent,
        val remoteInput: RemoteInput
    )

    private val iconCache = LruCache<String, String>(40)
    @Volatile
    private var lastSignature = ""
    @Volatile
    private var lastSignatureTimeMs = 0L

    override fun onListenerConnected() {
        super.onListenerConnected()
        activeInstance = WeakReference(this)
    }

    override fun onListenerDisconnected() {
        activeInstance = null
        super.onListenerDisconnected()
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        if (sbn == null) return
        if (sbn.packageName == packageName) return

        val n = sbn.notification ?: return
        val flags = n.flags
        if ((flags and Notification.FLAG_ONGOING_EVENT) != 0 ||
            (flags and Notification.FLAG_FOREGROUND_SERVICE) != 0 ||
            (flags and Notification.FLAG_GROUP_SUMMARY) != 0
        ) {
            return
        }

        val extras = n.extras ?: return
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString()?.trim().orEmpty()
        val bigText = extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString()?.trim()
        val text = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString()?.trim()
        val body = (bigText ?: text).orEmpty()

        if (title.isBlank() && body.isBlank()) return

        val sig = "${sbn.key}|$title|$body"
        val now = System.currentTimeMillis()
        if (sig == lastSignature && now - lastSignatureTimeMs < 1500L) return
        lastSignature = sig
        lastSignatureTimeMs = now

        val notifId = sbn.key
        keyMap[notifId] = sbn.key

        val replyTarget = findReplyTarget(sbn.key, n)
        if (replyTarget != null) {
            replyTargets[notifId] = replyTarget
        } else {
            replyTargets.remove(notifId)
        }

        val appName = resolveAppLabel(sbn.packageName)
        val iconBase64 = resolveAppIconBase64(sbn.packageName)
        val otp = SyncCrypto.extractOtpCode(title, body)

        val payload = NotificationSyncPayload(
            notificationId = notifId,
            appPackage = sbn.packageName,
            appName = appName,
            appIconBase64 = iconBase64,
            title = title,
            body = body,
            canReply = replyTarget != null,
            otpCode = otp,
            accentHex = if (otp != null) "#30D158" else "#8EA2FF",
            timestampUtc = Instant.ofEpochMilli(sbn.postTime).toString()
        )

        NiobeSyncClient.getInstance(applicationContext).sendNotification(payload)
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        if (sbn == null) return
        val id = sbn.key
        keyMap.remove(id)
        replyTargets.remove(id)
        NiobeSyncClient.getInstance(applicationContext).sendNotificationDismiss(id)
    }

    private fun findReplyTarget(sbnKey: String, n: Notification): ReplyTarget? {
        val actions = n.actions ?: return null
        for (action in actions) {
            val pi = action.actionIntent ?: continue
            val inputs = action.remoteInputs ?: continue
            val firstInput = inputs.firstOrNull() ?: continue
            if (firstInput.allowFreeFormInput) {
                return ReplyTarget(sbnKey, pi, firstInput)
            }
        }
        return null
    }

    private fun resolveAppLabel(pkg: String): String {
        return try {
            val info = packageManager.getApplicationInfo(pkg, 0)
            packageManager.getApplicationLabel(info).toString()
        } catch (_: Throwable) {
            pkg
        }
    }

    private fun resolveAppIconBase64(pkg: String): String? {
        iconCache.get(pkg)?.let { return it }
        return try {
            val drawable = packageManager.getApplicationIcon(pkg)
            val bmp = drawableToBitmap(drawable, 48)
            val baos = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.PNG, 90, baos)
            val encoded = Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
            iconCache.put(pkg, encoded)
            encoded
        } catch (_: Throwable) {
            null
        }
    }

    private fun drawableToBitmap(drawable: Drawable, sizePx: Int): Bitmap {
        val bmp = Bitmap.createBitmap(sizePx, sizePx, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bmp)
        drawable.setBounds(0, 0, sizePx, sizePx)
        drawable.draw(canvas)
        return bmp
    }

    companion object {
        @Volatile
        private var activeInstance: WeakReference<NiobeNotificationListener>? = null
        private val keyMap = ConcurrentHashMap<String, String>()
        private val replyTargets = ConcurrentHashMap<String, ReplyTarget>()

        fun sendInlineReply(notificationId: String, replyText: String) {
            val listener = activeInstance?.get() ?: return
            val target = replyTargets[notificationId] ?: return
            if (replyText.isBlank()) return

            try {
                val fillIntent = Intent()
                val bundle = Bundle().apply {
                    putCharSequence(target.remoteInput.resultKey, replyText)
                }
                RemoteInput.addResultsToIntent(arrayOf(target.remoteInput), fillIntent, bundle)
                target.actionIntent.send(listener, 0, fillIntent)
            } catch (_: Throwable) {
            }
        }

        fun dismissRemoteNotification(notificationId: String) {
            val listener = activeInstance?.get() ?: return
            val sbnKey = keyMap.remove(notificationId) ?: notificationId
            replyTargets.remove(notificationId)
            try {
                listener.cancelNotification(sbnKey)
            } catch (_: Throwable) {
            }
        }
    }
}
