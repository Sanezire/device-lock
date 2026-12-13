package com.sanezire.remotelock.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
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
import androidx.compose.ui.semantics.Role
import androidx.compose.foundation.selection.selectable
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.foundation.Image
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.sanezire.remotelock.UiState
import com.sanezire.remotelock.protocol.ActivityEntry
import java.time.LocalDate
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

/** Back button, laptop name, title and stripe, shared by the full-screen pages. */
@Composable
private fun ColumnScope.PageTop(state: UiState, title: String, onBack: () -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        TextButton(onClick = onBack) {
            Text("‹ BACK", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 15.sp, letterSpacing = 1.5.sp, color = TextMain)
        }
        Spacer(Modifier.weight(1f))
        Text(state.laptop?.name?.uppercase() ?: "", fontFamily = Chakra, fontSize = 13.sp, letterSpacing = 1.5.sp, color = Muted, maxLines = 1)
    }
    Text(title, Modifier.padding(top = 8.dp), fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 32.sp, lineHeight = 36.sp, color = TextMain)
    HazardStripe(Red.copy(alpha = 0.8f), Modifier.padding(top = 12.dp))
    state.message?.let { Text(it, Modifier.padding(top = 12.dp), color = RedText, fontSize = 14.sp) }
}

@Composable
private fun Loading(label: String) {
    Row(Modifier.padding(top = 32.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        CircularProgressIndicator(Modifier.size(20.dp), color = Red, strokeWidth = 2.dp)
        Text(label, fontFamily = Chakra, letterSpacing = 2.sp, color = Muted)
    }
}

private fun localTime(iso: String): OffsetDateTime? =
    runCatching { OffsetDateTime.parse(iso).atZoneSameInstant(ZoneId.systemDefault()).toOffsetDateTime() }.getOrNull()

private val Clock = DateTimeFormatter.ofPattern("HH:mm")

private fun dayLabel(day: LocalDate): String {
    val today = LocalDate.now()
    return when (day) {
        today -> "TODAY"
        today.minusDays(1) -> "YESTERDAY"
        else -> day.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)).uppercase()
    }
}

/** The laptop's history: locks, unlocks, wrong passwords and live view, newest first. */
@Composable
fun ActivityScreen(state: UiState, onBack: () -> Unit, onPhoto: (ActivityEntry) -> Unit) {
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 24.dp, vertical = 20.dp)) {
            PageTop(state, "Activity", onBack)
            val entries = state.activity
            when {
                entries == null -> Loading("LOADING ACTIVITY")
                entries.isEmpty() -> Text("Nothing has happened yet. Locks, unlocks and wrong passwords will show here.",
                    Modifier.padding(top = 24.dp), color = Soft, fontSize = 15.sp, lineHeight = 22.sp)
                else -> {
                    val byDay = entries.groupBy { localTime(it.at)?.toLocalDate() }
                    LazyColumn(Modifier.weight(1f)) {
                        byDay.forEach { (day, rows) ->
                            item(key = "day-$day") { DayHeading(day?.let(::dayLabel) ?: "EARLIER") }
                            items(rows, key = { it.id }) { ActivityRow(it, state.photos[it.photo], onPhoto) }
                        }
                        item { Text("The laptop keeps the last 500 events.", Modifier.padding(vertical = 16.dp), color = Muted, fontSize = 13.sp) }
                    }
                }
            }
        }
    }
}

@Composable
private fun DayHeading(label: String) {
    Row(Modifier.padding(top = 18.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(6.dp).background(Red))
        Text(label, Modifier.padding(start = 10.dp), fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 12.sp,
            letterSpacing = 3.sp, color = Muted)
    }
}

