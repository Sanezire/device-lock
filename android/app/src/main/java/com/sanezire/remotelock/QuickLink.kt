package com.sanezire.remotelock

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import com.sanezire.remotelock.protocol.Credential
import com.sanezire.remotelock.protocol.Event
import com.sanezire.remotelock.protocol.LockClient
import com.sanezire.remotelock.protocol.LockStatus
import com.sanezire.remotelock.protocol.PairingInfo
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/** What the widgets and the tile show. Kept on disk so they can draw without connecting. */
data class QuickState(
    val linked: Boolean,
    val name: String,
    /** Null when the laptop couldn't be reached. */
    val status: LockStatus?,
    val checkedAt: Long,
    /** "LOCKING…" or "UNLOCKING…" while a command is on its way. */
    val busy: String? = null,
    val error: String? = null,
)

/**
 * One short connection for the widgets and the tile: read the lock state, optionally send lock or unlock,
 * then hang up. The app itself keeps its own connection only while it's on screen.
 */
object QuickLink {
    private const val PREFS = "quick"

    fun load(context: Context): QuickState {
        val laptop = LaptopRepository(context).load()
        val p = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val known = p.getBoolean("known", false)
        return QuickState(
            linked = laptop != null,
            name = laptop?.name ?: "Laptop",
            status = if (known) LockStatus(p.getBoolean("locked", false), p.getBoolean("windowsLocked", false)) else null,
            checkedAt = p.getLong("at", 0),
            busy = p.getString("busy", null),
            error = p.getString("error", null),
        )
    }

    /** Called by the app whenever it learns the state, so the widgets agree with it. */
    fun remember(context: Context, status: LockStatus?) {
        save(context, status, busy = null, error = null)
        QuickWidgets.updateAll(context)
        LaptopTileService.refresh(context)
    }

    fun setBusy(context: Context, busy: String) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString("busy", busy).remove("error").apply()
        QuickWidgets.updateAll(context)
    }

    fun clear(context: Context) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().clear().apply()
        QuickWidgets.updateAll(context)
        LaptopTileService.refresh(context)
    }

    private fun save(context: Context, status: LockStatus?, busy: String?, error: String?) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            .putBoolean("known", status != null)
            .putBoolean("locked", status?.locked ?: false)
            .putBoolean("windowsLocked", status?.windowsLocked ?: false)
            .putLong("at", System.currentTimeMillis())
            .putString("busy", busy)
            .putString("error", error)
            .apply()
    }

    /**
     * Connects, runs [command] ("lock", "unlock" or null to only check) and saves the outcome.
     * Finishes within about 8 seconds, so it fits inside a broadcast receiver.
     * @return An error to show, or null.
     */
    suspend fun run(context: Context, command: String?): String? = withContext(Dispatchers.IO) {
        val app = context.applicationContext
        val laptop = LaptopRepository(app).load() ?: return@withContext "Open Iraac's Lock and link a laptop first."
        val onWifi = onWifi(app)
        // Off Wi-Fi the home addresses can't answer, so try Tailscale first.
        val hosts = laptop.hosts.sortedBy { PairingInfo.isTailnet(it) == onWifi }
        var status: LockStatus? = null
        var error: String? = null
        val finished = withTimeoutOrNull(8_000) {
            for (host in hosts) {
                val events = Channel<Event>(Channel.UNLIMITED)
                val client = LockClient(host, laptop.port, laptop.fingerprint, Credential.Paired(laptop.deviceId), KeystoreKey()) {
                    events.trySend(it)
                }
                try {
                    var seq: Long? = null
                    var answered = command == null
                    for (event in events) {
                        when (event) {
                            is Event.Ready -> {
                                status = event.status
                                if (command == null) break
                                seq = client.send(command)
                            }
                            is Event.Status -> { status = event.status; if (answered) break }
                            is Event.Result -> if (event.seq == seq) {
                                answered = true
                                if (!event.ok) { error = event.error ?: "The laptop refused."; break }
                                // Wait for the status push that follows, unless nothing changed.
                                if (status?.locked == (command == "lock")) break
                            }
                            is Event.Rejected -> { error = "The laptop removed this phone. Open the app to link again."; break }
                            is Event.Closed -> break
                            else -> {}
                        }
                    }
                } finally {
                    client.close()
                }
                if (status != null || error != null) break
            }
            true
        }
        if (finished == null && status == null && error == null) error = "Couldn't reach ${laptop.name}."
        if (status == null && error == null) error = "Couldn't reach ${laptop.name}."
        save(app, status, busy = null, error = error)
        QuickWidgets.updateAll(app)
        LaptopTileService.refresh(app)
        error
    }

    private fun onWifi(context: Context): Boolean {
        val connectivity = context.getSystemService(ConnectivityManager::class.java)
        val caps = connectivity?.getNetworkCapabilities(connectivity.activeNetwork) ?: return true
        return caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)
    }
}
