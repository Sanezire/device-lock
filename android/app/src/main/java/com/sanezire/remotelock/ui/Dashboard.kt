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
import androidx.compose.foundation.layout.safeDrawingPadding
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
    onFiles: () -> Unit, onFind: () -> Unit, onStopAlarm: () -> Unit, onMedia: () -> Unit,
) {
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(
            Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp, vertical = 20.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            if (state.laptop == null) Pairing(state, onScan)
            else Laptop(state, onScan, onUnlock, onLock, onForget, onSettings, onLiveView, onActivity, onNote, onPower, onWake, onAlerts, onFiles, onFind, onStopAlarm, onMedia)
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

private data class Look(val headline: String, val detail: String, val locked: Boolean, val accent: Color)

@Composable
private fun Laptop(
    state: UiState, onScan: () -> Unit, onUnlock: () -> Unit, onLock: () -> Unit, onForget: () -> Unit, onSettings: () -> Unit,
    onLiveView: () -> Unit, onActivity: () -> Unit, onNote: () -> Unit, onPower: (String) -> Unit, onWake: () -> Unit, onAlerts: () -> Unit,
    onFiles: () -> Unit, onFind: () -> Unit, onStopAlarm: () -> Unit, onMedia: () -> Unit,
) {
    val laptop = state.laptop ?: return
    val online = state.connection == Connection.Online
    val status = state.status.takeIf { online }

    val look = when {
        state.connection == Connection.Rejected -> Look("UNLINKED", "The laptop removed this phone. Scan a new code.", false, Muted)
        status == null && state.connection == Connection.Connecting -> Look("LINKING", "Looking for your laptop on this Wi-Fi.", false, Muted)
        status == null -> Look("OFFLINE", "Check the laptop is awake and on the same Wi-Fi. Its password still works there.", false, Muted)
        status.windowsLocked -> Look("WINDOWS", "Windows is locked. Sign in on the laptop.", true, Muted)
        status.locked -> Look("LOCKED", "Remote unlock ready", true, Red)
        else -> Look("UNLOCKED", "Lock it from here when you step away", false, TextMain)
    }
    val accent by animateColorAsState(look.accent, label = "accent")

    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Text(laptop.name.uppercase(), Modifier.weight(1f), fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 14.sp, letterSpacing = 1.5.sp, color = TextMain, maxLines = 1)
        Box(Modifier.size(7.dp).rotate(45f).background(if (online) Red else Muted))
        Label(if (online) "LIVE" else state.connection.name.uppercase(), if (online) TextMain else Muted)
    }
    HazardStripe(if (look.locked && look.accent == Red) Red.copy(alpha = 0.8f) else Line)

    Column(
        Modifier.fillMaxWidth().padding(vertical = 28.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(22.dp),
    ) {
        Emblem(look, accent)
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(look.headline, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 52.sp, letterSpacing = 5.sp, color = TextMain, maxLines = 1)
            Text(look.detail, Modifier.padding(top = 8.dp), color = Soft, fontSize = 15.sp, textAlign = TextAlign.Center)
        }
    }

    ErrorLine(state)
    when {
        state.connection == Connection.Rejected -> HudButton("SCAN QR CODE", enabled = !state.pairing, primary = true, onClick = onScan)
        status?.locked == true -> HudButton("UNLOCK LAPTOP", enabled = !state.busy && !status.windowsLocked, primary = true, onClick = onUnlock)
        else -> HudButton("LOCK LAPTOP", enabled = status != null && !state.busy && !status.windowsLocked, primary = false, onClick = onLock)
    }

    if (state.connection != Connection.Rejected && status == null && state.connection == Connection.Offline &&
        laptop.macs.isNotEmpty()) {
        HudButton("WAKE LAPTOP", enabled = true, primary = true, onClick = onWake)
        Text("Wake works only on the same Wi-Fi as the laptop, with wake-on-LAN turned on. A sleeping laptop isn't on Tailscale.",
            color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
    }
    if (online) HudButton("LIVE VIEW AND TALK", enabled = true, primary = false, onClick = onLiveView)
    if (online && state.alarmRinging) AlarmBar(state.alarmSince, onStopAlarm)
    else if (online) HudButton("FIND LAPTOP", enabled = true, primary = false, onClick = onFind)
    if (online) PowerRow(laptop.name, onPower)
    if (online) HudButton("SEND A MESSAGE", enabled = true, primary = false, onClick = onNote)
    if (online) HudButton("SEND FILES", enabled = true, primary = false, onClick = onFiles)
    if (online) HudButton("MEDIA AND VOLUME", enabled = true, primary = false, onClick = onMedia)
    if (online) HudButton("ACTIVITY", enabled = true, primary = false, onClick = onActivity)
    if (online) HudButton("LAPTOP SETTINGS", enabled = true, primary = false, onClick = onSettings)
    if (state.connection != Connection.Rejected) HudButton("ALERTS", enabled = true, primary = false, onClick = onAlerts)

    var confirming by remember { mutableStateOf(false) }
    TextButton(onClick = { confirming = true }, Modifier.fillMaxWidth()) {
        Text("FORGET THIS LAPTOP", fontFamily = Chakra, fontWeight = FontWeight.Medium, fontSize = 14.sp, letterSpacing = 1.5.sp, color = Muted)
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
}

@Composable
private fun Emblem(look: Look, accent: Color) {
    val pulse by rememberInfiniteTransition(label = "pulse").animateFloat(
        0.25f, 0.55f, infiniteRepeatable(tween(1400), RepeatMode.Reverse), label = "glow",
    )
    val filled = look.locked && accent == Red
    Box(Modifier.size(220.dp).semantics { contentDescription = look.headline.lowercase() }, contentAlignment = Alignment.Center) {
        if (filled) Box(Modifier.size(200.dp).alpha(pulse).blur(40.dp).clip(CircleShape).background(Red))
        Box(Modifier.size(190.dp, 210.dp).clip(Hexagon).background(accent.copy(alpha = if (filled) 0.35f else 0.3f)))
        Box(
            Modifier.size(if (filled) 160.dp else 186.dp, if (filled) 178.dp else 206.dp).clip(Hexagon)
                .background(if (filled) Red else Color(0xFF0B0B0D)),
            contentAlignment = Alignment.Center,
        ) {
            Canvas(Modifier.size(58.dp)) { padlock(if (filled) Color.White else accent, open = !look.locked) }
        }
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

@Composable
private fun PowerRow(name: String, onPower: (String) -> Unit) {
    var confirming by remember { mutableStateOf<PowerChoice?>(null) }
    Label("POWER", Muted)
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        powerChoices(name).forEach { choice ->
            Box(
                Modifier.weight(1f).height(52.dp).clip(Cut).background(Raised)
                    .clickable { confirming = choice },
                contentAlignment = Alignment.Center,
            ) {
                Text(choice.label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.sp,
                    color = if (choice.danger) RedText else TextMain)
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
                TextButton(onClick = { confirming = null; onPower(choice.action) }) {
                    Text(choice.label, color = RedText, fontFamily = Chakra, fontWeight = FontWeight.Bold)
                }
            },
            dismissButton = {
                TextButton(onClick = { confirming = null }) { Text("CANCEL", color = TextMain, fontFamily = Chakra, fontWeight = FontWeight.Bold) }
            },
        )
    }
}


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
