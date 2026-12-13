package com.sanezire.remotelock.protocol

import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.Timer
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager
import kotlin.concurrent.timer

/** The phone's identity. On Android the private key never leaves the Keystore. */
interface DeviceKey {
    /** SubjectPublicKeyInfo of a P-256 key. */
    val publicKey: ByteArray
    /** SHA256withECDSA, DER encoded. */
    fun sign(data: ByteArray): ByteArray
}

sealed interface Credential {
    data class NewPairing(val token: String, val deviceName: String) : Credential
    data class Paired(val deviceId: String) : Credential
}

data class LockStatus(val locked: Boolean, val windowsLocked: Boolean)

data class PhoneEntry(val id: String, val name: String, val online: Boolean, val lastSeen: String?, val you: Boolean)

/** What the laptop lets a paired phone see and change. Password and pairing stay on the laptop. */
data class LaptopSettings(
    val ownerName: String,
    val message: String,
    val background: String,
    val hasPicture: Boolean,
    val intro: Boolean,
    val outro: Boolean,
    val sound: Boolean,
    /** Null when the laptop can't change it. */
    val startWithWindows: Boolean?,
    val network: String,
    val phones: List<PhoneEntry>,
    /** Live view and talk is allowed. */
    val call: Boolean = true,
    /** Lock after this many idle minutes; 0 is off. */
    val autoLockMinutes: Int = 0,
    /** "HH:mm" daily lock time, or null. */
    val autoLockAt: String? = null,
    /** The note showing on the lock screen, if any. */
    val phoneMessage: String? = null,
    /** When it was shown, ISO 8601. */
    val phoneMessageAt: String? = null,
    /** Remote control from live view's screen mode is allowed. */
    val control: Boolean = true,
    /** Where the laptop shows its live view indicator. */
    val indicatorCorner: String = "top-right",
    /** A webcam photo on the third wrong password of a lock. */
    val photo: Boolean = false,
    /** A message kept at the top of the laptop's screen, if any. */
    val screenMessage: String? = null,
    /** The unlock overlay's line, or null for "Welcome back, name". */
    val outroText: String? = null,
) {
    companion object {
        fun parse(o: JSONObject): LaptopSettings {
            val phones = o.optJSONArray("phones")
            return LaptopSettings(
                o.getString("ownerName"), o.getString("message"), o.getString("background"), o.optBoolean("hasPicture"),
                o.getBoolean("intro"), o.getBoolean("outro"), o.getBoolean("sound"),
                if (o.has("startWithWindows") && !o.isNull("startWithWindows")) o.getBoolean("startWithWindows") else null,
                o.optString("network"),
                (0 until (phones?.length() ?: 0)).map { i ->
                    val p = phones!!.getJSONObject(i)
                    PhoneEntry(p.getString("id"), p.getString("name"), p.optBoolean("online"),
                        if (p.has("lastSeen") && !p.isNull("lastSeen")) p.getString("lastSeen") else null, p.optBoolean("you"))
                },
                o.optBoolean("call", true),
                o.optInt("autoLockMinutes", 0),
                if (o.has("autoLockAt") && !o.isNull("autoLockAt")) o.getString("autoLockAt") else null,
                if (o.has("phoneMessage") && !o.isNull("phoneMessage")) o.getString("phoneMessage") else null,
                if (o.has("phoneMessageAt") && !o.isNull("phoneMessageAt")) o.getString("phoneMessageAt") else null,
                o.optBoolean("control", true),
                o.optString("indicatorCorner", "top-right"),
                o.optBoolean("photo", false),
                if (o.has("screenMessage") && !o.isNull("screenMessage")) o.getString("screenMessage") else null,
                if (o.has("outroText") && !o.isNull("outroText")) o.getString("outroText") else null,
            )
        }
    }
}

/** One line of the laptop's history. [kind] is locked, unlocked, failed, call or alert. */
data class ActivityEntry(
    val id: Long, val at: String, val kind: String, val text: String, val detail: String?, val count: Int,
    /** Id of a wrong-password photo kept on the laptop, if one was taken. */
    val photo: String? = null,
) {
    companion object {
        fun parse(o: JSONObject) = ActivityEntry(
            o.getLong("id"), o.getString("at"), o.getString("kind"), o.getString("text"),
            if (o.has("detail") && !o.isNull("detail")) o.getString("detail") else null, o.optInt("count", 1),
            if (o.has("photo") && !o.isNull("photo")) o.getString("photo") else null,
        )
    }
}

