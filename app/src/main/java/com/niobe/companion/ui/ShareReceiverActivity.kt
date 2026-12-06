package com.niobe.companion.ui

import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.lifecycleScope
import com.niobe.companion.service.NiobeForegroundService
import com.niobe.companion.sync.NiobeSyncClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class ShareReceiverActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val client = NiobeSyncClient.getInstance(applicationContext)
        if (client.settingsStore.current.syncEnabled) {
            NiobeForegroundService.start(this)
        }

        setContent {
            val syncState by client.state.collectAsState()
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color(0xFF0A0A0E)),
                contentAlignment = Alignment.Center
            ) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(24.dp)
                        .background(Color(0xFF14141A), RoundedCornerShape(20.dp))
                        .border(1.dp, Color(0xFF282834), RoundedCornerShape(20.dp))
                        .padding(20.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    Text(
                        text = "Отправка в Niobe",
                        color = Color.White,
                        fontSize = 18.sp,
                        fontWeight = FontWeight.Bold
                    )
                    Text(
                        text = syncState.transferLabel ?: syncState.statusText,
                        color = Color(0xFFB4B4C6),
                        fontSize = 13.sp
                    )
                    val p = syncState.transferProgress
                    if (p != null) {
                        LinearProgressIndicator(
                            progress = { p },
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(6.dp),
                            color = Color(0xFF8EA2FF),
                            trackColor = Color(0xFF242430)
                        )
                    } else {
                        Spacer(modifier = Modifier.height(6.dp))
                        LinearProgressIndicator(
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(4.dp),
                            color = Color(0xFF8EA2FF),
                            trackColor = Color(0xFF242430)
                        )
                    }
                }
            }
        }

        handleShareIntent(intent, client)
    }

    private fun handleShareIntent(intent: Intent?, client: NiobeSyncClient) {
        if (intent == null) {
            finish()
            return
        }

        val uris = mutableListOf<Uri>()
        when (intent.action) {
            Intent.ACTION_SEND -> {
                getParcelableUri(intent)?.let { uris.add(it) }
            }

            Intent.ACTION_SEND_MULTIPLE -> {
                uris.addAll(getParcelableUriList(intent))
            }
        }

        val sharedText = intent.getStringExtra(Intent.EXTRA_TEXT)

        lifecycleScope.launch(Dispatchers.IO) {
            if (uris.isNotEmpty()) {
                var okCount = 0
                for (uri in uris) {
                    if (client.sendFileUri(uri)) {
                        okCount++
                    }
                }
                withContext(Dispatchers.Main) {
                    val msg = if (okCount > 0) {
                        "Отправлено файлов в DropTray: $okCount"
                    } else {
                        "Не удалось отправить (проверьте подключение)"
                    }
                    Toast.makeText(applicationContext, msg, Toast.LENGTH_SHORT).show()
                    finish()
                }
            } else if (!sharedText.isNullOrBlank()) {
                val ok = client.sendClipboardText(sharedText)
                withContext(Dispatchers.Main) {
                    val msg = if (ok) "Текст отправлен в буфер ПК" else "Нет подключения к серверу"
                    Toast.makeText(applicationContext, msg, Toast.LENGTH_SHORT).show()
                    finish()
                }
            } else {
                withContext(Dispatchers.Main) {
                    Toast.makeText(applicationContext, "Нет данных для отправки", Toast.LENGTH_SHORT).show()
                    finish()
                }
            }
        }
    }

    private fun getParcelableUri(intent: Intent): Uri? {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
        } else {
            @Suppress("DEPRECATION")
            intent.getParcelableExtra(Intent.EXTRA_STREAM)
        }
    }

    private fun getParcelableUriList(intent: Intent): List<Uri> {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
        } else {
            @Suppress("DEPRECATION")
            intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM).orEmpty()
        }
    }
}
