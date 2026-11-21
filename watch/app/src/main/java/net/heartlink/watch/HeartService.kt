package net.heartlink.watch

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.PowerManager
import android.os.SystemClock
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleService
import androidx.lifecycle.lifecycleScope
import androidx.wear.ongoing.OngoingActivity
import androidx.wear.ongoing.Status
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject

/**
 * Foreground service: reads the heart sensor and streams each reading to the PC hub over Wi-Fi.
 * Runs with an ongoing notification so Wear OS doesn't stop it while you play, and reconnects
 * on its own when Wi-Fi drops.
 */
class HeartService : LifecycleService() {
    private lateinit var prefs: Prefs
    private lateinit var wifi: WifiLink
    private var source: HeartSource? = null
    private var connectJob: Job? = null
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var ongoing: OngoingActivity? = null

    @Volatile private var socket: WebSocket? = null
    @Volatile private var authenticated = false
    private var lastSentAt = 0L
    private var lastNotifiedAt = 0L

    override fun onCreate() {
        super.onCreate()
        prefs = Prefs(this)
        wifi = WifiLink(this)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        super.onStartCommand(intent, flags, startId)
        if (intent?.action == ACTION_STOP) {
            stopSelf()
            return START_NOT_STICKY
        }
        if (LinkState.streaming.value) return START_STICKY

        val host = prefs.host
        val token = prefs.token
        if (host.isNullOrBlank() || token.isNullOrBlank()) {
            LinkState.conn.value = Conn.NotPaired
            stopSelf()
            return START_NOT_STICKY
        }

        createChannel()
        val builder = notificationBuilder("Starting…")
        try {
            ServiceCompat.startForeground(this, NOTIF_ID, builder.build(), ServiceInfo.FOREGROUND_SERVICE_TYPE_HEALTH)
        } catch (e: Exception) {
            Log.e(TAG, "startForeground failed", e)
            LinkState.detail.value = "Allow heart rate permission"
            stopSelf()
            return START_NOT_STICKY
        }
        ongoing = OngoingActivity.Builder(this, NOTIF_ID, builder)
            .setStaticIcon(R.drawable.ic_heart)
            .setTouchIntent(openAppIntent())
            .setStatus(Status.Builder().addTemplate("HeartLink").build())
            .build()
            .also { it.apply(this) }

        acquireLocks()
        LinkState.streaming.value = true
        LinkState.sent.value = 0

        val src = if (prefs.sensorSource == "raw") RawSensorSource(this) else HealthServicesSource(this)
        source = src
        src.start(onBpm = ::onBpm, onStatus = { LinkState.detail.value = it })

        connectJob = lifecycleScope.launch { connectLoop(host, prefs.port, token) }
        return START_STICKY
    }