/** What's playing on the laptop and its main volume. */
data class MediaInfo(
    val app: String?, val title: String?, val artist: String?, val playing: Boolean,
    val canPrevious: Boolean, val canNext: Boolean, val volume: Int, val muted: Boolean, val coverId: String?,
) {
    companion object {
        fun parse(o: org.json.JSONObject): MediaInfo {
            fun text(name: String) = if (o.isNull(name)) null else o.optString(name).takeIf { it.isNotEmpty() }
            return MediaInfo(text("app"), text("title"), text("artist"), o.optBoolean("playing"),
                o.optBoolean("canPrevious"), o.optBoolean("canNext"), o.optInt("volume"), o.optBoolean("muted"), text("coverId"))
        }
    }
}

/** Battery (null without one), network name, seconds since start, and free/total bytes on the system drive. */
data class LaptopStats(
    val battery: Int?, val charging: Boolean, val network: String?, val uptimeSeconds: Long, val diskFree: Long?, val diskTotal: Long?,
)

/** A file or folder in the laptop's Downloads, Desktop or Documents. */
data class RemoteFile(val name: String, val folder: Boolean, val size: Long, val modified: String)

sealed interface Event {
    /** [hosts] are the laptop's current addresses (Wi-Fi and Tailscale), when it sends them. */
    data class Ready(
        val deviceId: String, val laptopName: String, val status: LockStatus, val hosts: List<String> = emptyList(),
        /** Hardware addresses for waking the laptop with a wake-on-LAN packet. */
        val macs: List<String> = emptyList(),
    ) : Event
    data class Status(val status: LockStatus) : Event
    data class Result(val seq: Long, val ok: Boolean, val error: String?) : Event
    data class Settings(val seq: Long, val settings: LaptopSettings) : Event
    data class Activity(val seq: Long, val entries: List<ActivityEntry>) : Event
    /** Something new happened on the laptop (pushed as it happens, for alerts). */
    data class ActivityAdded(val entry: ActivityEntry) : Event
    /** A wrong-password photo (JPEG) fetched from the laptop. */
    class Photo(val seq: Long, val id: String, val jpeg: ByteArray) : Event
    data class CallAnswer(val seq: Long, val sdp: String) : Event
    /** JSON {candidate, sdpMid, sdpMLineIndex} from the laptop. */
    data class CallIce(val candidate: String) : Event
    data class CallEnded(val reason: String) : Event
    /** The find alarm started or stopped; [since] is when it started (ISO time). */
    data class Alarm(val ringing: Boolean, val since: String?) : Event
    /** [cover] is a JPEG, sent only when it changed. */
    class Media(val seq: Long, val media: MediaInfo, val cover: ByteArray?) : Event
    data class Stats(val seq: Long, val stats: LaptopStats) : Event
    class Screenshot(val seq: Long, val jpeg: ByteArray, val width: Int, val height: Int, val at: String) : Event
    data class FileList(val seq: Long, val root: String, val path: String, val entries: List<RemoteFile>, val more: Boolean) : Event
    data class FileDown(val seq: Long, val id: String, val name: String, val size: Long) : Event
    class FileData(val id: String, val offset: Long, val data: ByteArray) : Event
    data class FileDone(val id: String, val sha256: String) : Event
    data class FileAck(val id: String, val received: Long) : Event
    data class FileError(val id: String, val error: String) : Event
    /** The laptop refused this phone; retrying will not help. */
    data class Rejected(val code: String, val message: String) : Event
    /** Always the last event. */
    data class Closed(val reason: String?) : Event
}

