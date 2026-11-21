package net.heartlink.watch

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.wear.compose.foundation.lazy.ScalingLazyColumn
import androidx.wear.compose.foundation.lazy.ScalingLazyListScope
import androidx.wear.compose.foundation.lazy.items
import androidx.wear.compose.foundation.lazy.rememberScalingLazyListState
import androidx.wear.compose.material.Button
import androidx.wear.compose.material.ButtonDefaults
import androidx.wear.compose.material.Chip
import androidx.wear.compose.material.ChipDefaults
import androidx.wear.compose.material.CircularProgressIndicator
import androidx.wear.compose.material.CompactButton
import androidx.wear.compose.material.MaterialTheme
import androidx.wear.compose.material.PositionIndicator
import androidx.wear.compose.material.Scaffold
import androidx.wear.compose.material.Switch
import androidx.wear.compose.material.Text
import androidx.wear.compose.material.TimeText
import androidx.wear.compose.material.ToggleChip

private val HeartRed = Color(0xFFFF4D6D)
private val OkGreen = Color(0xFF3DDC84)
private val WarnAmber = Color(0xFFFFB020)
private val Muted = Color(0xFF9C9CAB)

/** Which screen is showing. Pairing is a short wizard: search → (address) → code → result. */
private sealed class Screen {
    data object Home : Screen()
    data object Settings : Screen()
    data object Search : Screen()
    data object EnterAddress : Screen()
    data class EnterCode(val host: String, val port: Int, val name: String) : Screen()
    data class Pairing(val host: String, val port: Int, val name: String, val code: String) : Screen()
    data class Result(val ok: Boolean, val message: String, val retry: Screen?) : Screen()
}

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent { MaterialTheme { HeartLinkApp(this) } }
    }

    fun keepScreenOn(on: Boolean) {
        if (on) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
    }
}

private fun heartPermissions(): Array<String> = buildList {
    add(Manifest.permission.BODY_SENSORS)
    if (Build.VERSION.SDK_INT >= 33) add(Manifest.permission.POST_NOTIFICATIONS)
    if (Build.VERSION.SDK_INT >= 36) add("android.permission.health.READ_HEART_RATE")
}.toTypedArray()

private fun hasHeartPermission(activity: ComponentActivity): Boolean {
    fun granted(p: String) = ContextCompat.checkSelfPermission(activity, p) == PackageManager.PERMISSION_GRANTED
    return granted(Manifest.permission.BODY_SENSORS) ||
        (Build.VERSION.SDK_INT >= 36 && granted("android.permission.health.READ_HEART_RATE"))
}

