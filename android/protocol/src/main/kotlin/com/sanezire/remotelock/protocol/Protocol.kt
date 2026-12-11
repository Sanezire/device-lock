package com.sanezire.remotelock.protocol

import java.net.URLDecoder
import java.util.Base64

/** Mirror of the C# `Protocol` class. Keep both in step with protocol/vectors.json. */
object Protocol {
    const val VERSION = 1
    const val PATH = "/ws"
    const val SERVICE_TYPE = "_remotelock._tcp"

    fun authPayload(nonce: String, fingerprint: String, deviceId: String) =
        "remotelock/1|auth|$nonce|$fingerprint|$deviceId"

    fun pairPayload(nonce: String, fingerprint: String, token: String, publicKey: String) =
        "remotelock/1|pair|$nonce|$fingerprint|$token|$publicKey"

    fun commandPayload(nonce: String, seq: Long, command: String) =
        "remotelock/1|command|$nonce|$seq|$command"

    /** A command with a body (JSON or an id): the signature covers the exact body text. */
    fun requestPayload(nonce: String, seq: Long, command: String, body: String?) =
        if (body == null) commandPayload(nonce, seq, command) else "${commandPayload(nonce, seq, command)}|$body"

    fun base64Url(bytes: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
}

/** The contents of the laptop's pairing QR code. */
data class PairingInfo(
    val laptopId: String,
    val laptopName: String,
    val hosts: List<String>,
    val port: Int,
    val fingerprint: String,
    val token: String,
) {
    companion object {
        private const val PREFIX = "remotelock://pair?"
        private val safe = Regex("[A-Za-z0-9_-]+")

        /** Returns null for anything that is not a well formed RemoteLock code. */
        fun parse(text: String): PairingInfo? {
            if (!text.startsWith(PREFIX)) return null
            return runCatching {
                val fields = text.removePrefix(PREFIX).split('&').associate {
                    val (key, value) = it.split('=', limit = 2)
                    key to URLDecoder.decode(value, "UTF-8")
                }
                require(fields["v"] == Protocol.VERSION.toString())
                val hosts = fields.getValue("h").split(',').filter(::isLocalIpv4)
                val port = fields.getValue("p").toInt()
                val info = PairingInfo(
                    fields.getValue("id"), fields.getValue("n").take(60), hosts, port,
                    fields.getValue("fp"), fields.getValue("t"),
                )
                require(hosts.isNotEmpty() && port in 1..65535)
                require(safe.matches(info.fingerprint) && safe.matches(info.token) && safe.matches(info.laptopId))
                info
            }.getOrNull()
        }

        /** The app only ever talks to private network addresses or the owner's Tailscale network. */
        fun isLocalIpv4(host: String): Boolean {
            val parts = host.split('.').map { it.toIntOrNull() ?: -1 }
            if (parts.size != 4 || parts.any { it !in 0..255 }) return false
            val (a, b) = parts
            return a == 10 || a == 127 || (a == 172 && b in 16..31) || (a == 192 && b == 168) || (a == 169 && b == 254) ||
                isTailnet(host)
        }

        /** Tailscale's range, 100.64.0.0/10: reachable from any network while Tailscale is on. */
        fun isTailnet(host: String): Boolean {
            val parts = host.split('.').map { it.toIntOrNull() ?: -1 }
            return parts.size == 4 && parts[0] == 100 && parts[1] in 64..127 && parts.drop(2).all { it in 0..255 }
        }
    }
}
