package com.sanezire.remotelock

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.graphics.BitmapFactory
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.sanezire.remotelock.protocol.ActivityEntry
import com.sanezire.remotelock.protocol.Credential
import com.sanezire.remotelock.protocol.Event
import com.sanezire.remotelock.protocol.LockClient
import com.sanezire.remotelock.protocol.PairingInfo
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Which alerts the person wants. All off until they turn them on. */
class AlertPrefs(context: Context) {
    private val prefs = context.getSharedPreferences("alerts", Context.MODE_PRIVATE)
    var background: Boolean
        get() = prefs.getBoolean("background", false)
        set(v) = prefs.edit().putBoolean("background", v).apply()
    fun get(key: String) = prefs.getBoolean(key, false)
    /** The newest activity entry alerts have looked at, so missed ones can be caught up on reconnect. */
    var seen: Long
        get() = prefs.getLong("seen", 0)
        set(v) = prefs.edit().putLong("seen", v).apply()
    fun set(key: String, value: Boolean) = prefs.edit().putBoolean(key, value).apply()

    companion object {
        const val WRONG = "wrong"
        const val UNLOCK = "unlock"
        const val ONLINE = "online"
        const val OTHER = "other"
        val ALL = listOf(WRONG, UNLOCK, ONLINE, OTHER)
    }
}

/**
 * Keeps the signed connection to the laptop open while the app is closed, so it can raise alerts. Runs as a
 * foreground service with a quiet ongoing notification, as Android requires. Nothing goes through any push service.
 */
