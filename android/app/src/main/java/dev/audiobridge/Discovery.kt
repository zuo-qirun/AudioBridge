package dev.audiobridge

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import java.net.Inet4Address
import java.util.concurrent.ConcurrentHashMap

@Suppress("DEPRECATION")
class Discovery(context: Context, val changed: () -> Unit = {}) : NsdManager.DiscoveryListener {
    private val manager = context.getSystemService(NsdManager::class.java)
    val hosts = ConcurrentHashMap<String, String>()
    fun start() {
        runCatching { manager.discoverServices("_audiobridge._tcp.", NsdManager.PROTOCOL_DNS_SD, this) }
    }
    fun close() { runCatching { manager.stopServiceDiscovery(this) } }
    override fun onServiceFound(info: NsdServiceInfo) {
        runCatching {
            manager.resolveService(info, object : NsdManager.ResolveListener {
                override fun onServiceResolved(result: NsdServiceInfo) {
                    val host = result.host as? Inet4Address ?: return
                    if (result.port != PORT) return
                    hosts[info.serviceName] = host.hostAddress ?: return
                    changed()
                }
                override fun onResolveFailed(info: NsdServiceInfo, code: Int) {}
            })
        }
    }
    override fun onServiceLost(info: NsdServiceInfo) { hosts.remove(info.serviceName); changed() }
    override fun onDiscoveryStarted(type: String) {}
    override fun onDiscoveryStopped(type: String) {}
    override fun onStartDiscoveryFailed(type: String, code: Int) { close() }
    override fun onStopDiscoveryFailed(type: String, code: Int) {}
}
