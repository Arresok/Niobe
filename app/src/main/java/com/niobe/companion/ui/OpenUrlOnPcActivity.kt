package com.niobe.companion.ui

import android.app.Activity
import android.content.Intent
import android.os.Bundle
import android.widget.Toast
import com.niobe.companion.sync.NiobeSyncClient

class OpenUrlOnPcActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val raw = intent?.getStringExtra(Intent.EXTRA_TEXT).orEmpty()
        val url = NiobeSyncClient.extractHttpUrl(raw)
        val msg = when {
            url == null -> "Ссылка в тексте не найдена"
            NiobeSyncClient.getInstance(applicationContext).sendOpenUrl(url) -> "Ссылка открывается на ПК"
            else -> "ПК не в сети"
        }
        Toast.makeText(applicationContext, msg, Toast.LENGTH_SHORT).show()
        finish()
        overridePendingTransition(0, 0)
    }
}
