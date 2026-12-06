package com.niobe.companion.ui

import android.app.Activity
import android.os.Bundle
import android.widget.Toast
import com.niobe.companion.sync.NiobeSyncClient

class ClipboardSendActivity : Activity() {
    private var handled = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || handled) return
        handled = true

        val msg = NiobeSyncClient.getInstance(applicationContext).sendCurrentClipboard(this)
        Toast.makeText(applicationContext, msg, Toast.LENGTH_SHORT).show()
        finish()
        overridePendingTransition(0, 0)
    }
}