@Composable
private fun HeartLinkApp(activity: MainActivity) {
    val context = LocalContext.current
    val prefs = remember { Prefs(context) }
    val wifi = remember { WifiLink(context) }
    DisposableEffect(Unit) { onDispose { wifi.release() } }

    var screen by remember { mutableStateOf<Screen>(if (prefs.isPaired) Screen.Home else Screen.Search) }
    var paired by remember { mutableStateOf(prefs.isPaired) }
    var permissionNote by remember { mutableStateOf("") }

    val streaming by LinkState.streaming.collectAsStateWithLifecycle()
    var keepOn by remember { mutableStateOf(prefs.keepScreenOn) }
    LaunchedEffect(streaming, keepOn) { activity.keepScreenOn(streaming && keepOn) }

    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        if (hasHeartPermission(activity)) {
            permissionNote = ""
            HeartService.start(context)
        } else {
            permissionNote = "Heart rate permission is needed"
        }
    }

    fun startStreaming() {
        if (hasHeartPermission(activity)) HeartService.start(context)
        else permissionLauncher.launch(heartPermissions())
    }

    BackHandler(enabled = screen != Screen.Home) { screen = Screen.Home }

    when (val s = screen) {
        Screen.Home -> HomeScreen(
            paired = paired,
            permissionNote = permissionNote,
            onStart = ::startStreaming,
            onStop = { HeartService.stop(context) },
            onPair = { screen = Screen.Search },
            onSettings = { screen = Screen.Settings },
        )

        Screen.Settings -> SettingsScreen(
            prefs = prefs,
            keepOn = keepOn,
            onKeepOn = { keepOn = it; prefs.keepScreenOn = it },
            onPair = { HeartService.stop(context); screen = Screen.Search },
            onForget = { HeartService.stop(context); prefs.forgetPc(); paired = false; screen = Screen.Home },
            onBack = { screen = Screen.Home },
        )

        Screen.Search -> SearchScreen(
            wifi = wifi,
            onPick = { screen = Screen.EnterCode(it.host, it.port, it.name) },
            onManual = { screen = Screen.EnterAddress },
            onBack = { screen = Screen.Home },
        )

        Screen.EnterAddress -> NumPadScreen(
            title = "PC address (see PC app)",
            allowDot = true,
            maxLength = 15,
            isValid = { it.matches(Regex("""\d{1,3}(\.\d{1,3}){3}""")) },
            format = { it },
            onDone = { screen = Screen.EnterCode(it, Prefs.DEFAULT_PORT, it) },
        )

        is Screen.EnterCode -> NumPadScreen(
            title = "Code shown on ${s.name.take(16)}",
            allowDot = false,
            maxLength = 6,
            isValid = { it.length == 6 },
            format = { if (it.length > 3) it.substring(0, 3) + " " + it.substring(3) else it },
            onDone = { screen = Screen.Pairing(s.host, s.port, s.name, it) },
        )

        is Screen.Pairing -> {
            LaunchedEffect(s) {
                val network = wifi.await()
                val outcome = if (network == null) PairOutcome.Failed("Wi-Fi didn't turn on")
                else HubApi.pair(network, s.host, s.port, s.code)
                screen = when (outcome) {
                    is PairOutcome.Paired -> {
                        prefs.host = s.host
                        prefs.port = s.port
                        prefs.token = outcome.token
                        prefs.pcName = outcome.pcName
                        paired = true
                        Screen.Result(true, "Paired with ${outcome.pcName}", null)
                    }
                    is PairOutcome.Failed -> Screen.Result(false, outcome.reason, Screen.EnterCode(s.host, s.port, s.name))
                }
            }
            Busy("Pairing…")
        }

        is Screen.Result -> ResultScreen(s, onOk = { screen = Screen.Home }, onRetry = { screen = s.retry ?: Screen.Search })
    }
}

// ------------------------------------------------------------------ screens

@Composable
private fun ListScreen(content: ScalingLazyListScope.() -> Unit) {
    val listState = rememberScalingLazyListState()
    Scaffold(timeText = { TimeText() }, positionIndicator = { PositionIndicator(scalingLazyListState = listState) }) {
        ScalingLazyColumn(
            state = listState,
            modifier = Modifier.fillMaxWidth(),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(6.dp),
            content = content,
        )
    }
}

@Composable
private fun HomeScreen(
    paired: Boolean,
    permissionNote: String,
    onStart: () -> Unit,
    onStop: () -> Unit,
    onPair: () -> Unit,
    onSettings: () -> Unit,
) {
    val streaming by LinkState.streaming.collectAsStateWithLifecycle()
    val bpm by LinkState.bpm.collectAsStateWithLifecycle()
    val conn by LinkState.conn.collectAsStateWithLifecycle()
    val detail by LinkState.detail.collectAsStateWithLifecycle()

    val (dotColor, connText) = when (conn) {
        Conn.Connected -> OkGreen to "Connected to PC"
        Conn.WaitingForWifi -> WarnAmber to "Turning on Wi-Fi…"
        Conn.Connecting -> WarnAmber to "Connecting…"
        Conn.Reconnecting -> WarnAmber to "Reconnecting…"
        Conn.NotPaired -> HeartRed to "Not paired"
        Conn.Stopped -> Muted to if (paired) "Not streaming" else "Not paired yet"
    }

    ListScreen {
        item {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("♥", color = if (streaming) HeartRed else Muted, fontSize = 26.sp)
                Spacer(Modifier.width(6.dp))
                Text(bpm?.toString() ?: "--", fontSize = 46.sp, fontWeight = FontWeight.Bold)
            }
        }
        item {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(8.dp).background(dotColor, CircleShape))
                Spacer(Modifier.width(6.dp))
                Text(connText, fontSize = 13.sp)
            }
        }
        val note = permissionNote.ifBlank { if (streaming) detail else "" }
        if (note.isNotBlank()) item { Text(note, fontSize = 11.sp, color = Muted, textAlign = TextAlign.Center) }
        item {
            if (!paired) {
                Chip(onClick = onPair, label = { Text("Pair with PC") }, colors = ChipDefaults.primaryChipColors(backgroundColor = HeartRed), modifier = Modifier.fillMaxWidth())
            } else {
                Button(
                    onClick = if (streaming) onStop else onStart,
                    modifier = Modifier.size(ButtonDefaults.LargeButtonSize),
                    colors = ButtonDefaults.primaryButtonColors(backgroundColor = if (streaming) Color(0xFF3A3A46) else HeartRed),
                ) { Text(if (streaming) "Stop" else "Start", fontWeight = FontWeight.Bold) }
            }
        }
        item { Chip(onClick = onSettings, label = { Text("Settings") }, colors = ChipDefaults.secondaryChipColors(), modifier = Modifier.fillMaxWidth()) }
    }
}