@Composable
private fun ActivityRow(entry: ActivityEntry, photo: ByteArray?, onPhoto: (ActivityEntry) -> Unit) {
    val alarming = entry.kind == "failed" || entry.kind == "alert"
    val title = if (entry.count > 1) "${entry.text}, ${entry.count} tries" else entry.text
    Row(
        Modifier.fillMaxWidth().heightIn(min = 60.dp).background(if (alarming) Red.copy(alpha = 0.12f) else Color.Transparent)
            .then(if (entry.photo != null) Modifier.clickable { onPhoto(entry) } else Modifier)
            .padding(horizontal = 12.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        val marker = Modifier.size(9.dp).rotate(45f)
        when (entry.kind) {
            "call" -> Box(marker.border(1.5.dp, Red))
            "unlocked" -> Box(marker.background(TextMain))
            "locked" -> Box(marker.background(Color(0xFF5B5B63)))
            "message" -> Box(marker.border(1.5.dp, TextMain))
            "file" -> Box(marker.border(1.5.dp, Soft))
            "screenshot" -> Box(marker.border(1.5.dp, Red))
            else -> Box(marker.background(Red))
        }
        Column(Modifier.weight(1f).padding(start = 14.dp)) {
            Text(title, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 16.sp, color = TextMain)
            val detail = listOfNotNull(entry.detail, if (entry.photo != null) "photo taken" else null).joinToString(" · ")
            if (detail.isNotEmpty()) Text(detail, Modifier.padding(top = 2.dp), color = Muted, fontSize = 13.sp)
        }
        if (entry.photo != null) {
            val image = remember(photo) { photo?.let { android.graphics.BitmapFactory.decodeByteArray(it, 0, it.size)?.asImageBitmap() } }
            Box(Modifier.padding(end = 10.dp).size(52.dp).clip(Cut).background(Raised).border(1.dp, Red.copy(alpha = 0.6f), Cut)
                .semantics { contentDescription = "Photo from the wrong password" }) {
                image?.let { Image(it, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop) }
            }
        }
        Text(localTime(entry.at)?.format(Clock) ?: "", color = Muted, fontSize = 13.sp)
    }
    HorizontalDivider(color = Line, thickness = 1.dp)
}

private const val NoteMax = 140

/**
 * Send a message to the laptop: shown at the top of its screen when unlocked (for 5 seconds, or kept), or on its
 * lock screen when locked.
 */
@Composable
fun NoteScreen(state: UiState, onBack: () -> Unit, onSend: (text: String, keep: Boolean, sound: Boolean) -> Unit, onClear: () -> Unit) {
    val locked = state.status?.locked == true || state.status?.windowsLocked == true
    val showing = if (locked) state.settings?.phoneMessage else state.settings?.screenMessage
    var text by rememberSaveable { mutableStateOf("") }
    var keep by rememberSaveable { mutableStateOf(false) }
    var sound by rememberSaveable { mutableStateOf(true) }
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 24.dp, vertical = 20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Column { PageTop(state, "Send a message", onBack) }
            Row(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(8.dp).rotate(45f).background(if (locked) Red else TextMain))
                Text(if (locked) "Laptop is locked: shows on its lock screen until you clear it or it unlocks"
                    else "Laptop is unlocked: shows at the top of its screen",
                    Modifier.padding(start = 12.dp), color = Soft, fontSize = 14.sp, lineHeight = 19.sp)
            }
            Text("MESSAGE", fontFamily = Chakra, fontSize = 12.sp, letterSpacing = 2.sp, color = Muted)
            BasicTextField(
                value = text,
                onValueChange = { text = it.replace('\n', ' ').take(NoteMax) },
                textStyle = TextStyle(color = TextMain, fontSize = 16.sp, lineHeight = 24.sp),
                cursorBrush = SolidColor(Red),
                modifier = Modifier.fillMaxWidth().height(120.dp).clip(Cut).background(Raised).padding(14.dp)
                    .semantics { contentDescription = "Message, up to $NoteMax characters" },
            )
            Row {
                Text("Up to $NoteMax characters", Modifier.weight(1f), color = Muted, fontSize = 13.sp)
                Text("${text.length} / $NoteMax", color = Muted, fontSize = 13.sp)
            }
            if (!locked) CheckRow("Keep it on screen", "Otherwise it disappears after 5 seconds", keep) { keep = it }
            CheckRow("Play a sound", "A short chime when it arrives", sound) { sound = it }
            if (showing != null) Status("Showing now: \"$showing\"")
            state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }
            Spacer(Modifier.weight(1f))
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                NoteButton("CLEAR", primary = false, enabled = showing != null, modifier = Modifier.weight(1f)) { onClear() }
                NoteButton("SEND", primary = true, enabled = text.isNotBlank() && state.status != null, modifier = Modifier.weight(1f)) {
                    onSend(text.trim(), keep && !locked, sound)
                    text = ""
                }
            }
        }
    }
}

