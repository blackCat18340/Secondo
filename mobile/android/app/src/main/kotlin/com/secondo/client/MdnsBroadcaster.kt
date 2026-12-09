package com.secondo.client

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo

/**
 * Registers the receiver's `_secondo._tcp` NSD service through Android's
 * system [NsdManager] without acquiring a [android.net.wifi.WifiManager.MulticastLock].
 *
 * System `mdnsd` / `NsdService` handles mDNS announcements on behalf of the app,
 * so the Wi-Fi hardware multicast filter stays active when the device sleeps.
 */
internal class MdnsBroadcaster(private val context: Context) {
    private val gate = Any()
    private var manager: NsdManager? = null
    private var current: NsdManager.RegistrationListener? = null
    private var allowed = true

    fun setAllowed(enabled: Boolean) {
        val toStop: Pair<NsdManager?, NsdManager.RegistrationListener?> = synchronized(gate) {
            allowed = enabled
            if (enabled) {
                null to null
            } else {
                val prev = current
                current = null
                manager to prev
            }
        }
        unregisterSafely(toStop.first, toStop.second)
    }

    fun start(
        name: String,
        type: String,
        port: Int,
        attributes: Map<String, String>,
    ) {
        val nsd = synchronized(gate) {
            if (!allowed) return
            manager ?: (context.getSystemService(Context.NSD_SERVICE) as? NsdManager)?.also {
                manager = it
            }
        } ?: throw IllegalStateException("Android NsdManager is unavailable.")

        val service = NsdServiceInfo().apply {
            serviceName = name.trim().ifEmpty { "Secondo" }
            serviceType = type
            this.port = port
            for ((key, value) in attributes) {
                if (key.isNotEmpty()) {
                    setAttribute(key, value)
                }
            }
        }

        val listener = object : NsdManager.RegistrationListener {
            override fun onServiceRegistered(serviceInfo: NsdServiceInfo) {
                val stale = synchronized(gate) {
                    current !== this || !allowed
                }
                if (stale) {
                    unregisterSafely(nsd, this)
                }
            }

            override fun onRegistrationFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {
                synchronized(gate) {
                    if (current === this) current = null
                }
            }

            override fun onServiceUnregistered(serviceInfo: NsdServiceInfo) {
                synchronized(gate) {
                    if (current === this) current = null
                }
            }

            override fun onUnregistrationFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {
                synchronized(gate) {
                    if (current === this) current = null
                }
            }
        }

        val previous = synchronized(gate) {
            if (!allowed) return
            val prev = current
            current = listener
            prev
        }
        unregisterSafely(nsd, previous)

        try {
            nsd.registerService(service, NsdManager.PROTOCOL_DNS_SD, listener)
        } catch (error: Exception) {
            synchronized(gate) {
                if (current === listener) current = null
            }
            throw error
        }

        val cancelledWhileRegistering = synchronized(gate) {
            if (current === listener && !allowed) {
                current = null
                true
            } else {
                false
            }
        }
        if (cancelledWhileRegistering) {
            unregisterSafely(nsd, listener)
        }
    }

    fun stop() {
        val toStop = synchronized(gate) {
            val prev = current
            current = null
            manager to prev
        }
        unregisterSafely(toStop.first, toStop.second)
    }

    private fun unregisterSafely(
        nsd: NsdManager?,
        listener: NsdManager.RegistrationListener?,
    ) {
        if (nsd == null || listener == null) return
        runCatching { nsd.unregisterService(listener) }
    }
}
