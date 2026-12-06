package com.niobe.companion.protocol

import android.util.Base64
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

object SyncCrypto {
    private const val NONCE_SIZE = 12
    private const val TAG_SIZE = 16
    private val secureRandom = SecureRandom()

    private val otpKeywordRegex = Regex(
        "(код|code|otp|парол|подтвержд|verify|pin|sms|вход|авториз|однораз|security|confirm|пароль)",
        RegexOption.IGNORE_CASE
    )
    private val otpDigitsRegex = Regex("(?<!\\d)(\\d{4,8})(?!\\d)")

    fun sha256Hex(input: String): String =
        sha256Hex(input.toByteArray(Charsets.UTF_8))

    fun sha256Hex(bytes: ByteArray): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(bytes)
        return digest.joinToString("") { "%02x".format(it) }
    }

    fun computeAuthKey(syncSecret: String): String =
        sha256Hex("niobe-auth-v1:$syncSecret")

    private fun deriveAesKey(syncSecret: String): SecretKeySpec {
        val keyBytes = MessageDigest.getInstance("SHA-256")
            .digest("niobe-e2ee-v1:$syncSecret".toByteArray(Charsets.UTF_8))
        return SecretKeySpec(keyBytes, "AES")
    }

    fun encryptString(plaintext: String, syncSecret: String): String {
        val key = deriveAesKey(syncSecret)
        val plainBytes = plaintext.toByteArray(Charsets.UTF_8)
        val nonce = ByteArray(NONCE_SIZE).also { secureRandom.nextBytes(it) }

        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(TAG_SIZE * 8, nonce))
        // Java AES-GCM returns [ciphertext][16B tag]; .NET AesGcm expects [12B nonce][16B tag][ciphertext]
        val cipherAndTag = cipher.doFinal(plainBytes)
        val cipherLen = cipherAndTag.size - TAG_SIZE

        val out = ByteArray(NONCE_SIZE + TAG_SIZE + cipherLen)
        System.arraycopy(nonce, 0, out, 0, NONCE_SIZE)
        System.arraycopy(cipherAndTag, cipherLen, out, NONCE_SIZE, TAG_SIZE)
        System.arraycopy(cipherAndTag, 0, out, NONCE_SIZE + TAG_SIZE, cipherLen)
        return Base64.encodeToString(out, Base64.NO_WRAP)
    }

    fun tryDecryptString(cipherBase64: String, syncSecret: String): String? {
        if (cipherBase64.isBlank() || syncSecret.isBlank()) return null
        return try {
            val raw = Base64.decode(cipherBase64, Base64.DEFAULT)
            if (raw.size < NONCE_SIZE + TAG_SIZE) return null

            val cipherLen = raw.size - NONCE_SIZE - TAG_SIZE
            val nonce = raw.copyOfRange(0, NONCE_SIZE)
            val cipherAndTag = ByteArray(cipherLen + TAG_SIZE)
            System.arraycopy(raw, NONCE_SIZE + TAG_SIZE, cipherAndTag, 0, cipherLen)
            System.arraycopy(raw, NONCE_SIZE, cipherAndTag, cipherLen, TAG_SIZE)

            val key = deriveAesKey(syncSecret)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(TAG_SIZE * 8, nonce))
            String(cipher.doFinal(cipherAndTag), Charsets.UTF_8)
        } catch (_: Throwable) {
            null
        }
    }

    fun extractOtpCode(title: String?, body: String?): String? {
        val combined = "${title.orEmpty()} ${body.orEmpty()}".trim()
        if (combined.isEmpty()) return null

        val hasKeyword = otpKeywordRegex.containsMatchIn(combined)
        val isShortSnippet = combined.length <= 24
        if (!hasKeyword && !isShortSnippet) return null

        for (match in otpDigitsRegex.findAll(combined)) {
            val candidate = match.groupValues[1]
            if (candidate.length == 4) {
                val year = candidate.toIntOrNull()
                if (year != null && year in 1900..2099) {
                    val explicit = Regex(
                        "\\b(код|code|otp|pin)\\b\\s*[:\\-]?\\s*$candidate",
                        RegexOption.IGNORE_CASE
                    )
                    if (!hasKeyword || !explicit.containsMatchIn(combined)) {
                        continue
                    }
                }
            }
            return candidate
        }
        return null
    }
}
