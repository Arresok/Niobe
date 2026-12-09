package com.niobe.companion.sync

import android.util.Base64
import com.niobe.companion.protocol.PairingQrPayload
import com.niobe.companion.protocol.SyncCrypto
import com.niobe.companion.protocol.SyncJson
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.spec.ECGenParameterSpec
import java.security.spec.X509EncodedKeySpec
import java.util.concurrent.TimeUnit
import javax.crypto.KeyAgreement

sealed class PairingResult {
    data class Approved(val payload: PairingQrPayload) : PairingResult()
    data object Rejected : PairingResult()
    data object Expired : PairingResult()
    data class Error(val message: String) : PairingResult()
}

@Serializable
private data class PairRequestBody(
    val deviceName: String,
    val platform: String = "android",
    val clientPublicKey: String
)

@Serializable
private data class PairRequestResponse(
    val requestId: String = "",
    val pcName: String = "",
    val serverPublicKey: String = "",
    val expiresInSeconds: Int = 60
)

@Serializable
private data class PairStatusResponse(
    val status: String = "",
    val encryptedConfig: String? = null
)

object LanPairingClient {
    private val jsonMediaType = "application/json; charset=utf-8".toMediaType()

    private val pairHttp = OkHttpClient.Builder()
        .connectTimeout(4, TimeUnit.SECONDS)
        .readTimeout(5, TimeUnit.SECONDS)
        .writeTimeout(5, TimeUnit.SECONDS)
        .build()

    private val authProbeHttp = OkHttpClient.Builder()
        .connectTimeout(800, TimeUnit.MILLISECONDS)
        .readTimeout(800, TimeUnit.MILLISECONDS)
        .build()

    suspend fun probeAuth(localUrl: String, syncSecret: String): Boolean = withContext(Dispatchers.IO) {
        val base = localUrl.trim().trimEnd('/')
        val secret = syncSecret.trim()
        if (base.isBlank() || secret.isBlank()) return@withContext false

        try {
            val authKey = SyncCrypto.computeAuthKey(secret)
            val req = Request.Builder()
                .url("$base/api/devices")
                .header("X-Niobe-Key", authKey)
                .get()
                .build()
            authProbeHttp.newCall(req).execute().use { resp ->
                resp.isSuccessful
            }
        } catch (_: Throwable) {
            false
        }
    }

