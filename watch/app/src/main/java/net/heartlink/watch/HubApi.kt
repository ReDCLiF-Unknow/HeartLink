package net.heartlink.watch

import android.net.Network
import android.os.Build
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resume

data class FoundHub(val host: String, val port: Int, val name: String)

sealed class PairOutcome {
    data class Paired(val token: String, val pcName: String) : PairOutcome()
    data class Failed(val reason: String) : PairOutcome()
}

/** Finding the PC and pairing with it. See docs/protocol.md in the repo. */
object HubApi {
    val deviceName: String =
        listOf(Build.MANUFACTURER, Build.MODEL).joinToString(" ").trim().ifBlank { "Wear OS watch" }

    fun client(network: Network?): OkHttpClient = OkHttpClient.Builder()
        .apply { network?.let { socketFactory(it.socketFactory) } }
        .connectTimeout(6, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.SECONDS)
        .pingInterval(10, TimeUnit.SECONDS)
        .build()

    fun url(host: String, port: Int) = "ws://$host:$port/ws"

    /** Broadcasts "HEARTLINK?" on UDP 8766 and collects replies for [listenMs]. */
    suspend fun discover(network: Network?, listenMs: Int = 2500): List<FoundHub> = withContext(Dispatchers.IO) {
        val found = linkedMapOf<String, FoundHub>()
        DatagramSocket().use { socket ->
            network?.bindSocket(socket)
            socket.broadcast = true
            socket.soTimeout = 300
            val msg = "HEARTLINK?".toByteArray()
            val buf = ByteArray(512)
            val end = System.currentTimeMillis() + listenMs
            var nextSend = 0L
            while (System.currentTimeMillis() < end) {
                if (System.currentTimeMillis() >= nextSend) {
                    runCatching {
                        socket.send(DatagramPacket(msg, msg.size, InetAddress.getByName("255.255.255.255"), Prefs.DISCOVERY_PORT))
                    }
                    nextSend = System.currentTimeMillis() + 800
                }
                try {
                    val p = DatagramPacket(buf, buf.size)
                    socket.receive(p)
                    val parts = String(p.data, 0, p.length).trim().split(" ", limit = 3)
                    if (parts.size >= 2 && parts[0] == "HEARTLINK!") {
                        val port = parts[1].toIntOrNull() ?: continue
                        val host = p.address.hostAddress ?: continue
                        found[host] = FoundHub(host, port, parts.getOrElse(2) { host })
                    }
                } catch (_: SocketTimeoutException) {
                }
            }
        }
        found.values.toList()
    }

    /** Opens a WebSocket, sends the pairing code and waits for the token. */
    suspend fun pair(network: Network?, host: String, port: Int, code: String): PairOutcome = try {
        withTimeout(12_000) {
            suspendCancellableCoroutine { cont ->
                val request = Request.Builder().url(url(host, port)).build()
                val ws = client(network).newWebSocket(request, object : WebSocketListener() {
                    override fun onOpen(webSocket: WebSocket, response: Response) {
                        webSocket.send(JSONObject().put("type", "pair").put("code", code).put("device", deviceName).toString())
                    }

                    override fun onMessage(webSocket: WebSocket, text: String) {
                        val o = runCatching { JSONObject(text) }.getOrNull() ?: return
                        val outcome = when (o.optString("type")) {
                            "paired" -> PairOutcome.Paired(o.getString("token"), o.optString("pc", host))
                            "error" -> PairOutcome.Failed(
                                when (o.optString("code")) {
                                    "wrong_code" -> "Wrong code"
                                    "locked" -> "Too many tries. Wait 1 min."
                                    else -> o.optString("message", "Refused")
                                }
                            )
                            else -> return
                        }
                        webSocket.close(1000, "paired")
                        if (cont.isActive) cont.resume(outcome)
                    }

                    override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                        if (cont.isActive) cont.resume(PairOutcome.Failed("Can't reach PC: ${t.message ?: t.javaClass.simpleName}"))
                    }
                })
                cont.invokeOnCancellation { ws.cancel() }
            }
        }
    } catch (e: Exception) {
        PairOutcome.Failed("Timed out. Same Wi-Fi? Firewall?")
    }
}
