package com.sanezire.remotelock

import android.app.Application
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.Build
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.sanezire.remotelock.protocol.ActivityEntry
import com.sanezire.remotelock.protocol.Credential
import com.sanezire.remotelock.protocol.Event
import com.sanezire.remotelock.protocol.LaptopSettings
import org.json.JSONObject
import com.sanezire.remotelock.protocol.LockClient
import com.sanezire.remotelock.protocol.LockStatus
import com.sanezire.remotelock.protocol.PairingInfo
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.withTimeoutOrNull
import android.net.Uri
import android.provider.OpenableColumns
import java.security.MessageDigest
import java.security.SecureRandom

enum class Connection { Connecting, Online, Offline, Rejected }

/** Live view and talk with the laptop. */
data class CallState(
    val connected: Boolean = false,
    val startedAt: Long = 0,
    val muted: Boolean = false,
    val speaker: Boolean = true,
    val laptopLevel: Float = 0f,
    /** Viewing the laptop's screen instead of its camera. */
    val screen: Boolean = false,
    /** Remote control is on: taps and typing go to the laptop. */
    val controlling: Boolean = false,
    /** Asked the laptop to start control, waiting for it to agree. */
    val controlStarting: Boolean = false,
    /** A text field has focus on the laptop. */
    val editing: Boolean = false,
    /** "Address bar in Google Chrome", when known. */
    val typingInto: String? = null,
    /** The connection dropped; trying to pick the call up again until [reconnectUntil] (ms). */
    val reconnecting: Boolean = false,
    val reconnectUntil: Long = 0,
    /** Another call has the phone's audio, so live view is picture only. */
    val soundOff: Boolean = false,
)

data class UiState(
    val laptop: SavedLaptop? = null,
    val connection: Connection = Connection.Offline,
    val status: LockStatus? = null,
    val found: List<FoundLaptop> = emptyList(),
    val pairing: Boolean = false,
    val busy: Boolean = false,
    val message: String? = null,
    /** The laptop settings screen is open. */
    val showSettings: Boolean = false,
    val settings: LaptopSettings? = null,
    /** The Activity screen is open; [activity] is null while it loads. */
    val showActivity: Boolean = false,
    val activity: List<ActivityEntry>? = null,
    /** The lock screen message screen is open. */
    val showNote: Boolean = false,
    /** The alerts settings screen is open. */
    val showAlerts: Boolean = false,
    /** Wrong-password photos fetched so far, by id (JPEG bytes). */
    val photos: Map<String, ByteArray> = emptyMap(),
    /** The photo being looked at, with its activity entry. */
    val viewingPhoto: ActivityEntry? = null,
    /** Non-null while the call screen is open. */
    val call: CallState? = null,
    /** The send files screen is open, with the files picked or shared to the app. */
    val showFiles: Boolean = false,
    val outgoing: List<OutgoingFile> = emptyList(),
    val sendingFiles: Boolean = false,
    /** When the find alarm started ringing (ISO time), or null when it's quiet. */
    val alarmSince: String? = null,
    val alarmRinging: Boolean = false,
    /** The media screen is open; [media] is null until the laptop answers. */
    val showMedia: Boolean = false,
    val media: com.sanezire.remotelock.protocol.MediaInfo? = null,
    val mediaCover: Pair<String, ByteArray>? = null,
    /** Battery, network, time on and disk, refreshed every 30 seconds while connected. */
    val stats: com.sanezire.remotelock.protocol.LaptopStats? = null,
    /** The screenshot screen is open. */
    val shot: ShotState? = null,
    /** 0: send to the laptop, 1: from the laptop. */
    val filesTab: Int = 0,
    val remote: RemoteFolder? = null,
    val downloads: Map<String, DownloadState> = emptyMap(),
    /** The fingerprint was given for browsing the laptop's files; asked again each time Files is opened. */
    val remoteAllowed: Boolean = false,
)

class ShotState(val loading: Boolean, val jpeg: ByteArray? = null, val width: Int = 0, val height: Int = 0, val savedUri: Uri? = null)

/** A folder on the laptop being browsed: one of Downloads, Desktop or Documents, and a path inside it. */
data class RemoteFolder(
    val root: String, val path: String, val entries: List<com.sanezire.remotelock.protocol.RemoteFile>? = null,
    val more: Boolean = false, val error: String? = null,
)

enum class FileState { Waiting, Sending, Sent, Failed }

data class OutgoingFile(
    val uri: Uri, val name: String, val size: Long,
    val sent: Long = 0, val state: FileState = FileState.Waiting, val error: String? = null,
)

/** How far the laptop has got with the file being sent. */
private data class FileProgress(val id: String, val received: Long, val error: String? = null)

private const val CHUNK = 40 * 1024
private const val WINDOW = 16L * CHUNK
private const val MAX_FILE = 500L * 1024 * 1024

class LockViewModel(app: Application) : AndroidViewModel(app) {
    private val repository = LaptopRepository(app)
    private val key by lazy { KeystoreKey() }
    private val mutable = MutableStateFlow(UiState(laptop = repository.load()))
    val state = mutable.asStateFlow()

