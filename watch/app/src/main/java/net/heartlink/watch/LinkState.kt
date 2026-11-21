package net.heartlink.watch

import kotlinx.coroutines.flow.MutableStateFlow

enum class Conn { Stopped, WaitingForWifi, Connecting, Connected, Reconnecting, NotPaired }

/** Shared live state between the service (writer) and the screen (reader). */
object LinkState {
    val streaming = MutableStateFlow(false)
    val bpm = MutableStateFlow<Int?>(null)
    val conn = MutableStateFlow(Conn.Stopped)
    /** Short human-readable detail: sensor state or the last error. */
    val detail = MutableStateFlow("")
    val sent = MutableStateFlow(0L)
}
