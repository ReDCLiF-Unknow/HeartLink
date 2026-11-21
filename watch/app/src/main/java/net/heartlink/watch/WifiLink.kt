package net.heartlink.watch

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.util.Log
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeoutOrNull

/**
 * Asks Wear OS for a real Wi-Fi network. Watches normally route traffic over Bluetooth through the
 * phone, which cannot reach the PC on the home network; requesting Wi-Fi turns it on and keeps it up
 * for as long as the request is held. Sockets are then bound to that network.
 */
class WifiLink(context: Context) {
    private val cm = context.getSystemService(ConnectivityManager::class.java)
    private val network = MutableStateFlow<Network?>(null)
    private var callback: ConnectivityManager.NetworkCallback? = null

    val current: Network? get() = network.value

    fun request() {
        if (callback != null) return
        val cb = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(n: Network) { network.value = n }
            override fun onLost(n: Network) { if (network.value == n) network.value = null }
        }
        val req = NetworkRequest.Builder()
            .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
            .build()
        try {
            cm.requestNetwork(req, cb)
            callback = cb
        } catch (e: Exception) {
            Log.w(TAG, "Wi-Fi request failed", e)
        }
    }

    /** Waits until Wi-Fi is up (requests it if needed). Returns null on timeout. */
    suspend fun await(timeoutMs: Long = 15_000): Network? {
        request()
        return withTimeoutOrNull(timeoutMs) { network.filterNotNull().first() }
    }

    fun release() {
        callback?.let { runCatching { cm.unregisterNetworkCallback(it) } }
        callback = null
        network.value = null
    }

    companion object { private const val TAG = "HeartLink" }
}
