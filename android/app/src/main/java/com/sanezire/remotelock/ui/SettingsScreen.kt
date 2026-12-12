package com.sanezire.remotelock.ui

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
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.sanezire.remotelock.UiState
import com.sanezire.remotelock.protocol.LaptopSettings
import com.sanezire.remotelock.protocol.PhoneEntry
import org.json.JSONObject

private val Backgrounds = listOf("#060607", "#3B0710", "#1E1E24")

/** The laptop's settings, the same ones as on its own settings window. */
@Composable
fun SettingsScreen(state: UiState, onBack: () -> Unit, onChange: (JSONObject) -> Unit, onRemovePhone: (String) -> Unit) {
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(
            Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp, vertical = 20.dp),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onBack) {
                    Text("‹ BACK", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 15.sp, letterSpacing = 1.5.sp, color = TextMain)
                }
                Spacer(Modifier.weight(1f))
                Text(state.laptop?.name?.uppercase() ?: "", fontFamily = Chakra, fontSize = 13.sp, letterSpacing = 1.5.sp, color = Muted, maxLines = 1)
            }
            Text("Laptop settings", Modifier.padding(top = 8.dp), fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 32.sp, color = TextMain)
            HazardStripe(Red.copy(alpha = 0.8f), Modifier.padding(top = 12.dp))
            state.message?.let { Text(it, Modifier.padding(top = 12.dp), color = RedText, fontSize = 14.sp) }

            val settings = state.settings
            if (settings == null) {
                Row(Modifier.padding(top = 32.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    CircularProgressIndicator(Modifier.size(20.dp), color = Red, strokeWidth = 2.dp)
                    Text("LOADING SETTINGS", fontFamily = Chakra, letterSpacing = 2.sp, color = Muted)
                }
            } else {
                Settings(settings, onChange, onRemovePhone)
            }
        }
    }
}

@Composable
private fun Settings(s: LaptopSettings, onChange: (JSONObject) -> Unit, onRemovePhone: (String) -> Unit) {
    Section("LOCK SCREEN")
    TextSetting("Name on the intro", s.ownerName, 24) { onChange(JSONObject().put("ownerName", it)) }
    TextSetting("Message on the unlock overlay", s.outroText ?: "", 40) { onChange(JSONObject().put("outroText", it)) }
    Text(if (s.outroText == null) "Empty shows \"Welcome back, ${s.ownerName}\"" else "Clear it to go back to \"Welcome back, ${s.ownerName}\"",
        color = Muted, fontSize = 13.sp, modifier = Modifier.padding(top = 0.dp))
    TextSetting("Message", s.message, 140) { onChange(JSONObject().put("message", it)) }
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp), verticalAlignment = Alignment.CenterVertically) {
        Text("Background", Modifier.weight(1f), color = TextMain, fontSize = 16.sp)
        Backgrounds.forEach { hex ->
            val selected = s.background.equals(hex, ignoreCase = true)
            Box(
                Modifier.padding(start = 8.dp).size(34.dp)
                    .border(if (selected) 2.dp else 1.dp, if (selected) Red else Line)
                    .padding(if (selected) 4.dp else 0.dp)
                    .background(Color(android.graphics.Color.parseColor(hex)))
                    .selectable(selected, role = Role.RadioButton) { onChange(JSONObject().put("background", hex)) }
                    .semantics { contentDescription = "Background $hex" },
            )
        }
    }
    if (s.hasPicture) {
        Row(Modifier.fillMaxWidth().heightIn(min = 56.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("A picture is set on the laptop", Modifier.weight(1f), color = Soft, fontSize = 15.sp)
            SmallButton("REMOVE") { onChange(JSONObject().put("clearPicture", true)) }
        }
    }
    Divider()
    SwitchSetting("Intro animation", s.intro) { onChange(JSONObject().put("intro", it)) }
    SwitchSetting("Unlock animation", s.outro) { onChange(JSONObject().put("outro", it)) }
    SwitchSetting("Sounds", s.sound) { onChange(JSONObject().put("sound", it)) }

    Section("AUTO-LOCK")
    Column(Modifier.fillMaxWidth().padding(vertical = 10.dp)) {
        Text("Lock when idle", color = TextMain, fontSize = 16.sp)
        Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            listOf(0, 5, 10, 15, 30).forEach { minutes ->
                Segment(if (minutes == 0) "OFF" else "${minutes}M", s.autoLockMinutes == minutes) {
                    onChange(JSONObject().put("autoLockMinutes", minutes))
                }
            }
        }
    }
    Divider()
    TextSetting("Lock every day at (HH:mm, empty for never)", s.autoLockAt ?: "", 5) { onChange(JSONObject().put("autoLockAt", it)) }

    Section("LINKED PHONES")
    s.phones.forEach { PhoneRow(it, onRemovePhone) }

    Section("SYSTEM")
    s.startWithWindows?.let { on -> SwitchSetting("Start with Windows", on) { onChange(JSONObject().put("startWithWindows", it)) } }
    SwitchSetting("Live view from the phone", s.call) { onChange(JSONObject().put("call", it)) }
    SwitchSetting("Remote control from screen view", s.control) { onChange(JSONObject().put("control", it)) }
    SwitchSetting("Photo after 3 wrong passwords", s.photo) { onChange(JSONObject().put("photo", it)) }
    Text("One webcam photo per lock, shown only in your Activity and kept 10 days. The lock screen says so while it's on.",
        Modifier.padding(bottom = 10.dp), color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
    Column(Modifier.fillMaxWidth().padding(vertical = 10.dp)) {
        Text("Live view indicator corner", color = TextMain, fontSize = 16.sp)
        Text("The chip the laptop shows while you watch or control. It can't be hidden.", color = Muted, fontSize = 13.sp)
        Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            listOf("top-left" to "↖", "top-right" to "↗", "bottom-left" to "↙", "bottom-right" to "↘").forEach { (value, label) ->
                Segment(label, s.indicatorCorner == value) { onChange(JSONObject().put("indicatorCorner", value)) }
            }
        }
    }
    Divider()
    Column(Modifier.fillMaxWidth().padding(vertical = 12.dp)) {
        Text("Network", color = TextMain, fontSize = 16.sp)
        Text(s.network.ifEmpty { "No network details." }, Modifier.padding(top = 4.dp), color = Muted, fontSize = 14.sp)
    }
    Divider()
    Text(
        "The lock password, recovery code and pairing new phones can only be changed on the laptop.",
        Modifier.padding(top = 16.dp, bottom = 8.dp), color = Muted, fontSize = 13.sp,
    )
}