@Composable
private fun SettingsScreen(
    prefs: Prefs,
    keepOn: Boolean,
    onKeepOn: (Boolean) -> Unit,
    onPair: () -> Unit,
    onForget: () -> Unit,
    onBack: () -> Unit,
) {
    var raw by remember { mutableStateOf(prefs.sensorSource == "raw") }
    ListScreen {
        item { Text("Settings", fontWeight = FontWeight.Bold) }
        item {
            Chip(
                onClick = onPair,
                label = { Text(if (prefs.isPaired) "Pair again" else "Pair with PC") },
                secondaryLabel = if (prefs.pcName != null) { { Text("Now: ${prefs.pcName}", maxLines = 1) } } else null,
                colors = ChipDefaults.primaryChipColors(backgroundColor = HeartRed),
                modifier = Modifier.fillMaxWidth(),
            )
        }
        item {
            ToggleChip(
                checked = raw,
                onCheckedChange = { raw = it; prefs.sensorSource = if (it) "raw" else "health" },
                label = { Text("Raw sensor mode") },
                secondaryLabel = { Text("Keeps working with screen off. Recommended.", maxLines = 2) },
                toggleControl = { Switch(checked = raw) },
                modifier = Modifier.fillMaxWidth(),
            )
        }
        item {
            ToggleChip(
                checked = keepOn,
                onCheckedChange = onKeepOn,
                label = { Text("Keep screen on") },
                secondaryLabel = { Text("While streaming. Uses more battery.", maxLines = 2) },
                toggleControl = { Switch(checked = keepOn) },
                modifier = Modifier.fillMaxWidth(),
            )
        }
        item {
            Text(
                "Tip: set HeartLink's battery use to Unrestricted so Samsung doesn't pause it.",
                fontSize = 11.sp, color = Muted, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 8.dp),
            )
        }
        if (prefs.isPaired) item {
            Chip(onClick = onForget, label = { Text("Forget PC") }, colors = ChipDefaults.secondaryChipColors(), modifier = Modifier.fillMaxWidth())
        }
        item { Chip(onClick = onBack, label = { Text("Back") }, colors = ChipDefaults.secondaryChipColors(), modifier = Modifier.fillMaxWidth()) }
    }
}

