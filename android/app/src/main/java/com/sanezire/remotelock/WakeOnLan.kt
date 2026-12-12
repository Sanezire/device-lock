package com.sanezire.remotelock

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress

/** Sends wake-on-LAN "magic packets" on the local network. Works only on the laptop's own Wi-Fi or LAN. */
object WakeOnLan {
    fun send(macs: List<String>, lanHosts: List<String>) {
        // Everyone on the network, plus each saved home subnet's broadcast address (assuming the usual /24).
        val targets = (listOf("255.255.255.255") + lanHosts.filter { it.count { c -> c == '.' } == 3 && !it.startsWith("100.") }
            .map { it.substringBeforeLast('.') + ".255" }).distinct()
        DatagramSocket().use { socket ->
            socket.broadcast = true
            for (mac in macs) {
                val bytes = mac.split(':').map { it.toInt(16).toByte() }
                if (bytes.size != 6) continue
                val packet = ByteArray(6) { 0xFF.toByte() } + List(16) { bytes }.flatten()
                for (target in targets) for (port in listOf(9, 7)) {
                    runCatching { socket.send(DatagramPacket(packet, packet.size, InetAddress.getByName(target), port)) }
                }
            }
        }
    }
}