    private val discovery = Discovery(app) { found -> mutable.update { it.copy(found = found) } }
    private var client: LockClient? = null
    private var connectionJob: Job? = null
    private var visible = false

    private var network: android.net.Network? = null
    private val networkWatch = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(available: android.net.Network) {
            viewModelScope.launch {
                val previous = network
                network = available
                // Switched networks (Wi-Fi to mobile data, say): the old connections are dead, so start over now
                // instead of waiting for them to time out.
                if (previous != null && previous != available && visible && !mutable.value.pairing) {
                    if (mutable.value.call != null) callDropped()
                    restart()
                }
            }
        }
    }

    /** The app connects only while it is on screen. */
    fun onVisible() {
        visible = true
        AlertService.sync(getApplication())
        runCatching {
            getApplication<Application>().getSystemService(ConnectivityManager::class.java)?.registerDefaultNetworkCallback(networkWatch)
        }
        discovery.start()
        if (!mutable.value.pairing) restart()
    }

    fun onHidden() {
        visible = false
        runCatching { getApplication<Application>().getSystemService(ConnectivityManager::class.java)?.unregisterNetworkCallback(networkWatch) }
        network = null
        endCall(tellLaptop = true)
        discovery.stop()
        if (!mutable.value.pairing) connectionJob?.cancel()
    }

    fun pair(code: String) {
        val info = PairingInfo.parse(code.trim())
        if (info == null) {
            mutable.update { it.copy(message = "That isn't a RemoteLock pairing code.") }
            return
        }
        val previous = connectionJob
        mutable.update { it.copy(pairing = true, message = null) }
        connectionJob = viewModelScope.launch {
            previous?.cancelAndJoin()
            var problem = "Couldn't reach ${info.laptopName}. Use the same Wi-Fi and allow RemoteLock.exe in Windows Firewall."
            var saved: SavedLaptop? = null
            val credential = Credential.NewPairing(info.token, "${Build.MANUFACTURER} ${Build.MODEL}")
            for (host in info.hosts) {
                var answered = false
                session(host, info.port, info.fingerprint, credential) { event ->
                    when (event) {
                        is Event.Ready -> {
                            saved = SavedLaptop(info.laptopId, event.laptopName, info.hosts, info.port, info.fingerprint, event.deviceId)
                            answered = true
                            false
                        }
                        is Event.Rejected -> {
                            problem = event.message
                            answered = true
                            false
                        }
                        else -> true
                    }
                }
                if (answered) break
            }
            saved?.let(repository::save)
            mutable.update {
                it.copy(pairing = false, laptop = repository.load(), message = if (saved == null) problem else null)
            }
            connectionJob = null
            if (visible) restart()
        }
    }

    fun forget() {
        connectionJob?.cancel()
        repository.clear()
        QuickLink.clear(getApplication())
        AlertService.sync(getApplication())
        mutable.update {
            it.copy(laptop = null, status = null, connection = Connection.Offline, busy = false, message = null,
                showSettings = false, settings = null, showActivity = false, activity = null, showNote = false)
        }
    }

    fun send(command: String) {
        mutable.update { it.copy(busy = true, message = null) }
        val target = client
        viewModelScope.launch {
            val sent = withContext(Dispatchers.IO) { target?.send(command) }
            if (sent == null) mutable.update { it.copy(busy = false, message = "Not connected to the laptop.") }
        }
    }

    fun showMessage(text: String) = mutable.update { it.copy(message = text) }

    /** Call only after the person has confirmed it's them. "sleep", "restart" or "shutdown". */
    fun power(action: String) {
        val done = when (action) {
            "sleep" -> "The laptop goes to sleep in 3 seconds."
            "restart" -> "The laptop restarts in 15 seconds."
            else -> "The laptop shuts down in 15 seconds."
        }
        val target = client
        mutable.update { it.copy(message = null) }
        viewModelScope.launch {
            val sent = withContext(Dispatchers.IO) { target?.send("power", action) }
            mutable.update { it.copy(message = if (sent == null) "Not connected to the laptop." else done) }
        }
    }

    /** Sends a wake-on-LAN packet, then tries to reconnect straight away instead of waiting. */
    fun wake() {
        val laptop = repository.load() ?: return
        if (laptop.macs.isEmpty()) {
            showMessage("Connect to the laptop once with this version of the app, then wake will work.")
            return
        }
        if (!onWifi()) {
            showMessage("Connect your phone to the same Wi-Fi as the laptop to wake it.")
            return
        }
        viewModelScope.launch {
            val error = withContext(Dispatchers.IO) { runCatching { WakeOnLan.send(laptop.macs, laptop.hosts) }.exceptionOrNull() }
            showMessage(if (error != null) "Couldn't send the wake signal: ${error.message}"
                else "Wake signal sent. Waiting for the laptop to come online… This can take up to a minute.")
            if (visible) restart()
        }
    }

    /** Call only after the person has confirmed it's them. */
    fun openSettings() {
        mutable.update { it.copy(showSettings = true, settings = null, message = null) }
        request("getSettings", null)
    }

    /** Call only after the person has confirmed it's them. */
    fun openActivity() {
        mutable.update { it.copy(showActivity = true, activity = null, message = null) }
        request("getActivity", null)
    }

    fun refreshActivity() = request("getActivity", null)

    fun closeActivity() = mutable.update { it.copy(showActivity = false, activity = null, message = null, viewingPhoto = null, photos = emptyMap()) }

    fun viewPhoto(entry: ActivityEntry?) = mutable.update { it.copy(viewingPhoto = entry, message = null) }

    fun deletePhoto(id: String) {
        request("deletePhoto", id)
        mutable.update { it.copy(viewingPhoto = null, photos = it.photos - id) }
    }

    /** Saves a photo to the phone's Pictures, in an "Iraac's Lock" album. */
    fun savePhoto(id: String) {
        val jpeg = mutable.value.photos[id] ?: return
        if (android.os.Build.VERSION.SDK_INT < 29) {
            showMessage("Saving photos needs Android 10 or later.")
            return
        }
        viewModelScope.launch {
            val ok = withContext(Dispatchers.IO) {
                runCatching {
                    val resolver = getApplication<Application>().contentResolver
                    val values = android.content.ContentValues().apply {
                        put(android.provider.MediaStore.Images.Media.DISPLAY_NAME, "iraacs-lock-$id.jpg")
                        put(android.provider.MediaStore.Images.Media.MIME_TYPE, "image/jpeg")
                        put(android.provider.MediaStore.Images.Media.RELATIVE_PATH, "Pictures/Iraac's Lock")
                    }
                    val uri = resolver.insert(android.provider.MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values) ?: error("no uri")
                    resolver.openOutputStream(uri)!!.use { it.write(jpeg) }
                }.isSuccess
            }
            showMessage(if (ok) "Saved to Pictures › Iraac's Lock." else "Couldn't save the photo.")
        }
    }

    fun openNote() {
        mutable.update { it.copy(showNote = true, message = null) }
        request("getSettings", null)
    }

    fun closeNote() = mutable.update { it.copy(showNote = false, message = null) }

    // ---- Laptop status, screenshot, files from the laptop ----

    /** Requests whose failures shouldn't pop up as messages (they're shown where they belong, or retried). */
    private val quiet = java.util.concurrent.ConcurrentHashMap.newKeySet<Long>()
    @Volatile private var shotSeq = -1L
    @Volatile private var listSeq = -1L
    @Volatile private var downloadSeq = -1L
    private val downloader = Downloader(getApplication()) { d -> mutable.update { it.copy(downloads = it.downloads + (d.key to d)) } }

    private fun send(command: String, body: String?, quietly: Boolean = false, onSeq: (Long) -> Unit = {}) {
        val target = client
        viewModelScope.launch {
            val sent = withContext(Dispatchers.IO) { target?.send(command, body) { seq -> if (quietly) quiet.add(seq); onSeq(seq) } }
            if (sent == null && !quietly) mutable.update { it.copy(message = "Not connected to the laptop.") }
        }
    }

    init {
        viewModelScope.launch {
            while (true) {
                if (mutable.value.connection == Connection.Online) send("getStats", null, quietly = true)
                delay(30_000)
            }
        }
        // A fresh reading as soon as the laptop connects.
        viewModelScope.launch {
            mutable.map { it.connection }.distinctUntilChanged().collect { if (it == Connection.Online) send("getStats", null, quietly = true) }
        }
    }

    fun openScreenshot() {
        mutable.update { it.copy(shot = ShotState(true), message = null) }
        send("screenshot", null) { shotSeq = it }
    }

    fun closeScreenshot() = mutable.update { it.copy(shot = null, message = null) }

    /** Saves it in Pictures › Iraac's Lock (once) and returns where. */
    suspend fun saveScreenshot(): Uri? {
        val shot = mutable.value.shot ?: return null
        shot.savedUri?.let { return it }
        val jpeg = shot.jpeg ?: return null
        val uri = withContext(Dispatchers.IO) {
            runCatching {
                val resolver = getApplication<Application>().contentResolver
                val name = "Laptop screenshot ${java.text.SimpleDateFormat("yyyy-MM-dd HH.mm.ss", java.util.Locale.US).format(java.util.Date())}.jpg"
                val values = android.content.ContentValues().apply {
                    put(android.provider.MediaStore.Images.Media.DISPLAY_NAME, name)
                    put(android.provider.MediaStore.Images.Media.MIME_TYPE, "image/jpeg")
                    if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.Q)
                        put(android.provider.MediaStore.Images.Media.RELATIVE_PATH, "${android.os.Environment.DIRECTORY_PICTURES}/Iraac's Lock")
                }
                val created = resolver.insert(android.provider.MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values) ?: return@runCatching null
                resolver.openOutputStream(created)?.use { it.write(jpeg) }
                created
            }.getOrNull()
        }
        if (uri == null) showMessage("Couldn't save the screenshot.")
        else mutable.update { s -> s.copy(shot = s.shot?.let { ShotState(false, it.jpeg, it.width, it.height, uri) }, message = "Saved to Pictures › Iraac's Lock.") }
        return uri
    }

    fun allowRemote() = mutable.update { it.copy(remoteAllowed = true) }

    fun selectFilesTab(tab: Int) {
        mutable.update { it.copy(filesTab = tab, message = null) }
        if (tab == 1 && mutable.value.remote == null) browse("downloads", "")
    }

    fun browse(root: String, path: String) {
        mutable.update { it.copy(remote = RemoteFolder(root, path)) }
        send("listFiles", JSONObject().put("root", root).put("path", path).toString(), quietly = true) { listSeq = it }
    }

    fun download(file: com.sanezire.remotelock.protocol.RemoteFile) {
        val r = mutable.value.remote ?: return
        val path = if (r.path.isEmpty()) file.name else "${r.path}/${file.name}"
        downloader.begin("${r.root}/$path", file.name)
        send("getFile", JSONObject().put("root", r.root).put("path", path).toString()) { downloadSeq = it }
    }

    // ---- Find my laptop ----

    fun findLaptop() = request("findStart", null)

    fun stopAlarm() = request("findStop", null)

    // ---- Media and volume ----

    private var mediaJob: Job? = null

    fun openMedia() {
        mutable.update { it.copy(showMedia = true, message = null) }
        mediaJob?.cancel()
        // Kept up to date while the screen is open.
        mediaJob = viewModelScope.launch {
            while (mutable.value.showMedia) {
                if (mutable.value.connection == Connection.Online) request("mediaGet", mutable.value.mediaCover?.first)
                delay(2_000)
            }
        }
    }

    fun closeMedia() {
        mediaJob?.cancel()
        mutable.update { it.copy(showMedia = false, message = null) }
    }

    fun mediaControl(action: String) = request("mediaControl", action)

    fun mediaVolume(level: Int? = null, change: Int? = null, mute: Boolean? = null) {
        val body = JSONObject()
        level?.let { body.put("level", it.coerceIn(0, 100)) }
        change?.let { body.put("change", it) }
        mute?.let { body.put("mute", it) }
        // Show it straight away; the laptop's answer confirms it.
        mutable.update { s ->
            s.copy(media = s.media?.let { m ->
                m.copy(volume = (level ?: (m.volume + (change ?: 0))).coerceIn(0, 100),
                    muted = mute ?: if ((change ?: 0) > 0) false else m.muted)
            })
        }
        request("mediaVolume", body.toString())
    }

    // ---- Send files ----

    private val waiting = java.util.concurrent.ConcurrentHashMap<Long, CompletableDeferred<Event.Result>>()
    private val progress = MutableStateFlow(FileProgress("", 0))
    @Volatile private var sendingId: String? = null
    @Volatile private var progressShownAt = 0L
    private var filesJob: Job? = null

    fun openFiles() = mutable.update { it.copy(showFiles = true, message = null) }

    fun closeFiles() = mutable.update {
        // Sending carries on in the background; finished lists are cleared.
        it.copy(showFiles = false, message = null, filesTab = 0, remoteAllowed = false,
            outgoing = if (it.sendingFiles) it.outgoing else it.outgoing.filter { f -> f.state != FileState.Sent })
    }

    /** Files picked on the phone or shared to the app from another one. */
    fun addFiles(uris: List<Uri>) {
        if (uris.isEmpty()) return
        if (mutable.value.laptop == null) { showMessage("Pair a laptop first."); return }
        viewModelScope.launch(Dispatchers.IO) {
            val resolver = getApplication<Application>().contentResolver
            val added = uris.distinct().mapNotNull { uri ->
                runCatching {
                    resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                        if (!c.moveToFirst()) return@use null
                        val name = c.getString(0)?.takeIf { it.isNotBlank() } ?: uri.lastPathSegment ?: "file"
                        val size = if (c.isNull(1)) -1L else c.getLong(1)
                        OutgoingFile(uri, name, size)
                    }
                }.getOrNull()
            }
            mutable.update { s ->
                val known = s.outgoing.map { it.uri }.toSet()
                s.copy(showFiles = true, message = if (added.size < uris.distinct().size) "Some files couldn't be opened." else null,
                    outgoing = s.outgoing.filter { it.state != FileState.Sent } + added.filter { it.uri !in known })
            }
        }
    }

    fun removeFile(uri: Uri) = mutable.update {
        if (it.sendingFiles) it else it.copy(outgoing = it.outgoing.filter { f -> f.uri != uri })
    }

    fun sendFiles() {
        if (filesJob?.isActive == true) return
        val target = client
        if (target == null || mutable.value.connection != Connection.Online) { showMessage("Not connected to the laptop."); return }
        mutable.update { s ->
            s.copy(sendingFiles = true, message = null, outgoing = s.outgoing.map {
                if (it.state == FileState.Sent) it else it.copy(state = FileState.Waiting, sent = 0, error = null)
            })
        }
        filesJob = viewModelScope.launch(Dispatchers.IO) {
            try {
                for (file in mutable.value.outgoing.filter { it.state == FileState.Waiting }) {
                    val error = sendFile(target, file)
                    updateFile(file.uri) {
                        if (error == null) it.copy(state = FileState.Sent, sent = it.size.coerceAtLeast(it.sent), error = null)
                        else it.copy(state = FileState.Failed, error = error)
                    }
                    if (client !== target) break
                }
            } finally {
                sendingId?.let { id ->
                    sendingId = null
                    viewModelScope.launch(Dispatchers.IO) { target.send("fileCancel", id) }
                }
                mutable.update { s ->
                    s.copy(sendingFiles = false, outgoing = s.outgoing.map {
                        if (it.state == FileState.Sending) it.copy(state = FileState.Waiting, sent = 0) else it
                    })
                }
            }
        }
    }

    fun cancelFiles() { filesJob?.cancel() }

    private fun updateFile(uri: Uri, change: (OutgoingFile) -> OutgoingFile) =
        mutable.update { s -> s.copy(outgoing = s.outgoing.map { if (it.uri == uri) change(it) else it }) }

    /** Returns null once the laptop has the whole file, or what went wrong. */
    private suspend fun sendFile(target: LockClient, file: OutgoingFile): String? {
        val resolver = getApplication<Application>().contentResolver
        updateFile(file.uri) { it.copy(state = FileState.Sending, sent = 0, error = null) }
        val buffer = ByteArray(CHUNK)
        // The checksum goes in the signed start message; the laptop only keeps the file if it matches.
        val digest = MessageDigest.getInstance("SHA-256")
        var size = 0L
        try {
            resolver.openInputStream(file.uri)?.use { input ->
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    digest.update(buffer, 0, n)
                    size += n
                    if (size > MAX_FILE) return "Files can be up to 500 MB."
                    kotlin.coroutines.coroutineContext.ensureActive()
                }
            } ?: return "Couldn't open this file."
        } catch (e: CancellationException) { throw e } catch (e: Exception) { return "Couldn't read this file." }
        updateFile(file.uri) { it.copy(size = size) }

        val id = ByteArray(16).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it) }
        val sha = digest.digest().joinToString("") { "%02x".format(it) }
        progress.value = FileProgress(id, 0)
        sendingId = id
        val start = command(target, "fileStart",
            JSONObject().put("id", id).put("name", file.name).put("size", size).put("sha256", sha).toString())
        if (!start.ok) { sendingId = null; return start.error ?: "The laptop refused the file." }

        try {
            var offset = 0L
            resolver.openInputStream(file.uri)?.use { input ->
                while (true) {
                    val n = readFull(input, buffer)
                    if (n <= 0) break
                    if (offset + n > size) return "The file changed while sending. Send it again."
                    // A few pieces in flight at a time, so nothing piles up if the connection is slow.
                    waitFor(id) { offset - it <= WINDOW }?.let { return it }
                    if (!target.sendChunk(id, offset, buffer, n)) return "Lost the connection to the laptop."
                    offset += n
                }
            } ?: return "Couldn't open this file."
            if (offset != size) return "The file changed while sending. Send it again."
            waitFor(id) { it >= size }?.let { return it }
        } catch (e: CancellationException) { throw e } catch (e: Exception) { return "Couldn't read this file." }

        sendingId = null
        val end = command(target, "fileEnd", id)
        return if (end.ok) null else end.error ?: "The laptop couldn't save the file."
    }

    private fun readFull(input: java.io.InputStream, buffer: ByteArray): Int {
        var total = 0
        while (total < buffer.size) {
            val n = input.read(buffer, total, buffer.size - total)
            if (n < 0) break
            total += n
        }
        return total
    }

    private suspend fun waitFor(id: String, ready: (Long) -> Boolean): String? {
        val state = withTimeoutOrNull(30_000) { progress.first { it.id == id && (it.error != null || ready(it.received)) } }
            ?: return "The laptop stopped answering. Send it again."
        return state.error
    }

    private fun onFileAck(event: Event.FileAck) {
        progress.update { if (it.id == event.id && it.error == null) it.copy(received = event.received) else it }
        val now = System.currentTimeMillis()
        if (now - progressShownAt < 150) return
        progressShownAt = now
        mutable.update { s ->
            s.copy(outgoing = s.outgoing.map { if (it.state == FileState.Sending) it.copy(sent = event.received) else it })
        }
    }

    /** A signed command whose answer is needed before carrying on. */
    private suspend fun command(target: LockClient, command: String, body: String?): Event.Result {
        val answer = CompletableDeferred<Event.Result>()
        var seq = 0L
        val sent = withContext(Dispatchers.IO) { target.send(command, body) { seq = it; waiting[it] = answer } }
        if (sent == null) {
            waiting.remove(seq)
            return Event.Result(seq, false, "Lost the connection to the laptop.")
        }
        return withTimeoutOrNull(60_000) { answer.await() }
            ?: Event.Result(seq, false, "The laptop didn't answer.").also { waiting.remove(seq) }
    }

    private fun connectionLost() {
        progress.update { if (it.error == null) it.copy(error = "Lost the connection to the laptop.") else it }
        waiting.values.forEach { it.complete(Event.Result(0, false, "Lost the connection to the laptop.")) }
        waiting.clear()
    }

    fun openAlerts() = mutable.update { it.copy(showAlerts = true, message = null) }
    fun closeAlerts() = mutable.update { it.copy(showAlerts = false, message = null) }

    fun sendMessage(text: String, keep: Boolean, sound: Boolean) =
        request("sendMessage", JSONObject().put("text", text).put("keep", keep).put("sound", sound).toString())

    fun clearNote() = request("clearMessage", null)

    // ---- Live view and talk ----

    private var call: CallController? = null

    val callVideo: CallController? get() = call

    /** Call only after the person has confirmed it's them and allowed the microphone. */
    fun startCall() {
        if (call != null) return
        if (mutable.value.connection != Connection.Online) {
            showMessage("Not connected to the laptop.")
            return
        }
        mutable.update { it.copy(call = CallState(), message = null) }
        call = newController().also { it.start() }
    }

    private fun newController() = CallController(getApplication(), object : CallController.Listener {
        override fun onOffer(sdp: String) = request("callStart", sdp)
        override fun onIceCandidate(json: String) = request("callIce", json)
        override fun onConnected() = onCallConnected()
        override fun onFailed(reason: String) {
            if (mutable.value.call?.reconnecting != true) return endCall(reason)
            // This attempt didn't connect; try again shortly while there's time left.
            dropController()
            viewModelScope.launch { delay(2000); if (mutable.value.connection == Connection.Online) resumeCall() }
        }
        override fun onDropped() = callDropped()
        override fun onLaptopLevel(level: Float) = mutable.update { it.copy(call = it.call?.copy(laptopLevel = level)) }
        override fun onControlMessage(message: JSONObject) = onControl(message)
        override fun onSoundOff(off: Boolean) = mutable.update { it.copy(call = it.call?.copy(soundOff = off)) }
    })

    private fun onCallConnected() {
        val before = mutable.value.call ?: return
        reconnectJob?.cancel()
        mutable.update {
            it.copy(call = it.call?.copy(connected = true, reconnecting = false,
                startedAt = if (before.startedAt == 0L) System.currentTimeMillis() else before.startedAt))
        }
        if (!before.reconnecting) return
        // Picked up again: put back what the call was doing before the drop.
        call?.setMuted(before.muted)
        call?.setSpeaker(before.speaker)
        if (before.screen) request("callView", "screen")
        if (resumeControl) {
            resumeControl = false
            mutable.update { it.copy(call = it.call?.copy(controlStarting = true)) }
            request("controlStart", null)
        }
    }

    // ---- Picking a dropped call up again ----

    private var reconnectJob: Job? = null
    private var resumeControl = false

    /** The call's connection dropped: keep the call screen and try again for up to 15 seconds. */
    private fun callDropped() {
        val current = mutable.value.call ?: return
        if (current.reconnecting) { dropController(); return }
        resumeControl = current.controlling
        dropController()
        mutable.update {
            it.copy(call = it.call?.copy(connected = false, reconnecting = true, reconnectUntil = System.currentTimeMillis() + 15_000,
                controlling = false, controlStarting = false, editing = false, typingInto = null, laptopLevel = 0f))
        }
        reconnectJob?.cancel()
        reconnectJob = viewModelScope.launch {
            delay(15_000)
            if (mutable.value.call?.reconnecting == true) endCall("Lost the connection to the laptop.")
        }
        // With the laptop link still up, start again now; otherwise the next "ready" from the laptop does it.
        if (mutable.value.connection == Connection.Online) resumeCall()
    }

    private fun dropController() {
        call?.close()
        call = null
    }

    private fun resumeCall() {
        if (mutable.value.call?.reconnecting != true || call != null) return
        call = newController().also { it.start() }
    }

    fun endCall(reason: String? = null, tellLaptop: Boolean = true) {
        if (call == null && mutable.value.call == null) return
        reconnectJob?.cancel()
        resumeControl = false
        val active = call
        call = null
        if (tellLaptop) request("callEnd", null)
        active?.close()
        mutable.update { it.copy(call = null, message = reason) }
    }

    fun toggleMute() {
        val muted = !(mutable.value.call?.muted ?: return)
        call?.setMuted(muted)
        mutable.update { it.copy(call = it.call?.copy(muted = muted)) }
    }

    fun showScreen(screen: Boolean) {
        val current = mutable.value.call ?: return
        if (current.screen == screen) return
        request("callView", if (screen) "screen" else "camera")
        mutable.update {
            it.copy(call = it.call?.copy(screen = screen, controlling = false, controlStarting = false, editing = false, typingInto = null))
        }
    }

    // ---- Remote control ----

    /** Call only after the person has confirmed it's them. */
    fun startControl() {
        if (mutable.value.call?.screen != true) return
        mutable.update { it.copy(call = it.call?.copy(controlStarting = true), message = null) }
        request("controlStart", null)
    }

    fun stopControl() {
        request("controlStop", null)
        mutable.update { it.copy(call = it.call?.copy(controlling = false, controlStarting = false, editing = false, typingInto = null)) }
    }

    /** One input message for the laptop (move, click, wheel, text, key). */
    fun sendInput(message: JSONObject) {
        if (mutable.value.call?.controlling == true) call?.sendControl(message)
    }

    private fun onControl(message: JSONObject) {
        when (message.optString("t")) {
            "started" -> mutable.update { it.copy(call = it.call?.copy(controlling = true, controlStarting = false)) }
            "stopped" -> mutable.update {
                val reason = if (message.isNull("reason")) null else message.optString("reason").ifBlank { null }
                it.copy(call = it.call?.copy(controlling = false, controlStarting = false, editing = false, typingInto = null),
                    message = reason ?: it.message)
            }
            // Copied text from the laptop (GET COPIED).
            "clip" -> {
                val text = message.optString("s")
                if (text.isNotEmpty()) {
                    val clipboard = getApplication<Application>().getSystemService(android.content.ClipboardManager::class.java)
                    clipboard?.setPrimaryClip(android.content.ClipData.newPlainText("From the laptop", text))
                    showMessage("Copied from the laptop (${text.length} characters).")
                }
            }
            "clipSent" -> showMessage("Pasted on the laptop.")
            "clipError" -> showMessage(message.optString("reason", "Copying didn't work."))
            "focus" -> mutable.update {
                val editing = message.optBoolean("edit")
                val field = message.optString("field").ifBlank { null }
                val app = message.optString("app").ifBlank { null }
                val label = if (!editing) null else listOfNotNull(field, app?.let { "in $it" }).joinToString(" ").ifBlank { null }
                it.copy(call = it.call?.copy(editing = editing, typingInto = label))
            }
        }
    }

    fun soundOn() {
        val controller = call ?: return
        if (!controller.trySoundOn()) showMessage("Another call still has the phone's audio. End it first.")
    }

    fun toggleSpeaker() {
        val speaker = !(mutable.value.call?.speaker ?: return)
        call?.setSpeaker(speaker)
        mutable.update { it.copy(call = it.call?.copy(speaker = speaker)) }
    }

    private fun onCallEvent(event: Event) {
        when (event) {
            is Event.CallAnswer -> call?.onAnswer(event.sdp)
            is Event.CallIce -> call?.onLaptopCandidate(event.candidate)
            is Event.CallEnded -> endCall(event.reason, tellLaptop = false)
            is Event.Result -> if (call != null && !event.ok && mutable.value.call?.connected == false) {
                endCall(event.error ?: "The laptop couldn't start live view.", tellLaptop = false)
            } else if (!event.ok && mutable.value.call?.controlStarting == true) {
                mutable.update { it.copy(call = it.call?.copy(controlStarting = false)) }
            }
            else -> {}
        }
    }

    fun closeSettings() = mutable.update { it.copy(showSettings = false, message = null) }

    fun changeSettings(change: JSONObject) = request("setSettings", change.toString())

    fun removePhone(id: String) = request("removePhone", id)

    private fun request(command: String, body: String?) {
        val target = client
        viewModelScope.launch {
            val sent = withContext(Dispatchers.IO) { target?.send(command, body) }
            if (sent == null) mutable.update { it.copy(message = "Not connected to the laptop.") }
        }
    }

    private fun restart() {
        val previous = connectionJob
        connectionJob = viewModelScope.launch {
            previous?.cancelAndJoin()
            maintainConnection()
        }
    }

    private suspend fun maintainConnection() {
        var wait = 1_000L
        while (true) {
            val laptop = repository.load() ?: return
            // Prefer where the laptop is advertising on this Wi-Fi, then the saved Wi-Fi addresses, then Tailscale
            // (which works from mobile data or another network).
            val here = mutable.value.found.firstOrNull { it.id == laptop.id }
            // Off Wi-Fi the home addresses can't answer, so try Tailscale first instead of waiting for timeouts.
            val onWifi = onWifi()
            val saved = laptop.hosts.sortedBy { PairingInfo.isTailnet(it) == onWifi }
            val targets = (listOfNotNull(here?.let { it.host to it.port }) + saved.map { it to laptop.port }).distinct()
            var connected = false
            var rejected = false
            for ((host, port) in targets) {
                mutable.update { it.copy(connection = Connection.Connecting) }
                session(host, port, laptop.fingerprint, Credential.Paired(laptop.deviceId)) { event ->
                    when (event) {
                        is Event.Ready -> {
                            connected = true
                            wait = 1_000L
                            // Keep the address that worked, plus whatever the laptop reports now (e.g. a new Tailscale address).
                            val hosts = (listOf(host) + event.hosts + laptop.hosts).distinct().take(6)
                            repository.save(laptop.copy(name = event.laptopName, hosts = hosts, port = port,
                                macs = event.macs.ifEmpty { laptop.macs }))
                            mutable.update {
                                it.copy(laptop = repository.load(), connection = Connection.Online, status = event.status)
                            }
                            QuickLink.remember(getApplication(), event.status)
                            resumeCall()
                        }
                        is Event.Status -> {
                            // Unlocking clears the lock screen message on the laptop.
                            mutable.update {
                                it.copy(status = event.status, settings = if (event.status.locked) it.settings
                                    else it.settings?.copy(phoneMessage = null, phoneMessageAt = null))
                            }
                            if (mutable.value.showActivity) refreshActivity()
                            QuickLink.remember(getApplication(), event.status)
                        }
                        is Event.Activity -> {
                            mutable.update { it.copy(activity = event.entries) }
                            // Fetch the photos for the rows that have one (at most a handful: they're kept 10 days).
                            event.entries.mapNotNull { it.photo }.filter { it !in mutable.value.photos }.take(12)
                                .forEach { request("getPhoto", it) }
                        }
                        is Event.Photo -> mutable.update { it.copy(photos = it.photos + (event.id to event.jpeg)) }
                        // Something happened on the laptop: an open Activity screen shows it straight away.
                        is Event.ActivityAdded -> if (mutable.value.showActivity) refreshActivity()
                        is Event.Stats -> mutable.update { it.copy(stats = event.stats) }
                        is Event.Screenshot -> mutable.update {
                            if (it.shot == null) it else it.copy(shot = ShotState(false, event.jpeg, event.width, event.height))
                        }
                        is Event.FileList -> mutable.update { s ->
                            val r = s.remote
                            if (r == null || r.root != event.root || r.path != event.path) s
                            else s.copy(remote = r.copy(entries = event.entries, more = event.more, error = null))
                        }
                        is Event.FileDown -> downloader.started(event.id, event.name, event.size)
                        is Event.FileDone -> downloader.done(event.id, event.sha256)
                        is Event.FileData -> {}
                        is Event.Result -> {
                            if (!event.ok && event.seq == shotSeq) mutable.update { it.copy(shot = it.shot?.let { ShotState(false) }) }
                            if (!event.ok && event.seq == downloadSeq) downloader.fail(null, event.error ?: "The laptop couldn't send it.")
                            val waiter = waiting.remove(event.seq)
                            if (quiet.remove(event.seq)) {
                                if (!event.ok && event.seq == listSeq) mutable.update { s -> s.copy(remote = s.remote?.copy(error = event.error, entries = emptyList())) }
                            } else if (waiter != null) waiter.complete(event)
                            else {
                                mutable.update { it.copy(busy = false, message = event.error) }
                                onCallEvent(event)
                            }
                        }
                        is Event.FileAck -> onFileAck(event)
                        is Event.Media -> mutable.update { s ->
                            val id = event.media.coverId
                            val bytes = event.cover
                            val cover: Pair<String, ByteArray>? = when {
                                id == null -> null
                                bytes != null -> id to bytes
                                else -> s.mediaCover?.takeIf { it.first == id }
                            }
                            s.copy(media = event.media, mediaCover = cover)
                        }
                        is Event.Alarm -> mutable.update { it.copy(alarmRinging = event.ringing, alarmSince = event.since) }
                        is Event.FileError -> {
                            progress.update { if (it.id == event.id) it.copy(error = event.error) else it }
                            downloader.fail(event.id, event.error)
                        }
                        is Event.Settings -> mutable.update { it.copy(settings = event.settings) }
                        is Event.CallAnswer, is Event.CallIce, is Event.CallEnded -> onCallEvent(event)
                        is Event.Rejected -> rejected = true
                        is Event.Closed -> {}
                    }
                    true
                }
                if (connected || rejected) break
            }
            if (rejected) {
                connectionLost()
                mutable.update { it.copy(connection = Connection.Rejected, status = null, busy = false) }
                return
            }
            connectionLost()
            downloader.fail(null, "Lost the connection to the laptop. Try again.")
            mutable.update { it.copy(connection = Connection.Offline, status = null, busy = false, alarmRinging = false, alarmSince = null, stats = null) }
            // A call survives the link to the laptop dropping for a few seconds; it reconnects on the next "ready".
            if (mutable.value.call != null) callDropped()
            delay(wait)
            wait = (wait * 2).coerceAtMost(10_000L)
        }
    }

    /** Runs one connection until it closes or [handle] returns false. */
    private suspend fun session(host: String, port: Int, fingerprint: String, credential: Credential, handle: (Event) -> Boolean) {
        val events = Channel<Event>(Channel.UNLIMITED)
        val connection = withContext(Dispatchers.IO) {
            LockClient(host, port, fingerprint, credential, key) {
                // Pieces of a file from the laptop are written straight away on this thread, not queued.
                if (it is Event.FileData) downloader.data(it.id, it.offset, it.data) else events.trySend(it)
            }
        }
        client = connection
        try {
            for (event in events) {
                if (!handle(event) || event is Event.Closed) break
            }
        } finally {
            if (client === connection) client = null
            connection.close()
        }
    }

    private fun onWifi(): Boolean {
        val connectivity = getApplication<Application>().getSystemService(ConnectivityManager::class.java)
        val caps = connectivity?.getNetworkCapabilities(connectivity.activeNetwork) ?: return true
        return caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)
    }

    override fun onCleared() {
        call?.close()
        discovery.stop()
        client?.close()
    }
}