@Composable
private fun CheckRow(label: String, note: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 52.dp).clickable { onChange(!checked) }
            .semantics { contentDescription = "$label, ${if (checked) "on" else "off"}" },
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier.size(22.dp).background(if (checked) Red else Color.Transparent)
                .border(2.dp, if (checked) Red else Muted),
            contentAlignment = Alignment.Center,
        ) { if (checked) Text("✓", color = Color.White, fontSize = 14.sp, fontWeight = FontWeight.Bold) }
        Column(Modifier.padding(start = 12.dp)) {
            Text(label, color = TextMain, fontSize = 15.sp)
            Text(note, color = Muted, fontSize = 12.sp)
        }
    }
    HorizontalDivider(color = Line, thickness = 1.dp)
}

@Composable
private fun Status(text: String) {
    Row(Modifier.fillMaxWidth().clip(Cut).background(Red.copy(alpha = 0.12f)).padding(14.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(8.dp).rotate(45f).background(Red))
        Text(text, Modifier.padding(start = 12.dp), color = Soft, fontSize = 14.sp)
    }
}

@Composable
private fun NoteButton(label: String, primary: Boolean, enabled: Boolean, modifier: Modifier, onClick: () -> Unit) {
    Box(
        modifier.heightIn(min = 60.dp).clip(Cut)
            .background(if (!enabled) Raised.copy(alpha = 0.05f) else if (primary) Red else Raised)
            .clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 15.sp, letterSpacing = 1.5.sp,
            color = if (enabled) Color.White else Muted)
    }
}

/** One wrong-password photo, full size, with save and delete. */
@Composable
fun PhotoScreen(state: UiState, onBack: () -> Unit, onSave: (String) -> Unit, onDelete: (String) -> Unit) {
    val entry = state.viewingPhoto ?: return
    val id = entry.photo ?: return
    val bytes = state.photos[id]
    val image = remember(bytes) { bytes?.let { android.graphics.BitmapFactory.decodeByteArray(it, 0, it.size)?.asImageBitmap() } }
    val at = localTime(entry.at)
    var confirming by remember { mutableStateOf(false) }
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 24.dp, vertical = 20.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)) {
            TextButton(onClick = onBack) {
                Text("‹ BACK", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 15.sp, letterSpacing = 1.5.sp, color = TextMain)
            }
            Text("WRONG PASSWORD", fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 12.sp, letterSpacing = 3.sp, color = Red)
            Text(at?.let { (dayLabel(it.toLocalDate()).lowercase().replaceFirstChar { c -> c.uppercase() }) + ", " + it.format(Clock) } ?: "",
                fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 26.sp, color = TextMain)
            Box(Modifier.fillMaxWidth().weight(1f).clip(Cut).background(Color(0xFF15161A)), contentAlignment = Alignment.Center) {
                if (image != null) Image(image, "Photo taken on the wrong password", Modifier.fillMaxSize(), contentScale = ContentScale.Fit)
                else Loading("LOADING PHOTO")
            }
            val until = at?.plusDays(10)?.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM))
            Text("Kept encrypted on the laptop${if (until != null) " until $until" else ""}, then deleted. It's never uploaded anywhere.",
                color = Soft, fontSize = 14.sp, lineHeight = 20.sp)
            state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                NoteButton("SAVE TO PHONE", primary = false, enabled = bytes != null, modifier = Modifier.weight(1f)) { onSave(id) }
                NoteButton("DELETE", primary = true, enabled = true, modifier = Modifier.weight(1f)) { confirming = true }
            }
        }
    }
    if (confirming) {
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { confirming = false },
            shape = Cut,
            containerColor = Panel,
            title = { Text("Delete this photo?", fontFamily = Chakra, fontWeight = FontWeight.Bold) },
            text = { Text("It's deleted from the laptop. A copy you saved to the phone stays.", color = Soft) },
            confirmButton = { TextButton(onClick = { confirming = false; onDelete(id) }) { Text("DELETE", color = RedText, fontFamily = Chakra, fontWeight = FontWeight.Bold) } },
            dismissButton = { TextButton(onClick = { confirming = false }) { Text("CANCEL", color = TextMain, fontFamily = Chakra, fontWeight = FontWeight.Bold) } },
        )
    }
}

