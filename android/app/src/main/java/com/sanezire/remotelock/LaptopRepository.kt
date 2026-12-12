package com.sanezire.remotelock

import android.content.Context

data class SavedLaptop(
    val id: String,
    val name: String,
    val hosts: List<String>,
    val port: Int,
    val fingerprint: String,
    val deviceId: String,
    /** For waking it from sleep (wake-on-LAN). */
    val macs: List<String> = emptyList(),
)

/** The one paired laptop. Nothing here is secret: the private key stays in the Keystore. */
class LaptopRepository(context: Context) {
    private val prefs = context.getSharedPreferences("laptop", Context.MODE_PRIVATE)

    fun load(): SavedLaptop? {
        val id = prefs.getString("id", null) ?: return null
        return SavedLaptop(
            id,
            prefs.getString("name", "Laptop")!!,
            prefs.getString("hosts", "")!!.split(',').filter { it.isNotEmpty() },
            prefs.getInt("port", 0),
            prefs.getString("fingerprint", "")!!,
            prefs.getString("deviceId", "")!!,
            prefs.getString("macs", "")!!.split(',').filter { it.isNotEmpty() },
        )
    }

    fun save(laptop: SavedLaptop) {
        prefs.edit()
            .putString("id", laptop.id)
            .putString("name", laptop.name)
            .putString("hosts", laptop.hosts.joinToString(","))
            .putInt("port", laptop.port)
            .putString("fingerprint", laptop.fingerprint)
            .putString("deviceId", laptop.deviceId)
            .putString("macs", laptop.macs.joinToString(","))
            .apply()
    }

    fun clear() = prefs.edit().clear().apply()
}