@Composable
private fun Section(label: String) {
    Row(Modifier.padding(top = 26.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(6.dp).background(Red))
        Text(label, Modifier.padding(start = 10.dp), fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 12.sp, letterSpacing = 3.sp, color = Muted)
    }
}

@Composable
private fun Divider() = HorizontalDivider(color = Line, thickness = 1.dp)

@Composable
private fun TextSetting(label: String, value: String, max: Int, onSave: (String) -> Unit) {
    var text by remember(value) { mutableStateOf(value) }
    Column(Modifier.fillMaxWidth().padding(vertical = 10.dp)) {
        Text(label, color = TextMain, fontSize = 16.sp)
        Row(Modifier.padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            BasicTextField(
                value = text,
                onValueChange = { if (it.length <= max) text = it },
                singleLine = true,
                textStyle = TextStyle(color = TextMain, fontSize = 15.sp),
                cursorBrush = SolidColor(Red),
                modifier = Modifier.weight(1f).clip(Cut).background(Raised).padding(horizontal = 14.dp, vertical = 14.dp)
                    .semantics { contentDescription = label },
            )
            if (text != value) {
                Spacer(Modifier.width(8.dp))
                SmallButton("SAVE", primary = true) { onSave(text.trim()) }
            }
        }
    }
    Divider()
}

@Composable
private fun SwitchSetting(label: String, on: Boolean, onSet: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(label, Modifier.weight(1f), color = TextMain, fontSize = 16.sp)
        Row(Modifier.semantics { contentDescription = "$label ${if (on) "on" else "off"}" }) {
            Segment("ON", on) { if (!on) onSet(true) }
            Segment("OFF", !on) { if (on) onSet(false) }
        }
    }
    Divider()
}

@Composable
private fun Segment(label: String, active: Boolean, onClick: () -> Unit) {
    Box(
        Modifier.heightIn(min = 40.dp).width(56.dp).background(if (active) Red else Raised)
            .selectable(active, role = Role.Switch, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 14.sp, color = if (active) Color.White else Muted)
    }
}

@Composable
private fun SmallButton(label: String, primary: Boolean = false, onClick: () -> Unit) {
    Box(
        Modifier.heightIn(min = 44.dp).clip(Cut).background(if (primary) Red else Raised).clickable(onClick = onClick)
            .padding(horizontal = 16.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 14.sp, letterSpacing = 1.sp, color = Color.White)
    }
}

@Composable
private fun PhoneRow(phone: PhoneEntry, onRemove: (String) -> Unit) {
    var confirming by remember { mutableStateOf(false) }
    Row(
        Modifier.fillMaxWidth().heightIn(min = 60.dp).background(if (phone.online) Red.copy(alpha = 0.1f) else Color.Transparent)
            .padding(horizontal = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(8.dp).rotate(45f).background(if (phone.online) Red else Muted))
        Column(Modifier.weight(1f).padding(start = 12.dp)) {
            Text(phone.name + if (phone.you) " (this phone)" else "", color = TextMain, fontSize = 15.sp, maxLines = 1)
            Text(if (phone.online) "ONLINE" else "OFFLINE", fontFamily = Chakra, fontSize = 12.sp, letterSpacing = 1.sp,
                color = if (phone.online) RedText else Muted)
        }
        SmallButton("REMOVE") { confirming = true }
    }
    Divider()
    if (confirming) {
        AlertDialog(
            onDismissRequest = { confirming = false },
            shape = Cut,
            containerColor = Panel,
            title = { Text("Remove ${phone.name}?", fontFamily = Chakra, fontWeight = FontWeight.Bold) },
            text = {
                Text(
                    if (phone.you) "This phone will no longer be able to unlock the laptop. You'll need to pair it again from the laptop."
                    else "${phone.name} will no longer be able to unlock the laptop.",
                    color = Soft,
                )
            },
            confirmButton = { TextButton(onClick = { confirming = false; onRemove(phone.id) }) { Text("REMOVE", color = RedText, fontFamily = Chakra, fontWeight = FontWeight.Bold) } },
            dismissButton = { TextButton(onClick = { confirming = false }) { Text("CANCEL", color = TextMain, fontFamily = Chakra, fontWeight = FontWeight.Bold) } },
        )
    }
}