class AlertService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private var loop: Job? = null
    private var client: LockClient? = null
    private var offlineSince: Long? = null
    private var offlineNotified = false
    private var everOnline = false
    /** Activity entry id -> how far its alert got (1 = posted, 2 = photo added). */
    private val notified = mutableMapOf<Long, Int>()
    private val photoFor = mutableMapOf<String, ActivityEntry>()
    private var network: Network? = null
    private val myName = "${Build.MANUFACTURER} ${Build.MODEL}"
    /**
     * Keeps the processor running while alerts are on. Some phones (Infinix/XOS) freeze background apps even with
     * a foreground service, so events would only be handled when the app is reopened; a held wake lock stops that.
     */
    private var awake: android.os.PowerManager.WakeLock? = null

    private val networkWatch = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(available: Network) {
            scope.launch {
                val previous = network
                network = available
                if (previous != null && previous != available) restartLoop() // reconnect now, not after timeouts
            }
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        createChannels(this)
        status.value = "Starting…"
        try {
            ServiceCompat.startForeground(this, ONGOING_ID, ongoing("Connecting to your laptop…"),
                if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE else 0)
        } catch (e: Exception) {
            // Shown on the Alerts screen, so the reason isn't lost.
            status.value = "Android refused to start it: ${e.javaClass.simpleName} ${e.message ?: ""}".trim()
            stopSelf()
            return
        }
        runCatching { getSystemService(ConnectivityManager::class.java)?.registerDefaultNetworkCallback(networkWatch) }
        awake = runCatching {
            getSystemService(android.os.PowerManager::class.java)
                ?.newWakeLock(android.os.PowerManager.PARTIAL_WAKE_LOCK, "IraacsLock:alerts")
                ?.apply { setReferenceCounted(false); acquire() }
        }.getOrNull()
        restartLoop()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int = START_STICKY

    override fun onDestroy() {
        if (!status.value.startsWith("Android refused")) status.value = "Not running"
        runCatching { getSystemService(ConnectivityManager::class.java)?.unregisterNetworkCallback(networkWatch) }
        scope.cancel()
        client?.close()
        runCatching { awake?.takeIf { it.isHeld }?.release() }
        super.onDestroy()
    }

    private fun restartLoop() {
        loop?.cancel()
        client?.close()
        loop = scope.launch { connectLoop() }
    }

    private suspend fun connectLoop() {
        var wait = 2_000L
        while (scope.isActive) {
            val laptop = LaptopRepository(this).load() ?: return stopSelf()
            val onWifi = onWifi()
            val hosts = laptop.hosts.sortedBy { PairingInfo.isTailnet(it) == onWifi }
            var connected = false
            for (host in hosts) {
                connected = session(host, laptop.port, laptop.fingerprint, laptop.deviceId, laptop.name)
                if (connected) { wait = 2_000L; break }
            }
            val now = System.currentTimeMillis()
            if (offlineSince == null) offlineSince = now
            updateOngoing("Can't reach ${laptop.name} · retrying")
            if (everOnline && !offlineNotified && now - offlineSince!! >= OFFLINE_AFTER_MS && AlertPrefs(this).get(AlertPrefs.ONLINE)) {
                offlineNotified = true
                post(STATUS_ID, CHANNEL_STATUS, "Laptop offline",
                    "Can't reach ${laptop.name} for 5 minutes. It may be asleep, off or away from this network.")
            }
            delay(wait)
            wait = (wait * 2).coerceAtMost(30_000L)
        }
    }

    /** One connection; returns true if it got as far as "ready". */
    private suspend fun session(host: String, port: Int, fingerprint: String, deviceId: String, name: String): Boolean {
        val events = Channel<Event>(Channel.UNLIMITED)
        val connection = withContext(Dispatchers.IO) {
            LockClient(host, port, fingerprint, Credential.Paired(deviceId), KeystoreKey()) { events.trySend(it) }
        }
        client = connection
        var ready = false
        try {
            for (event in events) {
                when (event) {
                    is Event.Ready -> {
                        ready = true
                        everOnline = true
                        offlineSince = null
                        if (offlineNotified && AlertPrefs(this).get(AlertPrefs.ONLINE))
                            post(STATUS_ID, CHANNEL_STATUS, "Laptop back online", "$name can be reached again.")
                        offlineNotified = false
                        updateOngoing("Watching $name")
                        QuickLink.remember(this, event.status)
                        // Ask for the recent history, to alert about anything that happened while disconnected.
                        scope.launch(Dispatchers.IO) { connection.send("getActivity") }
                    }
                    is Event.Status -> QuickLink.remember(this, event.status)
                    is Event.ActivityAdded -> onActivity(event.entry, name)
                    is Event.Activity -> catchUp(event.entries, name)
                    is Event.Photo -> onPhoto(event.id, event.jpeg, name)
                    is Event.Rejected -> { stopSelf(); break }
                    is Event.Closed -> break
                    else -> {}
                }
            }
        } finally {
            if (client === connection) client = null
            connection.close()
        }
        return ready
    }

    /** Alerts for entries newer than the last one seen (at most a few, oldest first). */
    private fun catchUp(entries: List<ActivityEntry>, name: String) {
        val prefs = AlertPrefs(this)
        val newest = entries.maxOfOrNull { it.id } ?: return
        if (prefs.seen == 0L) { prefs.seen = newest; return } // first connection: nothing to catch up on
        entries.filter { it.id > prefs.seen }.sortedBy { it.id }.takeLast(5).forEach { onActivity(it, name, caughtUp = true) }
        prefs.seen = maxOf(prefs.seen, newest)
    }

    private fun onActivity(entry: ActivityEntry, name: String, caughtUp: Boolean = false) {
        val prefs = AlertPrefs(this)
        if (entry.id > prefs.seen) prefs.seen = entry.id
        when (entry.kind) {
            "failed" -> {
                if (!prefs.get(AlertPrefs.WRONG) || entry.count < 3) return
                val stage = notified[entry.id] ?: 0
                if (stage == 0) {
                    notified[entry.id] = 1
                    postWrong(entry, name, null)
                }
                val photo = entry.photo
                if (photo != null && (notified[entry.id] ?: 0) < 2) {
                    notified[entry.id] = 2
                    photoFor[photo] = entry
                    scope.launch(Dispatchers.IO) { client?.send("getPhoto", photo) }
                }
            }
            "unlocked" -> if (prefs.get(AlertPrefs.UNLOCK) && entry.detail != myName && !(caughtUp && stale(entry))) {
                val lock = PendingIntent.getBroadcast(this, entry.id.toInt(),
                    Intent(this, QuickReceiver::class.java).setAction(QuickReceiver.LOCK).putExtra(QuickReceiver.NOTIFICATION, idFor(entry)),
                    PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
                post(idFor(entry), CHANNEL_ALERTS, entry.text, "$name: ${entry.detail ?: "unlocked"}.", entry.at) {
                    it.addAction(0, "NOT ME · LOCK IT", lock)
                }
            }
            "call", "alert" -> if (prefs.get(AlertPrefs.OTHER) && entry.detail != myName)
                post(idFor(entry), CHANNEL_ALERTS, entry.text, listOfNotNull(name, entry.detail).joinToString(" · "), entry.at)
        }
    }

    /** A caught-up unlock from long ago isn't worth a "lock it" alert. */
    private fun stale(entry: ActivityEntry) = runCatching {
        System.currentTimeMillis() - java.time.OffsetDateTime.parse(entry.at).toInstant().toEpochMilli() > 6 * 60 * 60_000L
    }.getOrDefault(false)

    private fun onPhoto(id: String, jpeg: ByteArray, name: String) {
        val entry = photoFor.remove(id) ?: return
        postWrong(entry, name, jpeg)
    }

    private fun postWrong(entry: ActivityEntry, name: String, jpeg: ByteArray?) {
        val body = "Someone is trying to unlock $name." + if (entry.photo != null) " A photo was taken." else ""
        post(idFor(entry), CHANNEL_ALERTS, "Wrong password, ${entry.count} tries", body, entry.at) { builder ->
            val bitmap = jpeg?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }
            if (bitmap != null) builder.setLargeIcon(bitmap)
                .setStyle(NotificationCompat.BigPictureStyle().bigPicture(bitmap).bigLargeIcon(null as android.graphics.Bitmap?))
        }
    }

    private fun idFor(entry: ActivityEntry) = 1000 + (entry.id % 100_000).toInt()

    private fun post(id: Int, channel: String, title: String, text: String, at: String? = null, extra: (NotificationCompat.Builder) -> Unit = {}) {
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE)
        val builder = NotificationCompat.Builder(this, channel)
            .setSmallIcon(R.drawable.ic_tile_locked)
            .setColor(0xFFE8102A.toInt())
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setContentIntent(open)
            .setAutoCancel(true)
            .setCategory(NotificationCompat.CATEGORY_ALARM)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setShowWhen(true)
        // Shows when it happened on the laptop, which matters for alerts caught up on later.
        at?.let { runCatching { builder.setWhen(java.time.OffsetDateTime.parse(it).toInstant().toEpochMilli()) } }
        extra(builder)
        NotificationManagerCompat.from(this).notify(id, builder.build())
    }

    private fun ongoing(text: String): Notification {
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        return NotificationCompat.Builder(this, CHANNEL_WATCH)
            .setSmallIcon(R.drawable.ic_tile_locked)
            .setContentTitle("Iraac's Lock")
            .setContentText(text)
            .setOngoing(true)
            .setSilent(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .setContentIntent(open)
            .build()
    }

    private fun updateOngoing(text: String) {
        status.value = text
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        NotificationManagerCompat.from(this).notify(ONGOING_ID, ongoing(text))
    }

    private fun onWifi(): Boolean {
        val connectivity = getSystemService(ConnectivityManager::class.java)
        val caps = connectivity?.getNetworkCapabilities(connectivity.activeNetwork) ?: return true
        return caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)
    }

    companion object {
        private const val ONGOING_ID = 1
        private const val STATUS_ID = 2
        // Low (silent, but listed) rather than minimum, which some phones hide completely.
        private const val CHANNEL_WATCH = "watching_v2"
        private const val CHANNEL_ALERTS = "alerts"
        private const val CHANNEL_STATUS = "status"
        private const val OFFLINE_AFTER_MS = 5 * 60_000L

        private val status = MutableStateFlow("Not running")

        /** What the background connection is doing, for the Alerts screen. */
        val state: StateFlow<String> = status

        fun createChannels(context: Context) {
            val manager = context.getSystemService(NotificationManager::class.java) ?: return
            manager.deleteNotificationChannel("watching")
            manager.createNotificationChannels(listOf(
                NotificationChannel(CHANNEL_WATCH, "Staying connected", NotificationManager.IMPORTANCE_LOW).apply {
                    description = "The quiet notification shown while the app stays connected to the laptop"
                    setShowBadge(false)
                },
                NotificationChannel(CHANNEL_ALERTS, "Laptop alerts", NotificationManager.IMPORTANCE_HIGH).apply {
                    description = "Wrong passwords, unlocks and other events on the laptop"
                },
                NotificationChannel(CHANNEL_STATUS, "Laptop online or offline", NotificationManager.IMPORTANCE_DEFAULT),
            ))
        }

        /** Starts or stops the service to match the alert settings. */
        fun sync(context: Context) {
            val app = context.applicationContext
            val wanted = AlertPrefs(app).background && LaptopRepository(app).load() != null
            val intent = Intent(app, AlertService::class.java)
            if (wanted) {
                runCatching { ContextCompat.startForegroundService(app, intent) }
                    .onFailure { status.value = "Couldn't start: ${it.javaClass.simpleName} ${it.message ?: ""}".trim() }
            } else app.stopService(intent)
        }
    }
}

/** Starts the alert connection again after the phone restarts, if it was on. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) AlertService.sync(context)
    }
}
