package com.niobe.companion.ui

import android.app.Activity
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.widget.Toast
import com.niobe.companion.sync.NiobeSyncClient

class ProcessTextClipboardActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val selectedText = intent?.getCharSequenceExtra(Intent.EXTRA_PROCESS_TEXT)?.toString().orEmpty()
        if (selectedText.isNotBlank()) {
            try {
                val cm = getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
                cm?.setPrimaryClip(ClipData.newPlainText("Niobe", selectedText))
            } catch (_: Throwable) {
            }

            val sent = NiobeSyncClient.getInstance(applicationContext).sendClipboardText(selectedText, force = true)
            Toast.makeText(
                applicationContext,
                if (sent) "Скопировано на ПК" else "Скопировано (ПК не в сети)",
                Toast.LENGTH_SHORT
            ).show()
        }

        finish()
        overridePendingTransition(0, 0)
    }
}