/** Files picked on the phone or shared to the app, sent one after another to the laptop's Downloads. */
@Composable
fun FilesScreen(
    state: UiState, onBack: () -> Unit, onAdd: () -> Unit, onRemove: (android.net.Uri) -> Unit,
    onSend: () -> Unit, onCancel: () -> Unit,
    onTab: (Int) -> Unit = {}, onBrowse: (String, String) -> Unit = { _, _ -> }, onDownload: (com.sanezire.remotelock.protocol.RemoteFile) -> Unit = {},
) {
    val files = state.outgoing
    val sending = state.sendingFiles
    val online = state.connection == com.sanezire.remotelock.Connection.Online
    val left = files.filter { it.state != com.sanezire.remotelock.FileState.Sent }
    val done = files.isNotEmpty() && left.isEmpty()
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 24.dp, vertical = 20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Column { PageTop(state, "Files", onBack) }
            Row(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(4.dp), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                listOf("SEND TO LAPTOP", "FROM LAPTOP").forEachIndexed { i, label ->
                    val on = state.filesTab == i
                    Box(Modifier.weight(1f).heightIn(min = 40.dp).clip(Cut).background(if (on) Red else Color.Transparent)
                        .selectable(on, role = Role.Tab) { onTab(i) }, contentAlignment = Alignment.Center) {
                        Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.5.sp, color = if (on) Color.White else Muted)
                    }
                }
            }
            if (state.filesTab == 1) { RemoteFiles(state, onBrowse, onDownload); return@Column }
            Row(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(8.dp).rotate(45f).background(TextMain))
                Text("Saved to the laptop's Downloads folder", Modifier.padding(start = 12.dp), color = Soft, fontSize = 14.sp)
            }
            val position = files.indexOfFirst { it.state == com.sanezire.remotelock.FileState.Sending } + 1
            Text(if (sending && position > 0) "SENDING · $position OF ${files.size}" else "FILES",
                fontFamily = Chakra, fontSize = 12.sp, letterSpacing = 2.sp, color = Muted)
            LazyColumn(Modifier.weight(1f, fill = false), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(files, key = { it.uri.toString() }) { file -> FileRow(file, removable = !sending) { onRemove(file.uri) } }
                if (!sending) item {
                    Box(
                        Modifier.fillMaxWidth().heightIn(min = 48.dp).border(1.dp, Muted.copy(alpha = 0.5f), Cut).clip(Cut)
                            .clickable(onClick = onAdd),
                        contentAlignment = Alignment.Center,
                    ) { Text("+ ADD FILES", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.5.sp, color = Soft) }
                }
            }
            val total = left.sumOf { it.size.coerceAtLeast(0) }
            if (files.isEmpty()) Text("Pick files here, or use Share → Iraac's Lock from Gallery, Files or any other app.",
                color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
            else if (sending) Text("Keep the app open until it's done. If the connection drops, the unfinished file is thrown away on the laptop; send it again.",
                color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
            else if (!done) Text("${left.size} ${if (left.size == 1) "file" else "files"} · ${fileSize(total)} · up to 500 MB each",
                color = Muted, fontSize = 13.sp)
            if (!online && !done) Text("Not connected to the laptop.", color = RedText, fontSize = 14.sp)
            state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }
            Spacer(Modifier.weight(1f))
            when {
                sending -> NoteButton("CANCEL", primary = false, enabled = true, modifier = Modifier.fillMaxWidth(), onClick = onCancel)
                done -> NoteButton("DONE", primary = true, enabled = true, modifier = Modifier.fillMaxWidth(), onClick = onBack)
                else -> NoteButton(if (left.size == 1) "SEND 1 FILE" else "SEND ${left.size} FILES", primary = true,
                    enabled = left.isNotEmpty() && online, modifier = Modifier.fillMaxWidth(), onClick = onSend)
            }
        }
    }
}