    suspend fun pairWithPc(
        pc: DiscoveredPc,
        myDeviceName: String,
        onCodeReady: (String) -> Unit
    ): PairingResult = withContext(Dispatchers.IO) {
        val baseUrl = pc.localUrl.trim().trimEnd('/')
        if (baseUrl.isBlank()) {
            return@withContext PairingResult.Error("Некорректный адрес ПК")
        }

        val keyGen = KeyPairGenerator.getInstance("EC").apply {
            initialize(ECGenParameterSpec("secp256r1"))
        }
        val keyPair = keyGen.generateKeyPair()
        val clientPubB64 = Base64.encodeToString(keyPair.public.encoded, Base64.NO_WRAP)

        val bodyJson = SyncJson.json.encodeToString(
            PairRequestBody(
                deviceName = myDeviceName.ifBlank { "Android" },
                platform = "android",
                clientPublicKey = clientPubB64
            )
        )

        val startReq = Request.Builder()
            .url("$baseUrl/pair/request")
            .post(bodyJson.toRequestBody(jsonMediaType))
            .build()

        val startResp = try {
            pairHttp.newCall(startReq).execute().use { resp ->
                when {
                    resp.code == 429 -> return@withContext PairingResult.Error("Слишком много запросов на ПК, попробуйте через минуту")
                    resp.code == 503 -> return@withContext PairingResult.Error("На ПК не включена синхронизация Niobe")
                    !resp.isSuccessful -> return@withContext PairingResult.Error("ПК отклонил запрос (HTTP ${resp.code})")
                    else -> {
                        val raw = resp.body?.string().orEmpty()
                        SyncJson.json.decodeFromString<PairRequestResponse>(raw)
                    }
                }
            }
        } catch (ex: Throwable) {
            return@withContext PairingResult.Error("Нет ответа от ${pc.deviceName.ifBlank { baseUrl }}")
        }

        if (startResp.requestId.isBlank() || startResp.serverPublicKey.isBlank()) {
            return@withContext PairingResult.Error("ПК вернул неполный ответ сопряжения")
        }

        val pairingKeyHex: String
        val formattedCode: String
        try {
            val serverPubBytes = Base64.decode(startResp.serverPublicKey.trim(), Base64.DEFAULT)
            val canonicalServerPubB64 = Base64.encodeToString(serverPubBytes, Base64.NO_WRAP)
            val serverPubKey = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(serverPubBytes))

            val ka = KeyAgreement.getInstance("ECDH")
            ka.init(keyPair.private)
            ka.doPhase(serverPubKey, true)
            val sharedSecretZ = ka.generateSecret()

            try {
                val pairInput = "niobe-pair-v1:".toByteArray(Charsets.UTF_8) +
                    sharedSecretZ +
                    ":${startResp.requestId}".toByteArray(Charsets.UTF_8)
                pairingKeyHex = sha256(pairInput).joinToString("") { "%02x".format(it) }

                val sasInput = "niobe-sas-v1:".toByteArray(Charsets.UTF_8) +
                    sharedSecretZ +
                    ":${startResp.requestId}:$clientPubB64:$canonicalServerPubB64".toByteArray(Charsets.UTF_8)
                val sasHash = sha256(sasInput)
                val sasVal = ((sasHash[0].toInt() and 0x7F) shl 24) or
                    ((sasHash[1].toInt() and 0xFF) shl 16) or
                    ((sasHash[2].toInt() and 0xFF) shl 8) or
                    (sasHash[3].toInt() and 0xFF)
                val rawCode = (sasVal % 1_000_000).toString().padStart(6, '0')
                formattedCode = "${rawCode.substring(0, 3)} ${rawCode.substring(3)}"
            } finally {
                sharedSecretZ.fill(0)
            }
        } catch (_: Throwable) {
            return@withContext PairingResult.Error("Ошибка шифрования при сопряжении")
        }

        withContext(Dispatchers.Main) {
            onCodeReady(formattedCode)
        }

        val maxChecks = (startResp.expiresInSeconds.coerceIn(15, 120)) + 10
        repeat(maxChecks) {
            currentCoroutineContext().ensureActive()
            delay(1000L)
            currentCoroutineContext().ensureActive()

            try {
                val statusReq = Request.Builder()
                    .url("$baseUrl/pair/status?id=${startResp.requestId}")
                    .get()
                    .build()

                pairHttp.newCall(statusReq).execute().use { resp ->
                    if (!resp.isSuccessful) return@use
                    val parsed = SyncJson.json.decodeFromString<PairStatusResponse>(resp.body?.string().orEmpty())
                    when (parsed.status.lowercase()) {
                        "approved" -> {
                            val enc = parsed.encryptedConfig.orEmpty()
                            val plain = SyncCrypto.tryDecryptString(enc, pairingKeyHex)
                                ?: return@withContext PairingResult.Error("Не удалось расшифровать ключ от ПК")
                            val cfgPayload = SyncJson.json.decodeFromString<PairingQrPayload>(plain)
                            val resolved = if (cfgPayload.localServerUrl.isBlank()) {
                                cfgPayload.copy(localServerUrl = baseUrl)
                            } else {
                                cfgPayload
                            }
                            return@withContext PairingResult.Approved(resolved)
                        }

                        "rejected" -> return@withContext PairingResult.Rejected
                        "expired" -> return@withContext PairingResult.Expired
                    }
                }
            } catch (_: Throwable) {
            }
        }

        PairingResult.Expired
    }

    private fun sha256(bytes: ByteArray): ByteArray =
        MessageDigest.getInstance("SHA-256").digest(bytes)
}
