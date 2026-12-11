package com.sanezire.remotelock

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.wifi.WifiManager
import android.os.Handler
import android.os.Looper
import com.sanezire.remotelock.protocol.PairingInfo
import com.sanezire.remotelock.protocol.Protocol
import java.net.Inet4Address

data class FoundLaptop(val id: String, val name: String, val host: String, val port: Int)

/**
 * mDNS browsing. Results are only hints for where to connect: identity is proven by the
 * pinned certificate, so a fake advertisement cannot impersonate the laptop.
 */
class Discovery(context: Context, private val onChange: (List<FoundLaptop>) -> Unit) {
    private val nsd = context.getSystemService(NsdManager::class.java)
    private val wifi = context.applicationContext.getSystemService(WifiManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    private val found = mutableMapOf<String, FoundLaptop>() // keyed by service name
    private val pending = ArrayDeque<NsdServiceInfo>()
    private var resolving = false
    private var listener: NsdManager.DiscoveryListener? = null
    private var multicast: WifiManager.MulticastLock? = null

    fun start() {
        if (listener != null) return
        multicast = wifi?.createMulticastLock("remotelock")?.apply { acquire() }
        val next = object : NsdManager.DiscoveryListener {
            override fun onServiceFound(info: NsdServiceInfo) {
                main.post { pending.add(info); resolveNext() }
            }
            override fun onServiceLost(info: NsdServiceInfo) {
                main.post { if (found.remove(info.serviceName) != null) publish() }
            }
            override fun onDiscoveryStarted(serviceType: String) {}
            override fun onDiscoveryStopped(serviceType: String) {}
            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {}
            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {}
        }
        listener = next
        runCatching { nsd.discoverServices(Protocol.SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, next) }
    }

    fun stop() {
        listener?.let { runCatching { nsd.stopServiceDiscovery(it) } }
        listener = null
        multicast?.let { if (it.isHeld) it.release() }
        multicast = null
        pending.clear()
        found.clear()
        publish()
    }

    // Older Android versions can resolve only one service at a time.
    @Suppress("DEPRECATION")
    private fun resolveNext() {
        if (resolving) return
        val info = pending.removeFirstOrNull() ?: return
        resolving = true
        val callback = object : NsdManager.ResolveListener {
            override fun onResolveFailed(failed: NsdServiceInfo, errorCode: Int) {
                main.post { resolving = false; resolveNext() }
            }
            override fun onServiceResolved(resolved: NsdServiceInfo) {
                main.post {
                    resolving = false
                    val host = (resolved.host as? Inet4Address)?.hostAddress
                    val id = resolved.attributes["id"]?.decodeToString()
                    if (listener != null && id != null && host != null && PairingInfo.isLocalIpv4(host)) {
                        val name = resolved.attributes["name"]?.decodeToString() ?: "Laptop"
                        found[resolved.serviceName] = FoundLaptop(id, name, host, resolved.port)
                        publish()
                    }
                    resolveNext()
                }
            }
        }
        runCatching { nsd.resolveService(info, callback) }.onFailure { resolving = false }
    }

    private fun publish() = onChange(found.values.toList())
}
