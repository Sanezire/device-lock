package com.sanezire.remotelock.ui

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.LinearEasing
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.text.style.TextOverflow
import kotlinx.coroutines.launch
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.shape.CircleShape
import com.sanezire.remotelock.Connection
import com.sanezire.remotelock.UiState

@Composable
fun Dashboard(
    state: UiState, onScan: () -> Unit, onUnlock: () -> Unit, onLock: () -> Unit, onForget: () -> Unit, onSettings: () -> Unit,
    onLiveView: () -> Unit, onActivity: () -> Unit, onNote: () -> Unit, onPower: (String) -> Unit, onWake: () -> Unit, onAlerts: () -> Unit,
    onFiles: () -> Unit, onFind: () -> Unit, onStopAlarm: () -> Unit, onMedia: () -> Unit, onScreenshot: () -> Unit,
) {
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize()) {
            Column(
                Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState())
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))
                    .padding(horizontal = 18.dp, vertical = 16.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp),
            ) {
                if (state.laptop == null) Pairing(state, onScan)
                else Laptop(state, onScan, onUnlock, onLock, onForget, onSettings, onLiveView, onActivity, onNote, onPower, onWake, onAlerts, onFiles, onFind, onStopAlarm, onMedia, onScreenshot)
            }
            if (state.laptop != null && state.connection != Connection.Rejected)
                BottomBar(enabled = state.connection == Connection.Online, onActivity, onAlerts, onSettings)
            else Spacer(Modifier.navigationBarsPadding())
        }
    }
}

@Composable
private fun Label(text: String, color: Color = Red) =
    Text(text, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 13.sp, letterSpacing = 3.sp, color = color)

@Composable
private fun ErrorLine(state: UiState) {
    state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }
}

@Composable
private fun Pairing(state: UiState, onScan: () -> Unit) {
    Label("IRAAC'S LOCK")
    Text("No laptop linked", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 34.sp, lineHeight = 38.sp, color = TextMain)
    Text(
        "On the laptop, open Iraac's Lock and choose Pair a phone. Then scan the code it shows.",
        color = Muted, fontSize = 15.sp, lineHeight = 22.sp,
    )

    Radar(Modifier.fillMaxWidth().height(300.dp)) {
        // Up to three discovered laptops, placed around the rings.
        val spots = listOf(Pair(0.62f, 0.12f), Pair(0.12f, 0.6f), Pair(0.6f, 0.72f))
        state.found.take(3).forEachIndexed { i, laptop ->
            val (fx, fy) = spots[i]
            Column(
                Modifier.fillMaxSize().padding(start = (fx * 300).dp.coerceAtMost(220.dp), top = (fy * 300).dp),
            ) {
                Box(Modifier.size(12.dp).rotate(45f).background(Red))
                Text(laptop.name, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 13.sp, color = TextMain)
                Text(laptop.host, fontSize = 12.sp, color = Muted)
            }
        }
    }
    Text(
        when (state.found.size) { 0 -> "SEARCHING THIS WI-FI"; 1 -> "1 LAPTOP FOUND ON THIS WI-FI"; else -> "${state.found.size} LAPTOPS FOUND ON THIS WI-FI" },
        Modifier.fillMaxWidth(), textAlign = TextAlign.Center,
        fontFamily = Chakra, fontSize = 13.sp, letterSpacing = 2.sp, color = Muted,
    )
    ErrorLine(state)
    Spacer(Modifier.height(8.dp))
    HudButton(if (state.pairing) "LINKING…" else "SCAN QR CODE", enabled = !state.pairing, primary = true, onClick = onScan)
}

private data class Look(val headline: String, val detail: String, val locked: Boolean, val alarming: Boolean, val chip: String)