@Composable
private fun FileRow(file: com.sanezire.remotelock.OutgoingFile, removable: Boolean, onRemove: () -> Unit) {
    val state = file.state
    Column(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(12.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(width = 34.dp, height = 40.dp).background(Color(0x1AFFFFFF)), contentAlignment = Alignment.BottomCenter) {
                Text(file.name.substringAfterLast('.', "").take(4).uppercase(), Modifier.padding(bottom = 4.dp),
                    fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 9.sp, letterSpacing = 1.sp, color = Soft)
            }
            Column(Modifier.weight(1f).padding(horizontal = 10.dp)) {
                Text(file.name, color = TextMain, fontSize = 15.sp, maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
                Text(if (state == com.sanezire.remotelock.FileState.Sending && file.size > 0) "${fileSize(file.sent)} of ${fileSize(file.size)}"
                    else if (file.size >= 0) fileSize(file.size) else "", color = Muted, fontSize = 12.sp)
            }
            when (state) {
                com.sanezire.remotelock.FileState.Sent -> Tag("SENT", TextMain)
                com.sanezire.remotelock.FileState.Failed -> if (removable) RemoveButton(file.name, onRemove) else Tag("FAILED", RedText)
                com.sanezire.remotelock.FileState.Sending -> Tag(if (file.size > 0) "${(file.sent * 100 / file.size).coerceIn(0, 100)}%" else "…", RedText)
                com.sanezire.remotelock.FileState.Waiting -> if (removable) RemoveButton(file.name, onRemove) else Tag("WAITING", Muted)
            }
        }
        if (state == com.sanezire.remotelock.FileState.Sending && file.size > 0) {
            Box(Modifier.padding(top = 8.dp).fillMaxWidth().height(3.dp).background(Color(0x1AFFFFFF))) {
                Box(Modifier.fillMaxWidth((file.sent.toFloat() / file.size).coerceIn(0f, 1f)).height(3.dp).background(Red))
            }
        }
        file.error?.let { Text(it, Modifier.padding(top = 6.dp), color = RedText, fontSize = 13.sp) }
    }
}

@Composable
private fun Tag(text: String, color: Color) =
    Text(text, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 12.sp, letterSpacing = 1.5.sp, color = color)

@Composable
private fun RemoveButton(name: String, onClick: () -> Unit) {
    Box(Modifier.size(40.dp).clickable(onClick = onClick).semantics { contentDescription = "Remove $name" },
        contentAlignment = Alignment.Center) { Text("✕", color = Muted, fontSize = 16.sp) }
}

private fun fileSize(bytes: Long): String = when {
    bytes < 1024 -> "$bytes B"
    bytes < 1024 * 1024 -> "${bytes / 1024} KB"
    bytes < 1024L * 1024 * 1024 -> "%.1f MB".format(bytes / 1024.0 / 1024)
    else -> "%.2f GB".format(bytes / 1024.0 / 1024 / 1024)
}

