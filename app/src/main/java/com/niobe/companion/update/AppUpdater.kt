package com.niobe.companion.update

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import androidx.core.content.FileProvider
import com.niobe.companion.BuildConfig
import com.niobe.companion.protocol.SyncJson
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import java.util.concurrent.TimeUnit

data class UpdateInfo(
    val version: String,
    val tagName: String,
    val releaseNotes: String,
    val apkUrl: String,
    val apkName: String,
    val checksumsUrl: String?
)

data class UpdateCheckOutcome(
    val updateAvailable: Boolean,
    val currentVersion: String,
    val latestVersion: String,
    val info: UpdateInfo? = null,
    val error: String? = null
)

object AppUpdater {
    private const val LATEST_RELEASE_API = "https://api.github.com/repos/Arresok/Niobe/releases/latest"

    private val http = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(60, TimeUnit.SECONDS)
        .followRedirects(true)
        .build()

    suspend fun checkForUpdate(currentVersion: String = BuildConfig.VERSION_NAME): UpdateCheckOutcome =
        withContext(Dispatchers.IO) {
            val cleanCurrent = normalizeVersion(currentVersion)
            try {
                val req = Request.Builder()
                    .url(LATEST_RELEASE_API)
                    .header("User-Agent", "NiobeCompanion/$cleanCurrent")
                    .header("Accept", "application/vnd.github+json")
                    .get()
                    .build()

                http.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) {
                        val msg = if (resp.code == 404) {
                            "Опубликованных релизов пока нет"
                        } else {
                            "GitHub HTTP ${resp.code}"
                        }
                        return@withContext UpdateCheckOutcome(false, cleanCurrent, cleanCurrent, error = msg)
                    }

                    val bodyStr = resp.body?.string().orEmpty()
                    val root = SyncJson.json.parseToJsonElement(bodyStr).jsonObject
                    val tagName = root["tag_name"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    val latest = normalizeVersion(tagName)
                    val notes = root["body"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
                    val assets = root["assets"]?.jsonArray ?: return@withContext UpdateCheckOutcome(
                        false, cleanCurrent, latest, error = "В релизе нет файлов"
                    )

                    var apkUrl: String? = null
                    var apkName = "NiobeCompanion-android.apk"
                    var checksumsUrl: String? = null

                    for (el in assets) {
                        val obj = el.jsonObject
                        val name = obj["name"]?.jsonPrimitive?.contentOrNull.orEmpty()
                        val dlUrl = obj["browser_download_url"]?.jsonPrimitive?.contentOrNull.orEmpty()
                        if (name.equals("checksums.txt", ignoreCase = true)) {
                            checksumsUrl = dlUrl
                        } else if (name.endsWith(".apk", ignoreCase = true)) {
                            if (name.contains("NiobeCompanion", ignoreCase = true) || apkUrl == null) {
                                apkUrl = dlUrl
                                apkName = name
                            }
                        }
                    }

                    val isNewer = latest.isNotEmpty() && compareSemVer(latest, cleanCurrent) > 0
                    if (!isNewer) {
                        return@withContext UpdateCheckOutcome(false, cleanCurrent, latest.ifEmpty { cleanCurrent })
                    }

                    if (apkUrl.isNullOrBlank()) {
                        return@withContext UpdateCheckOutcome(
                            false, cleanCurrent, latest, error = "В релизе v$latest не найден APK"
                        )
                    }

                    val info = UpdateInfo(
                        version = latest,
                        tagName = tagName,
                        releaseNotes = notes,
                        apkUrl = apkUrl,
                        apkName = apkName,
                        checksumsUrl = checksumsUrl
                    )
                    UpdateCheckOutcome(true, cleanCurrent, latest, info = info)
                }
            } catch (ex: Throwable) {
                UpdateCheckOutcome(
                    false,
                    cleanCurrent,
                    cleanCurrent,
                    error = (ex.message ?: ex.javaClass.simpleName).take(80)
                )
            }
        }

