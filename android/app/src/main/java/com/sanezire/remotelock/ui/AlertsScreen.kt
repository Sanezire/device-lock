package com.sanezire.remotelock.ui

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.PowerManager
import android.provider.Settings
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.sanezire.remotelock.AlertPrefs
import com.sanezire.remotelock.AlertService
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableStateOf
import kotlinx.coroutines.delay
import androidx.core.app.NotificationManagerCompat
import com.sanezire.remotelock.UiState

/** Which alerts this phone gets, and the background connection they need. */
@Composable
fun AlertsScreen(state: UiState, onBack: () -> Unit, onChange: (key: String, on: Boolean) -> Unit) {
    val context = LocalContext.current
    val prefs = remember { AlertPrefs(context) }
    var version by remember { mutableIntStateOf(0) } // read the settings again after a change
    val current = remember(version) { AlertPrefs.ALL.associateWith { prefs.get(it) } + ("background" to prefs.background) }

    fun change(key: String, on: Boolean) {
        onChange(key, on)
        version++
    }

    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp, vertical = 20.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onBack) {
                    Text("‹ BACK", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 15.sp, letterSpacing = 1.5.sp, color = TextMain)
                }
                Spacer(Modifier.weight(1f))
                Text(state.laptop?.name?.uppercase() ?: "", fontFamily = Chakra, fontSize = 13.sp, letterSpacing = 1.5.sp, color = Muted, maxLines = 1)
            }
            Text("Alerts", Modifier.padding(top = 8.dp), fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 32.sp, color = TextMain)
            HazardStripe(Red.copy(alpha = 0.8f), Modifier.padding(top = 12.dp))
            Text("Alerts need the app to stay connected to the laptop in the background, over Wi-Fi or Tailscale. Nothing goes through the internet's push services.",
                Modifier.padding(top = 14.dp), color = Soft, fontSize = 14.sp, lineHeight = 20.sp)
            state.message?.let { Text(it, Modifier.padding(top = 10.dp), color = RedText, fontSize = 14.sp) }

            Heading("BACKGROUND")
            Toggle("Stay connected in the background", null, current.getValue("background")) { change("background", it) }
            var status by remember { mutableStateOf(AlertService.readStatus(context)) }
            LaunchedEffect(Unit) { while (true) { status = AlertService.readStatus(context); delay(1000) } }
            Text("Status: $status", Modifier.padding(top = 8.dp), color = if (status.startsWith("Watching")) Soft else RedText, fontSize = 13.sp)
            val notificationsOn = remember(version) { NotificationManagerCompat.from(context).areNotificationsEnabled() }
            if (!notificationsOn) {
                Column(Modifier.padding(top = 12.dp).fillMaxWidth().clip(Cut).background(Red.copy(alpha = 0.18f)).padding(14.dp)) {
                    Text("Notifications are blocked for Iraac's Lock", color = TextMain, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                    Text("Alerts and the background connection's notification can't show until you allow them.",
                        Modifier.padding(top = 4.dp), color = Soft, fontSize = 13.sp, lineHeight = 18.sp)
                    Text("ALLOW NOTIFICATIONS ›", Modifier.padding(top = 10.dp).clickable { openNotificationSettings(context); version++ },
                        fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.5.sp, color = RedText)
                }
            }

            Heading("TELL ME WHEN")
            Toggle("Wrong password", "On the third wrong try of a lock, with the photo if one was taken", current.getValue(AlertPrefs.WRONG)) { change(AlertPrefs.WRONG, it) }
            Toggle("Laptop unlocked", "Not when you unlock it from this phone", current.getValue(AlertPrefs.UNLOCK)) { change(AlertPrefs.UNLOCK, it) }
            Toggle("Laptop online or offline", "Offline after 5 minutes away", current.getValue(AlertPrefs.ONLINE)) { change(AlertPrefs.ONLINE, it) }
            Toggle("Everything else", "Live view by another phone, power commands, lock screen problems", current.getValue(AlertPrefs.OTHER)) { change(AlertPrefs.OTHER, it) }

            val allowed = remember(version) { isIgnoringBattery(context) }
            Column(Modifier.padding(top = 22.dp).fillMaxWidth().clip(Cut).background(Red.copy(alpha = 0.12f)).padding(14.dp)) {
                Text(if (allowed) "Allowed to run in the background" else "Let it run in the background",
                    color = TextMain, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                Text(if (allowed) "Your phone's battery saver won't stop the alerts."
                    else "Your phone's battery saver may stop the app, and alerts with it. Allow it once here: find Iraac's Lock and choose \"Don't optimise\" or \"Allow background activity\".",
                    Modifier.padding(top = 4.dp), color = Soft, fontSize = 13.sp, lineHeight = 18.sp)
                if (!allowed) Text("OPEN BATTERY SETTINGS ›", Modifier.padding(top = 10.dp).clickable { openBatterySettings(context); version++ },
                    fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.5.sp, color = RedText)
            }
        }
    }
}

@Composable
private fun Heading(text: String) {
    Text("■ $text", Modifier.padding(top = 22.dp, bottom = 4.dp), fontFamily = Chakra, fontWeight = FontWeight.SemiBold,
        fontSize = 12.sp, letterSpacing = 3.sp, color = Muted)
}

@Composable
private fun Toggle(label: String, note: String?, on: Boolean, onSet: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(label, color = TextMain, fontSize = 16.sp)
            note?.let { Text(it, color = Muted, fontSize = 13.sp, lineHeight = 17.sp) }
        }
        Row(Modifier.semantics { contentDescription = "$label ${if (on) "on" else "off"}" }) {
            Choice("ON", on) { if (!on) onSet(true) }
            Choice("OFF", !on) { if (on) onSet(false) }
        }
    }
    HorizontalDivider(color = Line, thickness = 1.dp)
}

@Composable
private fun Choice(text: String, active: Boolean, onClick: () -> Unit) {
    Box(
        Modifier.heightIn(min = 40.dp).width(56.dp).background(if (active) Red else Raised).selectable(active, role = Role.Switch, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) { Text(text, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 14.sp, color = if (active) Color.White else Muted) }
}

private fun isIgnoringBattery(context: Context) =
    context.getSystemService(PowerManager::class.java)?.isIgnoringBatteryOptimizations(context.packageName) == true

private fun openNotificationSettings(context: Context) {
    val intent = Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
    runCatching { context.startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
}

private fun openBatterySettings(context: Context) {
    val attempts = listOf(
        Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS),
        Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:${context.packageName}")),
    )
    for (intent in attempts) {
        if (runCatching { context.startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }.isSuccess) return
    }
}