/** What's playing on the laptop, its play controls and its main volume. */
@Composable
fun MediaScreen(
    state: UiState, onBack: () -> Unit, onControl: (String) -> Unit, onVolume: (Int) -> Unit,
    onStep: (Int) -> Unit, onMute: (Boolean) -> Unit,
) {
    val media = state.media
    val cover = state.mediaCover?.second
    val image = remember(cover) { cover?.let { android.graphics.BitmapFactory.decodeByteArray(it, 0, it.size)?.asImageBitmap() } }
    val playing = media?.title != null
    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 24.dp, vertical = 20.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Column { PageTop(state, "Media and volume", onBack) }
            Text("NOW PLAYING", fontFamily = Chakra, fontSize = 12.sp, letterSpacing = 2.sp, color = Muted)
            if (media == null) {
                Box(Modifier.fillMaxWidth().height(112.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator(color = Red) }
            } else if (!playing) {
                Text("Nothing is playing on the laptop.", Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(18.dp),
                    color = Muted, fontSize = 15.sp)
            } else {
                Row(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.size(84.dp).background(Color(0x1AFFFFFF))) {
                        if (image != null) Image(image, contentDescription = "Cover", Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
                    }
                    Column(Modifier.weight(1f).padding(start = 14.dp)) {
                        media.app?.let { Text(it, color = Muted, fontSize = 12.sp) }
                        Text(media.title ?: "", fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 18.sp, color = TextMain,
                            maxLines = 2, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
                        media.artist?.let { Text(it, color = Soft, fontSize = 14.sp, maxLines = 1) }
                    }
                }
            }
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(14.dp, Alignment.CenterHorizontally),
                verticalAlignment = Alignment.CenterVertically) {
                MediaButton("⏮", "Previous", primary = false, big = false, enabled = media?.canPrevious == true) { onControl("previous") }
                MediaButton(if (media?.playing == true) "❚❚" else "▶", if (media?.playing == true) "Pause" else "Play",
                    primary = true, big = true, enabled = media != null) { onControl("toggle") }
                MediaButton("⏭", "Next", primary = false, big = false, enabled = media?.canNext == true) { onControl("next") }
            }
            Text("LAPTOP VOLUME", fontFamily = Chakra, fontSize = 12.sp, letterSpacing = 2.sp, color = Muted)
            val volume = media?.volume ?: 0
            val muted = media?.muted == true
            var dragging by remember { mutableStateOf<Float?>(null) }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                Box(
                    Modifier.heightIn(min = 48.dp).clip(Cut).background(if (muted) Red else Raised)
                        .clickable(enabled = media != null) { onMute(!muted) }.padding(horizontal = 14.dp)
                        .semantics { contentDescription = if (muted) "Unmute the laptop" else "Mute the laptop" },
                    contentAlignment = Alignment.Center,
                ) { Text(if (muted) "MUTED" else "MUTE", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 12.sp, letterSpacing = 1.sp, color = Color.White) }
                androidx.compose.material3.Slider(
                    value = dragging ?: volume.toFloat(),
                    onValueChange = { dragging = it },
                    onValueChangeFinished = { dragging?.let { onVolume(it.toInt()) }; dragging = null },
                    valueRange = 0f..100f,
                    enabled = media != null,
                    colors = androidx.compose.material3.SliderDefaults.colors(
                        thumbColor = if (muted) Muted else Red, activeTrackColor = if (muted) Muted else Red,
                        inactiveTrackColor = Color(0x1FFFFFFF),
                    ),
                    modifier = Modifier.weight(1f).semantics { contentDescription = "Laptop volume" },
                )
                Text("${(dragging ?: volume.toFloat()).toInt()}", Modifier.width(40.dp), fontFamily = Chakra, fontWeight = FontWeight.Bold,
                    fontSize = 18.sp, color = if (muted) Muted else TextMain, textAlign = androidx.compose.ui.text.style.TextAlign.End)
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                NoteButton("− 10", primary = false, enabled = media != null, modifier = Modifier.weight(1f)) { onStep(-10) }
                NoteButton("+ 10", primary = false, enabled = media != null, modifier = Modifier.weight(1f)) { onStep(10) }
            }
            state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }
            Spacer(Modifier.weight(1f))
            Text("Works while the laptop is locked too. Controls whatever shows in the Windows media controls: Spotify, YouTube in a browser, Media Player and others.",
                color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
        }
    }
}

