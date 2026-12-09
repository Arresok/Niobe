package com.niobe.companion.sync

import com.niobe.companion.protocol.SyncJson
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException

@Serializable
data class DiscoveredPc(
    val deviceName: String = "",
    val localUrl: String = "",
    val port: Int = 7890,
    val version: String = ""
)

object LanDiscovery {
    private const val UDP_PORT = 7891
    private val PROBE_BYTES = "NIOBE_DISCOVER_V1".toByteArray(Charsets.UTF_8)

    suspend fun discoverPcs(timeoutMs: Int = 1200): List<DiscoveredPc> = withContext(Dispatchers.IO) {
        val found = linkedMapOf<String, DiscoveredPc>()
        var socket: DatagramSocket? = null
        try {
            socket = DatagramSocket().apply {
                broadcast = true
                soTimeout = 300
            }

            val targets = linkedSetOf<InetAddress>()
            try {
                targets.add(InetAddress.getByName("255.255.255.255"))
            } catch (_: Throwable) {
            }

            try {
                val interfaces = NetworkInterface.getNetworkInterfaces()
                if (interfaces != null) {
                    for (ni in interfaces) {
                        if (!ni.isUp || ni.isLoopback) continue
                        for (addr in ni.interfaceAddresses) {
                            val bc = addr.broadcast
                            if (bc is Inet4Address) {
                                targets.add(bc)
                            }
                        }
                    }
                }
            } catch (_: Throwable) {
            }

            for (addr in targets) {
                try {
                    val pkt = DatagramPacket(PROBE_BYTES, PROBE_BYTES.size, addr, UDP_PORT)
                    socket.send(pkt)
                } catch (_: Throwable) {
                }
            }

            val deadline = System.currentTimeMillis() + timeoutMs
            val recvBuf = ByteArray(4096)
            while (System.currentTimeMillis() < deadline) {
                try {
                    val packet = DatagramPacket(recvBuf, recvBuf.size)
                    socket.receive(packet)
                    val json = String(packet.data, 0, packet.length, Charsets.UTF_8).trim()
                    val pc = SyncJson.json.decodeFromString<DiscoveredPc>(json)
                    if (pc.localUrl.isNotBlank()) {
                        found[pc.localUrl] = pc
                    }
                } catch (_: SocketTimeoutException) {
                } catch (_: Throwable) {
                }
            }
        } catch (_: Throwable) {
        } finally {
            try {
                socket?.close()
            } catch (_: Throwable) {
            }
        }

        found.values.toList()
    }
}