    suspend fun downloadAndInstall(
        context: Context,
        info: UpdateInfo,
        onProgress: (Float) -> Unit
    ): String? = withContext(Dispatchers.IO) {
        try {
            if (!context.packageManager.canRequestPackageInstalls()) {
                withContext(Dispatchers.Main) {
                    val intent = Intent(
                        Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                        Uri.parse("package:${context.packageName}")
                    ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    context.startActivity(intent)
                }
                return@withContext "Разрешите установку из Niobe в настройках и нажмите «Обновить» снова"
            }

            val expectedSha = fetchExpectedSha256(info.checksumsUrl, info.apkName)
            val updatesDir = File(context.cacheDir, "updates").apply { mkdirs() }
            val apkFile = File(updatesDir, "NiobeCompanion-update.apk")
            val tmpFile = File(updatesDir, "NiobeCompanion-update.apk.part")

            val req = Request.Builder()
                .url(info.apkUrl)
                .header("User-Agent", "NiobeCompanion/${BuildConfig.VERSION_NAME}")
                .get()
                .build()

            http.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    return@withContext "Ошибка загрузки APK (HTTP ${resp.code})"
                }
                val body = resp.body ?: return@withContext "Пустой ответ сервера"
                val total = body.contentLength()
                val sha = MessageDigest.getInstance("SHA-256")

                FileOutputStream(tmpFile).use { fos ->
                    body.byteStream().use { input ->
                        val buf = ByteArray(64 * 1024)
                        var readTotal = 0L
                        while (true) {
                            val read = input.read(buf)
                            if (read <= 0) break
                            sha.update(buf, 0, read)
                            fos.write(buf, 0, read)
                            readTotal += read
                            if (total > 0) {
                                onProgress((readTotal.toFloat() / total).coerceIn(0f, 1f))
                            }
                        }
                    }
                }

                val actualSha = sha.digest().joinToString("") { "%02x".format(it) }
                if (!expectedSha.isNullOrBlank() && !expectedSha.equals(actualSha, ignoreCase = true)) {
                    tmpFile.delete()
                    return@withContext "Контрольная сумма SHA-256 не совпала"
                }

                if (apkFile.exists()) apkFile.delete()
                tmpFile.renameTo(apkFile)
            }

            withContext(Dispatchers.Main) {
                val uri = FileProvider.getUriForFile(
                    context,
                    "${context.packageName}.fileprovider",
                    apkFile
                )
                val installIntent = Intent(Intent.ACTION_VIEW).apply {
                    setDataAndType(uri, "application/vnd.android.package-archive")
                    addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
                }
                context.startActivity(installIntent)
            }
            null
        } catch (ex: Throwable) {
            (ex.message ?: ex.javaClass.simpleName).take(90)
        }
    }

    private fun fetchExpectedSha256(checksumsUrl: String?, targetFileName: String): String? {
        if (checksumsUrl.isNullOrBlank()) return null
        return try {
            val req = Request.Builder().url(checksumsUrl).get().build()
            http.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return null
                val lines = resp.body?.string()?.lineSequence() ?: return null
                for (line in lines) {
                    val parts = line.trim().split(Regex("\\s+"))
                    if (parts.size >= 2) {
                        val fileName = parts.last().substringAfterLast('/')
                        if (fileName.equals(targetFileName, ignoreCase = true)) {
                            return parts.first()
                        }
                    }
                }
                null
            }
        } catch (_: Throwable) {
            null
        }
    }

    private fun normalizeVersion(raw: String): String =
        raw.trim().removePrefix("v").removePrefix("V").substringBefore('+').substringBefore('-')

    private fun compareSemVer(a: String, b: String): Int {
        val pa = a.split('.').map { it.toIntOrNull() ?: 0 }
        val pb = b.split('.').map { it.toIntOrNull() ?: 0 }
        val maxLen = maxOf(pa.size, pb.size)
        for (i in 0 until maxLen) {
            val va = pa.getOrElse(i) { 0 }
            val vb = pb.getOrElse(i) { 0 }
            if (va != vb) return va.compareTo(vb)
        }
        return 0
    }
}