@Composable
private fun MediaButton(symbol: String, label: String, primary: Boolean, big: Boolean, enabled: Boolean, onClick: () -> Unit) {
    val size = if (big) 76.dp else 60.dp
    Box(
        Modifier.size(size).clip(Cut).background(if (!enabled) Raised.copy(alpha = 0.05f) else if (primary) Red else Raised)
            .clickable(enabled = enabled, onClick = onClick).semantics { contentDescription = label },
        contentAlignment = Alignment.Center,
    ) { Text(symbol, color = if (enabled) Color.White else Muted, fontSize = if (big) 24.sp else 18.sp) }
}


/** Downloads, Desktop or Documents on the laptop: tap a folder to open it, a file to save it on the phone. */
@Composable
private fun ColumnScope.RemoteFiles(
    state: UiState, onBrowse: (String, String) -> Unit, onDownload: (com.sanezire.remotelock.protocol.RemoteFile) -> Unit,
) {
    val folder = state.remote ?: return
    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        listOf("downloads" to "DOWNLOADS", "desktop" to "DESKTOP", "documents" to "DOCUMENTS").forEach { (root, label) ->
            val on = folder.root == root
            Box(Modifier.clip(Cut).background(if (on) TextMain else Raised).selectable(on, role = Role.Tab) { onBrowse(root, "") }
                .padding(horizontal = 12.dp, vertical = 9.dp)) {
                Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 12.sp, letterSpacing = 1.sp, color = if (on) Void else Soft)
            }
        }
    }
    val rootName = folder.root.replaceFirstChar { it.uppercase() }
    Text(if (folder.path.isEmpty()) rootName else "$rootName › ${folder.path.replace("/", " › ")}", color = Muted, fontSize = 13.sp,
        maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
    LazyColumn(Modifier.weight(1f)) {
        if (folder.path.isNotEmpty()) item {
            RemoteRow("‹ Up", "Back to the folder above", folder = true, right = null) { onBrowse(folder.root, folder.path.substringBeforeLast('/', "")) }
        }
        val entries = folder.entries
        when {
            folder.error != null -> item { Text(folder.error, Modifier.padding(vertical = 12.dp), color = RedText, fontSize = 14.sp) }
            entries == null -> item { Box(Modifier.fillMaxWidth().padding(24.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator(color = Red) } }
            entries.isEmpty() -> item { Text("This folder is empty.", Modifier.padding(vertical = 12.dp), color = Muted, fontSize = 14.sp) }
            else -> items(entries, key = { it.name }) { file ->
                val key = "${folder.root}/${if (folder.path.isEmpty()) file.name else "${folder.path}/${file.name}"}"
                val d = state.downloads[key]
                val right: Pair<String, Color>? = when {
                    file.folder -> null
                    d == null -> null
                    d.saved -> "SAVED" to TextMain
                    d.error != null -> "FAILED" to RedText
                    d.size > 0 -> "${(d.received * 100 / d.size).coerceIn(0, 100)}%" to RedText
                    else -> "…" to RedText
                }
                val meta = if (file.folder) "Folder" else listOf(fileSize(file.size), modifiedText(file.modified)).filter { it.isNotEmpty() }.joinToString(" · ")
                Column {
                    RemoteRow(file.name, d?.error ?: meta, file.folder, right) {
                        if (file.folder) onBrowse(folder.root, if (folder.path.isEmpty()) file.name else "${folder.path}/${file.name}")
                        else if (d == null || d.saved || d.error != null) onDownload(file)
                    }
                }
            }
        }
        if (folder.more) item { Text("Showing the first 500.", Modifier.padding(vertical = 8.dp), color = Muted, fontSize = 13.sp) }
    }
    state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }
    Text("Tap a file to save it in the phone's Downloads › Iraac's Lock. Up to 500 MB each.", color = Muted, fontSize = 13.sp, lineHeight = 18.sp)
}