    // ---------------------------------------------------------------- connection
    private suspend fun connectLoop(host: String, port: Int, token: String) {
        var attempt = 0
        while (lifecycleScope.isActive) {
            LinkState.conn.value = if (attempt == 0) Conn.WaitingForWifi else Conn.Reconnecting
            val network = wifi.await()
            if (network == null) {
                LinkState.detail.value = "No Wi-Fi"
                delay(backoff(attempt++))
                continue
            }

            LinkState.conn.value = if (attempt == 0) Conn.Connecting else Conn.Reconnecting
            val closed = CompletableDeferred<Boolean>() // true = not paired, stop trying
            val request = Request.Builder().url(HubApi.url(host, port)).build()
            socket = HubApi.client(network).newWebSocket(request, object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    webSocket.send(JSONObject().put("type", "hello").put("token", token).put("device", HubApi.deviceName).toString())
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    val o = runCatching { JSONObject(text) }.getOrNull() ?: return
                    when (o.optString("type")) {
                        "welcome" -> {
                            authenticated = true
                            attempt = 0
                            LinkState.conn.value = Conn.Connected
                            o.optString("pc").takeIf { it.isNotBlank() }?.let { prefs.pcName = it }
                            notify(force = true)
                        }
                        "error" -> {
                            val code = o.optString("code")
                            LinkState.detail.value = o.optString("message", code)
                            if (code == "unknown_token") closed.complete(true)
                        }
                    }
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) { closed.complete(false) }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    LinkState.detail.value = "PC not reachable"
                    Log.w(TAG, "socket failure: ${t.message}")
                    closed.complete(false)
                }
            })

            val notPaired = closed.await()
            authenticated = false
            socket?.cancel()
            socket = null
            if (notPaired) {
                prefs.token = null
                LinkState.conn.value = Conn.NotPaired
                LinkState.detail.value = "PC forgot this watch. Pair again."
                stopSelf()
                return
            }
            LinkState.conn.value = Conn.Reconnecting
            notify(force = true)
            delay(backoff(attempt++))
        }
    }

    private fun backoff(attempt: Int): Long = longArrayOf(1000, 2000, 4000, 8000, 10_000)[attempt.coerceIn(0, 4)]

    private fun onBpm(bpm: Int) {
        LinkState.bpm.value = bpm
        val now = SystemClock.elapsedRealtime()
        if (now - lastSentAt < 900) return // about one reading per second is plenty
        lastSentAt = now
        val ws = socket
        if (authenticated && ws != null) {
            val msg = JSONObject()
                .put("type", "hr")
                .put("bpm", bpm)
                .put("t", System.currentTimeMillis())
            if (ws.send(msg.toString())) LinkState.sent.value = LinkState.sent.value + 1
        }
        notify(force = false)
    }

    // ---------------------------------------------------------------- notification
    private fun createChannel() {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Heart rate streaming", NotificationManager.IMPORTANCE_LOW))
    }

    private fun statusLine(): String {
        val bpm = LinkState.bpm.value?.let { "♥ $it" } ?: "♥ --"
        val conn = when (LinkState.conn.value) {
            Conn.Connected -> "Connected to ${prefs.pcName ?: "PC"}"
            Conn.WaitingForWifi -> "Waiting for Wi-Fi"
            Conn.Connecting -> "Connecting…"
            Conn.Reconnecting -> "Reconnecting…"
            Conn.NotPaired -> "Not paired"
            Conn.Stopped -> "Stopped"
        }
        return "$bpm · $conn"
    }

    private fun notificationBuilder(text: String) = NotificationCompat.Builder(this, CHANNEL)
        .setSmallIcon(R.drawable.ic_heart)
        .setContentTitle("HeartLink")
        .setContentText(text)
        .setOngoing(true)
        .setOnlyAlertOnce(true)
        .setCategory(NotificationCompat.CATEGORY_WORKOUT)
        .setContentIntent(openAppIntent())
        .addAction(0, "Stop", PendingIntent.getService(
            this, 1, Intent(this, HeartService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))

    /** Updates the notification at most every 10 s (or right away when the connection changes). */
    private fun notify(force: Boolean) {
        val now = SystemClock.elapsedRealtime()
        if (!force && now - lastNotifiedAt < 10_000) return
        lastNotifiedAt = now
        val line = statusLine()
        runCatching {
            getSystemService(NotificationManager::class.java).notify(NOTIF_ID, notificationBuilder(line).build())
            ongoing?.update(this, Status.Builder().addTemplate(line).build())
        }
    }

    private fun openAppIntent(): PendingIntent = PendingIntent.getActivity(
        this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    // ---------------------------------------------------------------- locks
    private fun acquireLocks() {
        wakeLock = getSystemService(PowerManager::class.java)
            .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "HeartLink:stream")
            .apply { setReferenceCounted(false); acquire(12 * 60 * 60 * 1000L) }
        @Suppress("DEPRECATION")
        wifiLock = getSystemService(WifiManager::class.java)
            .createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "HeartLink:wifi")
            .apply { setReferenceCounted(false); acquire() }
    }

    override fun onDestroy() {
        connectJob?.cancel()
        source?.stop()
        source = null
        socket?.let { runCatching { it.send("""{"type":"bye"}"""); it.close(1000, "stopped") } }
        socket = null
        authenticated = false
        wifi.release()
        runCatching { wakeLock?.release() }
        runCatching { wifiLock?.release() }
        LinkState.streaming.value = false
        if (LinkState.conn.value != Conn.NotPaired) LinkState.conn.value = Conn.Stopped
        LinkState.bpm.value = null
        super.onDestroy()
    }

    companion object {
        private const val TAG = "HeartLink"
        private const val CHANNEL = "stream"
        private const val NOTIF_ID = 1
        const val ACTION_STOP = "net.heartlink.watch.STOP"

        fun start(context: Context) =
            ContextCompat.startForegroundService(context, Intent(context, HeartService::class.java))

        fun stop(context: Context) {
            context.stopService(Intent(context, HeartService::class.java))
        }
    }
}