@Composable
private fun Laptop(
    state: UiState, onScan: () -> Unit, onUnlock: () -> Unit, onLock: () -> Unit, onForget: () -> Unit, onSettings: () -> Unit,
    onLiveView: () -> Unit, onActivity: () -> Unit, onNote: () -> Unit, onPower: (String) -> Unit, onWake: () -> Unit, onAlerts: () -> Unit,
    onFiles: () -> Unit, onFind: () -> Unit, onStopAlarm: () -> Unit, onMedia: () -> Unit, onScreenshot: () -> Unit,
) {
    val laptop = state.laptop ?: return
    val online = state.connection == Connection.Online
    val status = state.status.takeIf { online }
    val canWake = state.connection == Connection.Offline && laptop.macs.isNotEmpty()

    val look = when {
        state.connection == Connection.Rejected -> Look("Unlinked", "The laptop removed this phone. Scan a new code to link it again.", false, false, "UNLINKED")
        status == null && state.connection == Connection.Connecting -> Look("Linking", "Looking for your laptop on this Wi-Fi and Tailscale.", false, false, "LINKING")
        status == null -> Look("Offline", "It's asleep, off, or has no internet. Its password still works at the laptop.", false, false, "OFFLINE")
        status.windowsLocked -> Look("Windows lock", "Windows is locked. Sign in at the laptop.", true, false, "LOCKED")
        status.locked -> Look("Locked", "Nobody can use it until you unlock it here or enter its password there.", true, true, "LOCKED")
        else -> Look("Unlocked", "Someone can use it right now. Lock it when you step away.", false, false, "ONLINE")
    }
    var powerOpen by remember { mutableStateOf(false) }

    // Top bar: which laptop, and the connection at a glance.
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Canvas(Modifier.size(20.dp, 22.dp)) { drawEmblem(Red, TextMain, outer = 14f, inner = 0f) }
        Column(Modifier.weight(1f)) {
            Text(laptop.name.uppercase(), fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.5.sp,
                color = TextMain, maxLines = 1)
            Text(if (online) "Connected" else if (state.connection == Connection.Connecting) "Connecting…" else "Not connected",
                color = Muted, fontSize = 12.sp)
        }
        val chipColor = if (look.alarming) RedText else if (online) TextMain else Muted
        Row(Modifier.clip(Cut).background(Color(0x0FFFFFFF)).padding(horizontal = 10.dp, vertical = 6.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(6.dp).clip(CircleShape).background(chipColor))
            Text(look.chip, Modifier.padding(start = 6.dp), fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 11.sp,
                letterSpacing = 1.5.sp, color = chipColor)
        }
    }

    StatusPanel(look, if (online) state.stats else null, onPower = if (online) ({ powerOpen = true }) else null) {
        when {
            state.connection == Connection.Rejected -> HudButton(if (state.pairing) "LINKING…" else "SCAN QR CODE", enabled = !state.pairing, primary = true, onClick = onScan)
            status?.locked == true && !status.windowsLocked -> HoldButton("HOLD TO UNLOCK", enabled = !state.busy, onDone = onUnlock)
            status != null && !status.windowsLocked -> HudButton("LOCK NOW", enabled = !state.busy, primary = true, onClick = onLock)
            canWake -> HudButton("WAKE LAPTOP", enabled = true, primary = false, onClick = onWake)
        }
    }
    if (canWake) Text("Wake works only on the same Wi-Fi as the laptop, with wake-on-LAN turned on. A sleeping laptop isn't on Tailscale.",
        color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
    ErrorLine(state)

    if (online && state.alarmRinging) AlarmBar(state.alarmSince, onStopAlarm)
    if (online) {
        val locked = status?.locked == true || status?.windowsLocked == true
        val media = state.media
        val tiles = listOf(
            Tile(TileIcon.Live, "Live view", "Camera, screen, talk", onLiveView),
            Tile(TileIcon.Shot, "Screenshot", "One picture, now", onScreenshot),
            Tile(TileIcon.Find, "Find laptop", if (state.alarmRinging) "Ringing now" else "Loud alarm", onFind, active = state.alarmRinging),
            Tile(TileIcon.Message, "Message", if (locked) "On its lock screen" else "On its screen", onNote),
            Tile(TileIcon.Files, "Files", "Send or get", onFiles),
            Tile(TileIcon.Media, "Media", if (media?.title != null) "${media.app ?: "Playing"} · ${media.volume}%" else "Play, pause, volume", onMedia),
        )
        tiles.chunked(3).forEach { row ->
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) { row.forEach { TileBox(it, Modifier.weight(1f)) } }
        }
    } else if (state.connection != Connection.Rejected) {
        Text("Live view, messages, files, media and power appear here once the laptop is connected.",
            color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
    }

    var confirming by remember { mutableStateOf(false) }
    TextButton(onClick = { confirming = true }, Modifier.fillMaxWidth()) {
        Text("FORGET THIS LAPTOP", fontFamily = Chakra, fontWeight = FontWeight.Medium, fontSize = 13.sp, letterSpacing = 1.5.sp, color = Muted)
    }
    if (confirming) {
        AlertDialog(
            onDismissRequest = { confirming = false },
            shape = Cut,
            containerColor = Panel,
            title = { Text("Forget ${laptop.name}?", fontFamily = Chakra, fontWeight = FontWeight.Bold) },
            text = { Text("You'll need to scan a new code to control it again. Also remove this phone in Iraac's Lock on the laptop.", color = Soft) },
            confirmButton = { TextButton(onClick = { confirming = false; onForget() }) { Text("FORGET", color = RedText, fontFamily = Chakra, fontWeight = FontWeight.Bold) } },
            dismissButton = { TextButton(onClick = { confirming = false }) { Text("CANCEL", color = TextMain, fontFamily = Chakra, fontWeight = FontWeight.Bold) } },
        )
    }
    if (powerOpen) PowerSheet(laptop.name, canWake = laptop.macs.isNotEmpty(), onPower = onPower, onWake = onWake) { powerOpen = false }
}

