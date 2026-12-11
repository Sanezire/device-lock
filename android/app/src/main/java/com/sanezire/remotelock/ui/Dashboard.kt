package com.sanezire.remotelock.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.sanezire.remotelock.Connection
import com.sanezire.remotelock.UiState

@Composable
fun Dashboard(state: UiState, onScan: () -> Unit, onUnlock: () -> Unit, onLock: () -> Unit, onForget: () -> Unit) {
    Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        Column(
            Modifier.safeDrawingPadding().verticalScroll(rememberScrollState()).padding(24.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            if (state.laptop == null) Pairing(state, onScan)
            else Laptop(state, onScan, onUnlock, onLock, onForget)
            state.message?.let { Text(it, color = MaterialTheme.colorScheme.error) }
        }
    }
}

@Composable
private fun Pairing(state: UiState, onScan: () -> Unit) {
    Text("Pair your laptop", fontSize = 32.sp, fontWeight = FontWeight.SemiBold)
    Text(
        "On the laptop, open RemoteLock and choose Pair a phone. Then scan the code it shows.",
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
    BigButton(if (state.pairing) "Pairing…" else "Scan QR code", enabled = !state.pairing, onClick = onScan)
    if (state.pairing) CircularProgressIndicator()

    Spacer(Modifier.height(8.dp))
    Text("Laptops on this Wi-Fi", fontWeight = FontWeight.SemiBold)
    if (state.found.isEmpty()) {
        Text("None found yet.", color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
    state.found.forEach {
        Surface(Modifier.fillMaxWidth(), shape = RoundedCornerShape(12.dp)) {
            Column(Modifier.padding(16.dp)) {
                Text(it.name)
                Text("${it.host}, scan its code to pair", color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

@Composable
private fun Laptop(state: UiState, onScan: () -> Unit, onUnlock: () -> Unit, onLock: () -> Unit, onForget: () -> Unit) {
    val laptop = state.laptop ?: return
    val online = state.connection == Connection.Online
    val status = state.status.takeIf { online }

    Text(laptop.name, fontSize = 28.sp, fontWeight = FontWeight.SemiBold)

    val (headline, detail, color) = when {
        state.connection == Connection.Rejected ->
            Triple("Not paired", "The laptop removed this phone. Scan a new code.", Slate)
        status == null && state.connection == Connection.Connecting ->
            Triple("Connecting", "Looking for your laptop.", Slate)
        status == null ->
            Triple("Offline", "Check that the laptop is awake and on the same Wi-Fi. Its password still works there.", Slate)
        status.windowsLocked ->
            Triple("Windows locked", "Sign in on the laptop. RemoteLock can't open the Windows screen.", Slate)
        status.locked -> Triple("Locked", "Connected", Brass)
        else -> Triple("Unlocked", "Connected", Green)
    }
    val onColor = if (color == Brass) Ink else Color.White
    Column(
        Modifier.fillMaxWidth().heightIn(min = 220.dp).background(color, RoundedCornerShape(20.dp)).padding(24.dp),
        verticalArrangement = Arrangement.Bottom,
        horizontalAlignment = Alignment.Start,
    ) {
        Text(headline, fontSize = 40.sp, lineHeight = 44.sp, fontWeight = FontWeight.Bold, color = onColor)
        Text(detail, color = onColor)
    }

    when {
        state.connection == Connection.Rejected -> BigButton("Scan QR code", enabled = !state.pairing, onClick = onScan)
        status?.locked == true -> BigButton("Unlock laptop", enabled = !state.busy && !status.windowsLocked, onClick = onUnlock)
        else -> BigButton("Lock laptop", enabled = status != null && !state.busy && !status.windowsLocked, onClick = onLock)
    }

    var confirming by remember { mutableStateOf(false) }
    TextButton(onClick = { confirming = true }) { Text("Forget this laptop") }
    if (confirming) {
        AlertDialog(
            onDismissRequest = { confirming = false },
            title = { Text("Forget ${laptop.name}?") },
            text = { Text("You'll need to scan a new code to control it again. Also remove this phone in RemoteLock on the laptop.") },
            confirmButton = { TextButton(onClick = { confirming = false; onForget() }) { Text("Forget") } },
            dismissButton = { TextButton(onClick = { confirming = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun BigButton(label: String, enabled: Boolean, onClick: () -> Unit) {
    Button(
        onClick = onClick,
        enabled = enabled,
        modifier = Modifier.fillMaxWidth().height(60.dp),
        shape = RoundedCornerShape(12.dp),
        colors = ButtonDefaults.buttonColors(),
    ) { Text(label, fontSize = 18.sp) }
}
