package net.heartlink.watch

import android.content.Context

/** The paired PC and the watch's own settings. */
class Prefs(context: Context) {
    private val p = context.getSharedPreferences("heartlink", Context.MODE_PRIVATE)

    var host: String?
        get() = p.getString("host", null)
        set(v) = p.edit().putString("host", v).apply()

    var port: Int
        get() = p.getInt("port", DEFAULT_PORT)
        set(v) = p.edit().putInt("port", v).apply()

    var pcName: String?
        get() = p.getString("pcName", null)
        set(v) = p.edit().putString("pcName", v).apply()

    /** Long secret token the PC gave us when pairing. */
    var token: String?
        get() = p.getString("token", null)
        set(v) = p.edit().putString("token", v).apply()

    /**
     * "raw" = Android heart rate sensor directly (default: tested on a Galaxy Watch8 / Wear OS 6, it keeps
     * delivering about 1 reading/s with the screen off), "health" = Health Services MeasureClient
     * (pauses while the screen is off on that watch).
     */
    var sensorSource: String
        get() = p.getString("sensor", "raw") ?: "raw"
        set(v) = p.edit().putString("sensor", v).apply()

    var keepScreenOn: Boolean
        get() = p.getBoolean("keepScreenOn", false)
        set(v) = p.edit().putBoolean("keepScreenOn", v).apply()

    val isPaired: Boolean get() = !host.isNullOrBlank() && !token.isNullOrBlank()

    fun forgetPc() = p.edit().remove("host").remove("token").remove("pcName").apply()

    companion object {
        const val DEFAULT_PORT = 8765
        const val DISCOVERY_PORT = 8766
    }
}