@Composable
private fun SearchScreen(wifi: WifiLink, onPick: (FoundHub) -> Unit, onManual: () -> Unit, onBack: () -> Unit) {
    var searching by remember { mutableStateOf(true) }
    var round by remember { mutableStateOf(0) }
    var found by remember { mutableStateOf(emptyList<FoundHub>()) }
    var error by remember { mutableStateOf("") }

    LaunchedEffect(round) {
        searching = true
        error = ""
        val network = wifi.await()
        if (network == null) error = "Wi-Fi didn't turn on"
        else {
            found = HubApi.discover(network)
            if (found.isEmpty()) error = "No PC found. Is HeartLink open on the PC?"
        }
        searching = false
    }

    ListScreen {
        item { Text("Pair with PC", fontWeight = FontWeight.Bold) }
        if (searching) item { Busy("Looking for PCs…", fullScreen = false) }
        if (error.isNotBlank()) item { Text(error, fontSize = 12.sp, color = WarnAmber, textAlign = TextAlign.Center) }
        items(found) { hub ->
            Chip(
                onClick = { onPick(hub) },
                label = { Text(hub.name, maxLines = 1) },
                secondaryLabel = { Text(hub.host) },
                colors = ChipDefaults.primaryChipColors(backgroundColor = HeartRed),
                modifier = Modifier.fillMaxWidth(),
            )
        }
        if (!searching) item {
            Chip(onClick = { round++ }, label = { Text("Search again") }, colors = ChipDefaults.secondaryChipColors(), modifier = Modifier.fillMaxWidth())
        }
        item { Chip(onClick = onManual, label = { Text("Enter address") }, colors = ChipDefaults.secondaryChipColors(), modifier = Modifier.fillMaxWidth()) }
        item { Chip(onClick = onBack, label = { Text("Back") }, colors = ChipDefaults.secondaryChipColors(), modifier = Modifier.fillMaxWidth()) }
    }
}

/** A small number pad that scrolls; works on round screens with the bezel or touch. */
@Composable
private fun NumPadScreen(
    title: String,
    allowDot: Boolean,
    maxLength: Int,
    isValid: (String) -> Boolean,
    format: (String) -> String,
    onDone: (String) -> Unit,
) {
    var value by remember(title) { mutableStateOf("") }
    val rows = listOf(
        listOf("1", "2", "3"),
        listOf("4", "5", "6"),
        listOf("7", "8", "9"),
        listOf(if (allowDot) "." else "", "0", "⌫"),
    )
    ListScreen {
        item { Text(title, fontSize = 12.sp, color = Muted, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 12.dp)) }
        item { Text(format(value).ifEmpty { "–" }, fontSize = 26.sp, fontWeight = FontWeight.Bold) }
        items(rows) { row ->
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                row.forEach { key ->
                    if (key.isEmpty()) Spacer(Modifier.size(48.dp))
                    else CompactButton(onClick = {
                        value = when (key) {
                            "⌫" -> value.dropLast(1)
                            else -> if (value.length < maxLength) value + key else value
                        }
                    }) { Text(key, fontSize = 16.sp) }
                }
            }
        }
        item {
            Chip(
                onClick = { if (isValid(value)) onDone(value) },
                enabled = isValid(value),
                label = { Text("OK") },
                colors = ChipDefaults.primaryChipColors(backgroundColor = HeartRed),
                modifier = Modifier.fillMaxWidth(),
            )
        }
    }
}

@Composable
private fun ResultScreen(s: Screen.Result, onOk: () -> Unit, onRetry: () -> Unit) {
    ListScreen {
        item { Text(if (s.ok) "♥" else "!", fontSize = 30.sp, color = if (s.ok) HeartRed else WarnAmber) }
        item { Text(s.message, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 10.dp)) }
        if (!s.ok) item {
            Chip(onClick = onRetry, label = { Text("Try again") }, colors = ChipDefaults.primaryChipColors(backgroundColor = HeartRed), modifier = Modifier.fillMaxWidth())
        }
        item { Chip(onClick = onOk, label = { Text(if (s.ok) "Done" else "Cancel") }, colors = ChipDefaults.secondaryChipColors(), modifier = Modifier.fillMaxWidth()) }
    }
}

@Composable
private fun Busy(text: String, fullScreen: Boolean = true) {
    val content = @Composable {
        Row(verticalAlignment = Alignment.CenterVertically) {
            CircularProgressIndicator(modifier = Modifier.size(20.dp), strokeWidth = 2.dp)
            Spacer(Modifier.width(8.dp))
            Text(text, fontSize = 13.sp)
        }
    }
    if (fullScreen) Box(Modifier.fillMaxWidth().padding(top = 80.dp), contentAlignment = Alignment.Center) { content() }
    else content()
}