/** The state in big type, with the one action that matters under it. */
@Composable
private fun StatusPanel(look: Look, stats: com.sanezire.remotelock.protocol.LaptopStats?, onPower: (() -> Unit)?, action: @Composable () -> Unit) {
    val glow by rememberInfiniteTransition(label = "glow").animateFloat(
        0.22f, 0.4f, infiniteRepeatable(tween(1600), RepeatMode.Reverse), label = "glow",
    )
    val background = if (look.alarming) Brush.linearGradient(listOf(Color(0xFF2A070C), Color(0xFF0E0405)))
        else Brush.linearGradient(listOf(Color(0xFF16161A), Color(0xFF0B0B0D)))
    Box(
        Modifier.fillMaxWidth().clip(Cut).background(background)
            .border(1.dp, if (look.alarming) Red.copy(alpha = 0.45f) else Color(0x14FFFFFF), Cut),
    ) {
        // The emblem as a watermark, cut off by the right edge.
        Canvas(Modifier.align(Alignment.TopEnd).offset(x = 54.dp, y = (-14).dp).size(200.dp, 212.dp)
            .alpha(if (look.alarming) glow + 0.1f else 0.1f)) {
            drawEmblem(if (look.alarming) Red else TextMain, TextMain, outer = 6f, inner = 2f)
        }
        if (look.alarming) HazardStripe(Red.copy(alpha = 0.85f), Modifier.align(Alignment.TopStart).fillMaxWidth())
        Column(Modifier.fillMaxWidth().padding(18.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("RIGHT NOW", fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 12.sp, letterSpacing = 2.5.sp,
                    color = if (look.alarming) RedText else Muted, modifier = Modifier.padding(top = 4.dp).weight(1f))
                if (onPower != null) Box(
                    Modifier.size(44.dp, 40.dp).clip(Cut).background(Color(0x14FFFFFF)).clickable(onClickLabel = "Power", onClick = onPower)
                        .semantics { contentDescription = "Power: sleep, restart, shut down or wake" },
                    contentAlignment = Alignment.Center,
                ) { Canvas(Modifier.size(18.dp)) { drawIcon(TileIcon.Power, TextMain) } }
            }
            Text(look.headline, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 44.sp, lineHeight = 46.sp, color = TextMain, maxLines = 1)
            Text(look.detail, color = Soft, fontSize = 13.sp, lineHeight = 18.sp, modifier = Modifier.padding(end = 40.dp))
            if (stats != null) StatsGrid(stats)
            Spacer(Modifier.height(8.dp))
            action()
        }
    }
}