/** One WebSocket connection to the laptop. */
class LockClient(
    host: String,
    port: Int,
    private val fingerprint: String,
    private val credential: Credential,
    private val key: DeviceKey,
    private val onEvent: (Event) -> Unit,
) {
    private val sequence = AtomicLong()
    private val finished = AtomicBoolean()
    @Volatile private var nonce: String? = null
    @Volatile private var ready = false
    private var heartbeat: Timer? = null
    private val http = pinnedClient(fingerprint)
    private val socket: WebSocket = http.newWebSocket(
        Request.Builder().url("https://$host:$port${Protocol.PATH}").build(), Listener(),
    )

    /** Returns the sequence number to match against [Event.Result], or null when not connected. */
    fun send(command: String, body: String? = null, beforeSend: (Long) -> Unit = {}): Long? {
        val challenge = nonce
        if (!ready || challenge == null) return null
        // Numbers must arrive in increasing order, so numbering and sending happen together.
        synchronized(sequence) {
            val seq = sequence.incrementAndGet()
            val message = JSONObject()
                .put("type", "command").put("command", command).put("seq", seq)
                .put("signature", sign(Protocol.requestPayload(challenge, seq, command, body)))
            if (body != null) message.put("body", body)
            beforeSend(seq)
            return if (socket.send(message.toString())) seq else null
        }
    }

    /** A piece of a file announced with a signed fileStart; the laptop checks the whole file's checksum. */
    fun sendChunk(id: String, offset: Long, data: ByteArray, length: Int): Boolean {
        if (!ready) return false
        val message = JSONObject().put("type", "fileChunk").put("id", id).put("offset", offset)
            .put("data", java.util.Base64.getEncoder().encodeToString(data.copyOf(length)))
        return socket.send(message.toString())
    }

    fun close() {
        socket.cancel()
        finish(null)
    }

    private fun sign(payload: String) = Protocol.base64Url(key.sign(payload.toByteArray(Charsets.UTF_8)))

    private fun greet(challenge: String) {
        nonce = challenge
        val message = JSONObject()
        when (credential) {
            is Credential.Paired -> message
                .put("type", "auth").put("deviceId", credential.deviceId)
                .put("signature", sign(Protocol.authPayload(challenge, fingerprint, credential.deviceId)))
            is Credential.NewPairing -> {
                val publicKey = Protocol.base64Url(key.publicKey)
                message.put("type", "pair").put("token", credential.token)
                    .put("deviceName", credential.deviceName).put("publicKey", publicKey)
                    .put("signature", sign(Protocol.pairPayload(challenge, fingerprint, credential.token, publicKey)))
            }
        }
        socket.send(message.toString())
    }

    private fun handle(text: String) {
        val m = JSONObject(text)
        fun status() = LockStatus(m.getBoolean("locked"), m.optBoolean("windowsLocked"))
        when (m.getString("type")) {
            "challenge" -> greet(m.getString("nonce"))
            "ready" -> {
                ready = true
                heartbeat = timer(daemon = true, initialDelay = 20_000, period = 20_000) {
                    socket.send("{\"type\":\"ping\"}")
                }
                val hosts = m.optJSONArray("hosts")
                val macs = m.optJSONArray("macs")
                onEvent(
                    Event.Ready(
                        m.getString("deviceId"), m.getString("laptopName"), status(),
                        (0 until (hosts?.length() ?: 0)).map { hosts!!.getString(it) }.filter(PairingInfo::isLocalIpv4),
                        (0 until (macs?.length() ?: 0)).map { macs!!.getString(it) }
                            .filter { Regex("^([0-9A-F]{2}:){5}[0-9A-F]{2}$").matches(it) },
                    ),
                )
            }
            "status" -> onEvent(Event.Status(status()))
            "result" -> onEvent(
                Event.Result(m.getLong("seq"), m.getBoolean("ok"), if (m.has("error")) m.getString("error") else null),
            )
            "callAnswer" -> onEvent(Event.CallAnswer(m.getLong("seq"), m.getString("sdp")))
            "callIce" -> onEvent(Event.CallIce(m.getString("candidate")))
            "callEnded" -> onEvent(Event.CallEnded(m.getString("reason")))
            "settings" -> onEvent(Event.Settings(m.getLong("seq"), LaptopSettings.parse(m.getJSONObject("settings"))))
            "activity" -> {
                val list = m.getJSONArray("entries")
                onEvent(Event.Activity(m.getLong("seq"), (0 until list.length()).map { ActivityEntry.parse(list.getJSONObject(it)) }))
            }
            "activityAdded" -> onEvent(Event.ActivityAdded(ActivityEntry.parse(m.getJSONObject("entry"))))
            "photo" -> onEvent(Event.Photo(m.getLong("seq"), m.getString("id"), java.util.Base64.getDecoder().decode(m.getString("data"))))
            "alarm" -> onEvent(Event.Alarm(m.getBoolean("ringing"), if (m.isNull("since")) null else m.optString("since")))
            "media" -> {
                val o = m.getJSONObject("media")
                val cover = if (o.isNull("cover")) null else runCatching { java.util.Base64.getDecoder().decode(o.getString("cover")) }.getOrNull()
                onEvent(Event.Media(m.getLong("seq"), MediaInfo.parse(o), cover))
            }
            "stats" -> {
                val o = m.getJSONObject("stats")
                fun long(name: String) = if (o.isNull(name)) null else o.optLong(name)
                onEvent(Event.Stats(m.getLong("seq"), LaptopStats(
                    if (o.isNull("battery")) null else o.optInt("battery"), o.optBoolean("charging"),
                    if (o.isNull("network")) null else o.optString("network"), o.optLong("uptimeSeconds"), long("diskFree"), long("diskTotal"),
                )))
            }
            "screenshot" -> onEvent(Event.Screenshot(m.getLong("seq"), java.util.Base64.getDecoder().decode(m.getString("jpeg")),
                m.getInt("width"), m.getInt("height"), m.optString("at")))
            "fileList" -> {
                val list = m.getJSONArray("entries")
                val entries = (0 until list.length()).map { i ->
                    val e = list.getJSONObject(i)
                    RemoteFile(e.getString("name"), e.optBoolean("folder"), e.optLong("size"), e.optString("modified"))
                }
                onEvent(Event.FileList(m.getLong("seq"), m.getString("root"), m.optString("path"), entries, m.optBoolean("more")))
            }
            "fileDown" -> onEvent(Event.FileDown(m.getLong("seq"), m.getString("id"), m.getString("name"), m.getLong("size")))
            "fileData" -> onEvent(Event.FileData(m.getString("id"), m.getLong("offset"), java.util.Base64.getDecoder().decode(m.getString("data"))))
            "fileDone" -> onEvent(Event.FileDone(m.getString("id"), m.getString("sha256")))
            "fileAck" -> onEvent(Event.FileAck(m.getString("id"), m.getLong("received")))
            "fileError" -> onEvent(Event.FileError(m.getString("id"), m.getString("error")))
            "error" -> onEvent(Event.Rejected(m.getString("code"), m.getString("message")))
        }
    }

    private fun finish(reason: String?) {
        if (!finished.compareAndSet(false, true)) return
        ready = false
        heartbeat?.cancel()
        onEvent(Event.Closed(reason))
        http.dispatcher.executorService.shutdown()
    }

    private inner class Listener : WebSocketListener() {
        override fun onMessage(webSocket: WebSocket, text: String) {
            try {
                handle(text)
            } catch (e: Exception) {
                webSocket.cancel()
                finish(e.message)
            }
        }

        override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
            webSocket.close(1000, null)
            finish(null)
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) = finish(t.message)
    }

    companion object {
        /** Trusts exactly one certificate: the one whose fingerprint was in the QR code. */
        fun pinnedClient(fingerprint: String): OkHttpClient {
            val trust = object : X509TrustManager {
                override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) =
                    throw CertificateException("Not a server")

                override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                    val certificate = chain?.firstOrNull() ?: throw CertificateException("No certificate")
                    val actual = Protocol.base64Url(MessageDigest.getInstance("SHA-256").digest(certificate.encoded))
                    if (actual != fingerprint) throw CertificateException("This is not the paired laptop")
                }

                override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
            }
            val context = SSLContext.getInstance("TLS").apply { init(null, arrayOf(trust), null) }
            return OkHttpClient.Builder()
                .sslSocketFactory(context.socketFactory, trust)
                .hostnameVerifier { _, _ -> true } // identity comes from the pinned certificate, not the IP
                .connectTimeout(4, TimeUnit.SECONDS)
                .pingInterval(15, TimeUnit.SECONDS)
                .build()
        }
    }
}