@Composable
private fun RemoteRow(name: String, meta: String, folder: Boolean, right: Pair<String, Color>?, onClick: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clickable(onClick = onClick).drawBehind {
            drawLine(Color(0x0FFFFFFF), androidx.compose.ui.geometry.Offset(0f, size.height), androidx.compose.ui.geometry.Offset(size.width, size.height), 1f)
        }.padding(vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(width = 26.dp, height = 22.dp).border(1.5.dp, if (folder) Soft else Muted, Cut))
        Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
            Text(name, color = TextMain, fontSize = 15.sp, maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
            if (meta.isNotEmpty()) Text(meta, color = if (meta.startsWith("The ") || meta.startsWith("Lost") || meta.startsWith("Part")) RedText else Muted,
                fontSize = 12.sp, maxLines = 1)
        }
        right?.let { (text, color) -> Text(text, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 12.sp, letterSpacing = 1.sp, color = color) }
    }
}

private fun modifiedText(iso: String): String = runCatching {
    val time = java.time.OffsetDateTime.parse(iso).atZoneSameInstant(java.time.ZoneId.systemDefault())
    val today = java.time.LocalDate.now()
    when (time.toLocalDate()) {
        today -> "Today ${time.toLocalTime().withNano(0).toString().take(5)}"
        today.minusDays(1) -> "Yesterday"
        else -> time.format(java.time.format.DateTimeFormatter.ofPattern("d MMM yyyy"))
    }
}.getOrDefault("")

/** One full-size picture of the laptop's screens: zoom, save, share, or take another. */
@Composable
fun ScreenshotScreen(state: UiState, onBack: () -> Unit, onAgain: () -> Unit, onSave: () -> Unit, onShare: () -> Unit) {
    val shot = state.shot ?: return
    val image = remember(shot.jpeg) { shot.jpeg?.let { android.graphics.BitmapFactory.decodeByteArray(it, 0, it.size)?.asImageBitmap() } }
    var scale by remember(shot.jpeg) { mutableStateOf(1f) }
    var pan by remember(shot.jpeg) { mutableStateOf(androidx.compose.ui.geometry.Offset.Zero) }
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        if (image != null) Image(image, contentDescription = "Screenshot of the laptop", contentScale = ContentScale.Fit,
            modifier = Modifier.fillMaxSize().pointerInput(shot.jpeg) {
                detectTransformGestures { _, move, zoom, _ ->
                    scale = (scale * zoom).coerceIn(1f, 6f)
                    pan = if (scale == 1f) androidx.compose.ui.geometry.Offset.Zero else pan + move
                }
            }.graphicsLayer { scaleX = scale; scaleY = scale; translationX = pan.x; translationY = pan.y })
        else if (shot.loading) CircularProgressIndicator(Modifier.align(Alignment.Center), color = Red)
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 18.dp, vertical = 16.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("‹ BACK", Modifier.clickable(onClick = onBack).padding(vertical = 8.dp), fontFamily = Chakra, fontWeight = FontWeight.Bold,
                    fontSize = 15.sp, letterSpacing = 1.5.sp, color = TextMain)
                Spacer(Modifier.weight(1f))
                if (image != null) Text("${shot.width} × ${shot.height}", color = Muted, fontSize = 12.sp)
            }
            Spacer(Modifier.weight(1f))
            if (image != null && scale == 1f) Text("Pinch to zoom", Modifier.align(Alignment.CenterHorizontally).padding(bottom = 10.dp), color = Muted, fontSize = 12.sp)
            state.message?.let { Text(it, Modifier.padding(bottom = 10.dp), color = if (shot.savedUri != null) Soft else RedText, fontSize = 14.sp) }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                NoteButton("AGAIN", primary = false, enabled = !shot.loading, modifier = Modifier.weight(1f), onClick = onAgain)
                NoteButton("SHARE", primary = false, enabled = image != null, modifier = Modifier.weight(1f), onClick = onShare)
                NoteButton(if (shot.savedUri != null) "SAVED" else "SAVE", primary = true, enabled = image != null && shot.savedUri == null,
                    modifier = Modifier.weight(1f), onClick = onSave)
            }
        }
    }
}