/** Unlocking takes a deliberate hold, so a stray tap never does it. The fingerprint is asked for after. */
@Composable
private fun HoldButton(label: String, enabled: Boolean, onDone: () -> Unit) {
    val progress = remember { Animatable(0f) }
    val scope = rememberCoroutineScope()
    val done by rememberUpdatedState(onDone)
    Box(
        Modifier.fillMaxWidth().height(58.dp).clip(Cut).background(Color(0x14FFFFFF))
            .semantics {
                contentDescription = "Unlock the laptop"
                onClick(label = "Unlock") { if (enabled) done(); enabled }
            }
            .pointerInput(enabled) {
                if (!enabled) return@pointerInput
                detectTapGestures(onPress = {
                    val filling = scope.launch {
                        progress.animateTo(1f, tween(900, easing = LinearEasing))
                        done()
                    }
                    tryAwaitRelease()
                    if (progress.value < 1f) filling.cancel()
                    scope.launch { progress.animateTo(0f, tween(200)) }
                })
            },
    ) {
        Box(Modifier.fillMaxHeight().fillMaxWidth(progress.value).background(Red))
        Row(Modifier.align(Alignment.Center), verticalAlignment = Alignment.CenterVertically) {
            Canvas(Modifier.size(20.dp)) { drawIcon(TileIcon.Finger, Color.White) }
            Text(if (progress.value > 0f) "KEEP HOLDING" else label, Modifier.padding(start = 10.dp), fontFamily = Chakra,
                fontWeight = FontWeight.Bold, fontSize = 16.sp, letterSpacing = 2.sp, color = if (enabled) Color.White else Muted)
        }
    }
}

private enum class TileIcon { Live, Shot, Find, Message, Files, Media, Power, Finger, Sleep, Restart }

