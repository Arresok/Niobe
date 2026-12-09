package com.niobe.companion.service

import android.Manifest
import android.content.ContentResolver
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import androidx.core.content.ContextCompat
import com.niobe.companion.sync.NiobeSyncClient
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class ScreenshotWatcher(context: Context) {
    private val appContext = context.applicationContext
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val seenIds = LinkedHashSet<Long>()
    private val startedAtEpochSec = System.currentTimeMillis() / 1000L

    private var debounceJob: Job? = null
    private var registered = false

    private val observer = object : ContentObserver(Handler(Looper.getMainLooper())) {
        override fun onChange(selfChange: Boolean, uri: Uri?) {
            super.onChange(selfChange, uri)
            scheduleCheck()
        }
    }

    fun start() {
        if (registered) return
        try {
            appContext.contentResolver.registerContentObserver(
                MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
                true,
                observer
            )
            registered = true
        } catch (_: Throwable) {
        }
    }

    fun stop() {
        debounceJob?.cancel()
        debounceJob = null
        if (registered) {
            try {
                appContext.contentResolver.unregisterContentObserver(observer)
            } catch (_: Throwable) {
            }
            registered = false
        }
    }

    private fun scheduleCheck() {
        val client = NiobeSyncClient.getInstance(appContext)
        val cfg = client.settingsStore.current
        if (!cfg.syncEnabled || !cfg.syncScreenshots || !hasMediaPermission(appContext)) return

        debounceJob?.cancel()
        debounceJob = scope.launch {
            delay(500L)
            scanRecentScreenshots(client)
        }
    }

    private suspend fun scanRecentScreenshots(client: NiobeSyncClient) {
        if (!hasMediaPermission(appContext)) return
        val cfg = client.settingsStore.current
        if (!cfg.syncEnabled || !cfg.syncScreenshots) return

        val projection = buildList {
            add(MediaStore.Images.Media._ID)
            add(MediaStore.Images.Media.DISPLAY_NAME)
            add(MediaStore.Images.Media.DATE_ADDED)
            add(MediaStore.Images.Media.SIZE)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                add(MediaStore.Images.Media.RELATIVE_PATH)
                add(MediaStore.Images.Media.IS_PENDING)
            }
        }.toTypedArray()

        val foundUris = mutableListOf<Uri>()
        try {
            val cursor = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val queryArgs = Bundle().apply {
                    putStringArray(ContentResolver.QUERY_ARG_SORT_COLUMNS, arrayOf(MediaStore.Images.Media._ID))
                    putInt(ContentResolver.QUERY_ARG_SORT_DIRECTION, ContentResolver.QUERY_SORT_DIRECTION_DESCENDING)
                    putInt(ContentResolver.QUERY_ARG_LIMIT, 5)
                }
                appContext.contentResolver.query(
                    MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
                    projection,
                    queryArgs,
                    null
                )
            } else {
                appContext.contentResolver.query(
                    MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
                    projection,
                    null,
                    null,
                    "${MediaStore.Images.Media._ID} DESC"
                )
            }

            cursor?.use { c ->
                val idCol = c.getColumnIndexOrThrow(MediaStore.Images.Media._ID)
                val nameCol = c.getColumnIndex(MediaStore.Images.Media.DISPLAY_NAME)
                val addedCol = c.getColumnIndex(MediaStore.Images.Media.DATE_ADDED)
                val sizeCol = c.getColumnIndex(MediaStore.Images.Media.SIZE)
                val relCol = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    c.getColumnIndex(MediaStore.Images.Media.RELATIVE_PATH)
                } else -1
                val pendingCol = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    c.getColumnIndex(MediaStore.Images.Media.IS_PENDING)
                } else -1

                var inspected = 0
                while (c.moveToNext() && inspected < 5) {
                    inspected++
                    val id = c.getLong(idCol)
                    if (seenIds.contains(id)) continue

                    if (pendingCol >= 0 && c.getInt(pendingCol) == 1) continue
                    val size = if (sizeCol >= 0) c.getLong(sizeCol) else 1L
                    if (size <= 0L) continue

                    val addedSec = if (addedCol >= 0) c.getLong(addedCol) else startedAtEpochSec
                    if (addedSec < startedAtEpochSec - 2L) continue

                    val name = if (nameCol >= 0) c.getString(nameCol).orEmpty() else ""
                    val rel = if (relCol >= 0) c.getString(relCol).orEmpty() else ""
                    val isScreenshot = rel.contains("screenshot", ignoreCase = true) ||
                        name.contains("screenshot", ignoreCase = true)
                    if (!isScreenshot) continue

                    val addedNew = synchronized(seenIds) {
                        if (seenIds.add(id)) {
                            if (seenIds.size > 120) {
                                val first = seenIds.first()
                                seenIds.remove(first)
                            }
                            true
                        } else {
                            false
                        }
                    }
                    if (!addedNew) continue

                    foundUris += ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id)
                }
            }
        } catch (_: Throwable) {
        }

        for (uri in foundUris) {
            try {
                client.sendFileUri(uri)
            } catch (_: Throwable) {
            }
        }
    }

    companion object {
        fun requiredPermission(): String = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            Manifest.permission.READ_MEDIA_IMAGES
        } else {
            Manifest.permission.READ_EXTERNAL_STORAGE
        }

        fun hasMediaPermission(context: Context): Boolean =
            ContextCompat.checkSelfPermission(context, requiredPermission()) == PackageManager.PERMISSION_GRANTED
    }
}