/** Battery, network, time on and disk: four small readouts in the status panel. */
@Composable
private fun StatsGrid(stats: com.sanezire.remotelock.protocol.LaptopStats) {
    val low = stats.battery != null && stats.battery < 20 && !stats.charging
    val battery = when {
        stats.battery == null -> if (stats.charging) "Plugged in" else "No battery"
        stats.charging -> "${stats.battery}% ⚡ charging"
        else -> "${stats.battery}%"
    }
    val up = stats.uptimeSeconds
    val on = when {
        up >= 86_400 -> "${up / 86_400} d ${up % 86_400 / 3600} h"
        up >= 3600 -> "${up / 3600} h ${up % 3600 / 60} min"
        else -> "${up / 60} min"
    }
    val disk = stats.diskFree?.let { "%.0f GB free".format(it / 1_073_741_824.0) } ?: "Unknown"
    val cells = listOf(
        Triple("BATTERY", battery, low), Triple("NETWORK", stats.network ?: "Unknown", false),
        Triple("ON FOR", on, false), Triple("DISK", disk, false),
    )
    Column(Modifier.padding(top = 10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        cells.chunked(2).forEach { row ->
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                row.forEach { (label, value, alert) ->
                    Column(Modifier.weight(1f).clip(Cut).background(if (alert) Red.copy(alpha = 0.2f) else Color(0x0DFFFFFF))
                        .padding(horizontal = 10.dp, vertical = 7.dp)) {
                        Text(label, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 10.sp, letterSpacing = 1.5.sp,
                            color = if (alert) RedText else Muted)
                        Text(value, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = TextMain, maxLines = 1,
                            overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }
    }
}

private data class Tile(val icon: TileIcon, val title: String, val hint: String, val onClick: () -> Unit, val active: Boolean = false)

@Composable
private fun TileBox(tile: Tile, modifier: Modifier, danger: Boolean = false) {
    Column(
        modifier.height(104.dp).clip(Cut).background(if (tile.active) Color(0xFF1A0507) else Color(0xFF0F0F12))
            .border(1.dp, if (tile.active || danger) Red.copy(alpha = 0.6f) else Color(0x12FFFFFF), Cut)
            .clickable(onClickLabel = tile.title, onClick = tile.onClick).padding(12.dp),
        verticalArrangement = Arrangement.SpaceBetween,
    ) {
        val color = if (danger || tile.active) RedText else TextMain
        Canvas(Modifier.size(22.dp)) { drawIcon(tile.icon, color) }
        Column {
            Text(tile.title, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = color, maxLines = 1)
            if (tile.hint.isNotEmpty()) Text(tile.hint, color = Muted, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

/** Line icons on a 24-unit grid. */
private fun DrawScope.drawIcon(icon: TileIcon, color: Color) {
    val u = size.minDimension / 24f
    val stroke = Stroke(width = 1.7f * u, cap = StrokeCap.Square, join = StrokeJoin.Miter)
    fun line(vararg points: Float, close: Boolean = false) = drawPath(Path().apply {
        moveTo(points[0] * u, points[1] * u)
        var i = 2
        while (i < points.size) { lineTo(points[i] * u, points[i + 1] * u); i += 2 }
        if (close) close()
    }, color, style = stroke)
    fun circle(x: Float, y: Float, r: Float) = drawCircle(color, r * u, Offset(x * u, y * u), style = stroke)
    fun arc(x: Float, y: Float, r: Float, start: Float, sweep: Float) =
        drawArc(color, start, sweep, false, Offset((x - r) * u, (y - r) * u), Size(2 * r * u, 2 * r * u), style = stroke)
    when (icon) {
        TileIcon.Live -> { line(3f, 6f, 16f, 6f, 16f, 18f, 3f, 18f, close = true); line(16f, 10f, 21f, 7f, 21f, 17f, 16f, 14f) }
        TileIcon.Shot -> {
            line(3f, 8f, 3f, 4f, 7f, 4f); line(17f, 4f, 21f, 4f, 21f, 8f); line(21f, 16f, 21f, 20f, 17f, 20f); line(7f, 20f, 3f, 20f, 3f, 16f)
            circle(12f, 12f, 3.5f)
        }
        TileIcon.Find -> { circle(12f, 12f, 3f); circle(12f, 12f, 8f); line(12f, 2f, 12f, 6f); line(12f, 18f, 12f, 22f); line(2f, 12f, 6f, 12f); line(18f, 12f, 22f, 12f) }
        TileIcon.Message -> line(3f, 5f, 21f, 5f, 21f, 16f, 9f, 16f, 4f, 20f, 4f, 16f, 3f, 16f, close = true)
        TileIcon.Files -> { line(3f, 6f, 10f, 6f, 12f, 8f, 21f, 8f, 21f, 19f, 3f, 19f, close = true); line(9f, 12f, 12f, 9f, 15f, 12f); line(9f, 15f, 12f, 18f, 15f, 15f) }
        TileIcon.Media -> { line(9f, 18f, 9f, 6f, 19f, 4f, 19f, 16f); circle(6.5f, 18f, 2.5f); circle(16.5f, 16f, 2.5f) }
        TileIcon.Power -> { line(12f, 3f, 12f, 11f); arc(12f, 13f, 8f, -50f, 280f) }
        TileIcon.Finger -> { arc(12f, 12f, 7f, 180f, 160f); line(10f, 20f, 10f, 12f); arc(12f, 12f, 2f, 180f, 180f); line(14f, 12f, 14f, 19f); line(5f, 12f, 5f, 15f) }
        TileIcon.Sleep -> arc(12f, 12f, 8f, 60f, 260f)
        TileIcon.Restart -> { arc(12f, 12f, 8f, 20f, 300f); line(20f, 4f, 20f, 9f, 15f, 9f) }
    }
}

/** Sleep, restart and shut down, each confirmed (and fingerprinted) before it's sent; plus wake. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PowerSheet(name: String, canWake: Boolean, onPower: (String) -> Unit, onWake: () -> Unit, onClose: () -> Unit) {
    var confirming by remember { mutableStateOf<PowerChoice?>(null) }
    ModalBottomSheet(onDismissRequest = onClose, containerColor = Color(0xFF101013), shape = Cut) {
        Column(Modifier.fillMaxWidth().padding(start = 18.dp, end = 18.dp, bottom = 28.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("Power", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 22.sp, color = TextMain)
            Text("Asks for your fingerprint. Restart and shut down give whoever is at the laptop a countdown.", color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
            val icons = mapOf("sleep" to TileIcon.Sleep, "restart" to TileIcon.Restart, "shutdown" to TileIcon.Power)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                powerChoices(name).forEach { choice ->
                    TileBox(Tile(icons.getValue(choice.action), choice.label.lowercase().replaceFirstChar { it.uppercase() }, "", { confirming = choice }),
                        Modifier.weight(1f), danger = choice.danger)
                }
            }
            if (canWake) {
                Text("WHEN IT'S ASLEEP", fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 12.sp, letterSpacing = 2.sp, color = Muted,
                    modifier = Modifier.padding(top = 8.dp))
                HudButton("WAKE LAPTOP · SAME WI-FI ONLY", enabled = true, primary = false) { onClose(); onWake() }
            }
        }
    }
    confirming?.let { choice ->
        AlertDialog(
            onDismissRequest = { confirming = null },
            shape = Cut,
            containerColor = Panel,
            title = { Text(choice.title, fontFamily = Chakra, fontWeight = FontWeight.Bold) },
            text = { Text(choice.body, color = Soft) },
            confirmButton = {
                TextButton(onClick = { confirming = null; onClose(); onPower(choice.action) }) {
                    Text(choice.label, color = RedText, fontFamily = Chakra, fontWeight = FontWeight.Bold)
                }
            },
            dismissButton = {
                TextButton(onClick = { confirming = null }) { Text("CANCEL", color = TextMain, fontFamily = Chakra, fontWeight = FontWeight.Bold) }
            },
        )
    }
}

/** Home, plus the places you visit: Activity, Alerts and the laptop's settings. */
@Composable
private fun BottomBar(enabled: Boolean, onActivity: () -> Unit, onAlerts: () -> Unit, onSettings: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().background(Color(0xFF0A0A0C)).drawBehind {
            drawLine(Color(0x12FFFFFF), Offset(0f, 0f), Offset(size.width, 0f), 1.dp.toPx())
        }.navigationBarsPadding().padding(horizontal = 12.dp, vertical = 8.dp),
    ) {
        NavItem("HOME", NavIcon.Home, selected = true, enabled = true, Modifier.weight(1f)) {}
        NavItem("ACTIVITY", NavIcon.Activity, selected = false, enabled = enabled, Modifier.weight(1f), onActivity)
        NavItem("ALERTS", NavIcon.Alerts, selected = false, enabled = true, Modifier.weight(1f), onAlerts)
        NavItem("LAPTOP", NavIcon.Laptop, selected = false, enabled = enabled, Modifier.weight(1f), onSettings)
    }
}

private enum class NavIcon { Home, Activity, Alerts, Laptop }

@Composable
private fun NavItem(label: String, icon: NavIcon, selected: Boolean, enabled: Boolean, modifier: Modifier, onClick: () -> Unit) {
    val color = when { selected -> TextMain; enabled -> Muted; else -> Muted.copy(alpha = 0.4f) }
    Column(
        modifier.heightIn(min = 56.dp).clickable(enabled = enabled && !selected, onClick = onClick)
            .semantics { if (selected) this.selected = true },
        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(4.dp, Alignment.CenterVertically),
    ) {
        Box(Modifier.width(28.dp).height(2.dp).background(if (selected) Red else Color.Transparent))
        Canvas(Modifier.size(22.dp)) {
            val u = size.minDimension / 24f
            val stroke = Stroke(width = 1.7f * u, cap = StrokeCap.Square)
            fun path(vararg pts: Float, close: Boolean = false) = drawPath(Path().apply {
                moveTo(pts[0] * u, pts[1] * u)
                var i = 2
                while (i < pts.size) { lineTo(pts[i] * u, pts[i + 1] * u); i += 2 }
                if (close) close()
            }, color, style = stroke)
            when (icon) {
                NavIcon.Home -> path(4f, 11f, 12f, 4f, 20f, 11f, 20f, 20f, 4f, 20f, close = true)
                NavIcon.Activity -> path(3f, 12f, 7f, 12f, 10f, 5f, 14f, 19f, 17f, 12f, 21f, 12f)
                NavIcon.Alerts -> {
                    path(6f, 11f, 6f, 16f, 4f, 18f, 20f, 18f, 18f, 16f, 18f, 11f)
                    drawArc(color, 180f, 180f, false, Offset(6f * u, 5f * u), Size(12f * u, 12f * u), style = stroke)
                    path(10f, 21f, 14f, 21f)
                }
                NavIcon.Laptop -> { path(5f, 5f, 19f, 5f, 19f, 15f, 5f, 15f, close = true); path(2f, 19f, 22f, 19f) }
            }
        }
        Text(label, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 10.sp, letterSpacing = 1.5.sp, color = color)
    }
}

private data class PowerChoice(val action: String, val label: String, val title: String, val body: String, val danger: Boolean)

private fun powerChoices(name: String) = listOf(
    PowerChoice("sleep", "SLEEP", "Put $name to sleep?",
        "It goes to sleep in 3 seconds. Open apps stay open. Wake it from here if wake-on-LAN is set up, or with its power button.", false),
    PowerChoice("restart", "RESTART", "Restart $name?",
        "It restarts in 15 seconds. Open apps close and unsaved work is lost. Whoever is at the laptop sees a countdown.", false),
    PowerChoice("shutdown", "SHUT DOWN", "Shut down $name?",
        "It shuts down in 15 seconds. Open apps close and unsaved work is lost. Whoever is at the laptop sees a countdown. " +
            "To turn it back on you'll need its power button.", true),
)

/** The find alarm is ringing on the laptop: how long for, and a way to stop it. */
@Composable
private fun AlarmBar(since: String?, onStop: () -> Unit) {
    val started = remember(since) {
        runCatching { java.time.OffsetDateTime.parse(since).toInstant().toEpochMilli() }.getOrNull() ?: System.currentTimeMillis()
    }
    var now by remember { mutableStateOf(System.currentTimeMillis()) }
    LaunchedEffect(started) { while (true) { now = System.currentTimeMillis(); kotlinx.coroutines.delay(1000) } }
    val seconds = ((now - started) / 1000).coerceAtLeast(0)
    Row(
        Modifier.fillMaxWidth().clip(Cut).background(Color(0xFF1A0507)).border(1.dp, Red, Cut).padding(14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(12.dp).clip(androidx.compose.foundation.shape.CircleShape).background(Red))
        Column(Modifier.weight(1f).padding(start = 12.dp)) {
            Text("ALARM RINGING · %d:%02d".format(seconds / 60, seconds % 60), fontFamily = Chakra, fontWeight = FontWeight.Bold,
                fontSize = 15.sp, letterSpacing = 1.5.sp, color = RedText)
            Text("At full volume. Stops by itself after 10 minutes.", color = Soft, fontSize = 13.sp)
        }
    }
    HudButton("STOP ALARM", enabled = true, primary = true, onClick = onStop)
}

/** The Iraac's Lock emblem: hexagon, thin inner hexagon, and the I. Same shapes as the laptop's logo. */
private fun DrawScope.drawEmblem(ring: Color, glyph: Color, outer: Float, inner: Float) {
    // Drawn in the logo's own units (170 x 178, offset by -10, -6), scaled to fit.
    val scale = minOf(size.width / 170f, size.height / 178f)
    val left = (size.width - 170f * scale) / 2f
    val top = (size.height - 178f * scale) / 2f
    fun at(x: Float, y: Float) = Offset(left + (x + 10f) * scale, top + (y + 6f) * scale)
    fun shape(vararg pts: Float) = Path().apply {
        at(pts[0], pts[1]).let { moveTo(it.x, it.y) }
        var i = 2
        while (i < pts.size) { at(pts[i], pts[i + 1]).let { lineTo(it.x, it.y) }; i += 2 }
        close()
    }
    drawPath(shape(75f, 4f, 144f, 44f, 144f, 122f, 75f, 162f, 6f, 122f, 6f, 44f), ring, style = Stroke(outer * scale, join = StrokeJoin.Miter))
    if (inner > 0f) drawPath(shape(75f, 30f, 122f, 57f, 122f, 109f, 75f, 136f, 28f, 109f, 28f, 57f), ring.copy(alpha = ring.alpha * 0.5f),
        style = Stroke(inner * scale, join = StrokeJoin.Miter))
    drawPath(shape(48f, 42f, 102f, 42f, 96f, 54f, 82f, 54f, 82f, 112f, 96f, 112f, 102f, 124f, 48f, 124f, 54f, 112f, 68f, 112f, 68f, 54f, 54f, 54f), glyph)
}
