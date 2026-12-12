package com.sanezire.remotelock.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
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
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.activity.compose.BackHandler
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.sanezire.remotelock.CallController
import com.sanezire.remotelock.UiState
import kotlinx.coroutines.delay
import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.abs

/** Watching and talking to whoever is at the laptop, and controlling it from the screen view. */
@Composable
fun CallScreen(
    state: UiState, controller: CallController?, onEnd: () -> Unit, onMute: () -> Unit, onSpeaker: () -> Unit,
    onView: (screen: Boolean) -> Unit, onControl: () -> Unit, onStopControl: () -> Unit, onInput: (JSONObject) -> Unit,
    onSendMessage: (text: String, keep: Boolean, sound: Boolean) -> Unit,
    onSoundOn: () -> Unit = {},
) {
    val call = state.call ?: return
    var composing by rememberSaveable { mutableStateOf(false) }
    val locked = state.status?.locked == true || state.status?.windowsLocked == true
    val composer: @Composable (Boolean) -> Unit = { dark ->
        MessageComposer(locked, dark, onClose = { composing = false }) { text, keep, sound ->
            onSendMessage(text, keep, sound); composing = false
        }
    }
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(call.connected) { while (true) { now = System.currentTimeMillis(); delay(500) } }
    val seconds = if (call.connected) ((now - call.startedAt) / 1000).coerceAtLeast(0) else 0
    val controlling = call.controlling && call.screen
    val zoom = remember { ZoomState() }
    var fullscreen by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(controlling) { if (!controlling) { fullscreen = false; zoom.reset() } }
    FullscreenEffect(fullscreen && controlling)
    if (fullscreen && controlling) {
        BackHandler { fullscreen = false }
        FullscreenControl(call, controller, zoom, seconds, state.message, composing, { composing = !composing }, composer,
            onExit = { fullscreen = false }, onEnd = onEnd, onInput = onInput)
        return
    }

    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = if (controlling) 12.dp else 20.dp, vertical = 12.dp),
            verticalArrangement = Arrangement.spacedBy(if (controlling) 8.dp else 14.dp)) {
            if (controlling) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Box(Modifier.size(8.dp).clip(CircleShape).background(Red))
                    // The time sits under the label, so the buttons on the right never squeeze it.
                    Column(Modifier.weight(1f)) {
                        Text("CONTROLLING", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.5.sp,
                            color = RedText, maxLines = 1, softWrap = false)
                        Text("%02d:%02d".format(seconds / 60, seconds % 60), fontFamily = Chakra, fontSize = 12.sp, color = Muted,
                            maxLines = 1, softWrap = false)
                    }
                    SmallAction("MSG", primary = false, active = composing) { composing = !composing }
                    SmallAction("⛶", primary = false) { fullscreen = true }
                    SmallAction("STOP", primary = false, onClick = onStopControl)
                    SmallAction("END", primary = true, onClick = onEnd)
                }
            } else {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    TextButton(onClick = onEnd) { Text("‹", fontSize = 22.sp, color = TextMain, fontFamily = Chakra) }
                    Text(state.laptop?.name?.uppercase() ?: "", Modifier.weight(1f), fontFamily = Chakra, fontWeight = FontWeight.Bold,
                        fontSize = 13.sp, letterSpacing = 1.5.sp, color = TextMain, maxLines = 1)
                    Box(Modifier.size(8.dp).clip(CircleShape).background(if (call.connected) Red else Muted))
                    Text(if (call.connected) "LIVE %02d:%02d".format(seconds / 60, seconds % 60) else if (call.reconnecting) "RECONNECTING" else "CONNECTING",
                        fontFamily = Chakra, fontSize = 13.sp, letterSpacing = 1.5.sp, color = TextMain)
                    if (call.connected) SmallAction("MSG", primary = false, active = composing) { composing = !composing }
                }
                Row(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(4.dp), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                    ViewTab("CAMERA", selected = !call.screen, Modifier.weight(1f)) { onView(false) }
                    ViewTab("SCREEN", selected = call.screen, Modifier.weight(1f)) { onView(true) }
                }
            }

            if (call.soundOff) SoundOffNote(onSoundOn)
            if (controlling) ZoomBar(zoom, Modifier.fillMaxWidth())
            Video(controller, call.connected, call.screen, controlling, call.reconnecting, call.reconnectUntil, onInput,
                Modifier.fillMaxWidth().weight(1f), zoom)

            if (controlling) {
                Text("Tap to click · hold to right-click · drag to move · two fingers to scroll or zoom",
                    fontSize = 12.sp, color = Muted, lineHeight = 16.sp)
                if (composing) composer(false)
                ControlKeys(call.editing, call.typingInto, onInput)
                state.message?.let { Text(it, color = RedText, fontSize = 13.sp) }
            } else {
                if (composing && call.connected) composer(false)
                else if (call.screen && call.connected) {
                    ControlButton(starting = call.controlStarting, onClick = onControl)
                    Text("Asks for your fingerprint each time. Only works while the laptop is unlocked, and the laptop shows that it's being controlled.",
                        fontSize = 13.sp, color = Muted, lineHeight = 18.sp)
                } else {
                    Row(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(horizontal = 14.dp, vertical = 12.dp),
                        verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text("LAPTOP MICROPHONE", fontFamily = Chakra, fontSize = 12.sp, letterSpacing = 2.sp, color = Muted)
                            Text(if (call.muted) "You're muted; they can't hear you" else "They hear you through the laptop",
                                fontSize = 14.sp, color = Soft)
                        }
                        LevelMeter(call.laptopLevel)
                    }
                    Text("Your camera is never shown on the laptop.", fontSize = 13.sp, color = Muted)
                }
                state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    CallButton(if (call.muted) "UNMUTE" else "MUTE ME", active = call.muted, onMute, Modifier.weight(1f))
                    CallButton(if (call.speaker) "SPEAKER" else "EARPIECE", active = false, onSpeaker, Modifier.weight(1f))
                    CallButton("END", active = true, onEnd, Modifier.weight(1f))
                }
            }
        }
    }
}

/** The laptop's picture. While controlling, touches become mouse input and two fingers zoom or scroll. */
@Composable
private fun Video(
    controller: CallController?, connected: Boolean, screen: Boolean, controlling: Boolean,
    reconnecting: Boolean, reconnectUntil: Long, onInput: (JSONObject) -> Unit, modifier: Modifier,
    zoom: ZoomState, framed: Boolean = true,
) {
    var tap by remember { mutableStateOf<Offset?>(null) }
    LaunchedEffect(tap) { if (tap != null) { delay(400); tap = null } }
    val send by rememberUpdatedState(onInput)

    fun toScreen(touch: Offset) = zoom.toScreen(touch)

    fun pointer(type: String, at: Offset, button: String? = null, extra: (JSONObject) -> Unit = {}) {
        val (x, y) = toScreen(at) ?: return
        send(JSONObject().put("t", type).put("x", x).put("y", y).also { o -> button?.let { o.put("b", it) }; extra(o) })
    }

    Box(
        modifier.clipToBounds().background(Color(0xFF15161A))
            .then(if (controlling && framed) Modifier.border(2.dp, Red.copy(alpha = 0.7f)) else Modifier)
            .onSizeChanged { zoom.box = Size(it.width.toFloat(), it.height.toFloat()) }
            .pointerInput(controlling) {
                if (!controlling) return@pointerInput
                val slop = viewConfiguration.touchSlop
                awaitEachGesture {
                    val first = awaitFirstDown(requireUnconsumed = true)
                    first.consume()
                    val startedAt = System.currentTimeMillis()
                    var mode = 0 // 0 undecided, 1 dragging, 2 two fingers, 3 finished (long press)
                    var last = first.position
                    var lastMove = 0L
                    var previousCentre: Offset? = null
                    var previousSpread = 0f
                    var twoFinger = 0 // 0 undecided, 1 zoom, 2 scroll
                    var zoomSoFar = 1f
                    var panSoFar = Offset.Zero
                    var scrollPending = 0f
                    while (true) {
                        val left = 500 - (System.currentTimeMillis() - startedAt)
                        val event = if (mode == 0) {
                            if (left > 0) withTimeoutOrNull(left) { awaitPointerEvent() } else null
                        } else awaitPointerEvent()
                        if (event == null) {
                            // Held still: right-click.
                            pointer("click", first.position, "r")
                            tap = first.position
                            mode = 3
                            continue
                        }
                        val pressed = event.changes.filter { it.pressed }
                        event.changes.forEach { it.consume() }
                        if (pressed.isEmpty()) {
                            when (mode) {
                                0 -> { pointer("click", first.position, "l"); tap = first.position }
                                1 -> pointer("up", last, "l")
                            }
                            break
                        }
                        if (pressed.size >= 2 && (mode == 0 || mode == 2)) {
                            mode = 2
                            val centre = pressed.fold(Offset.Zero) { a, c -> a + c.position } / pressed.size.toFloat()
                            val spread = pressed.map { (it.position - centre).getDistance() }.average().toFloat()
                            previousCentre?.let { before ->
                                val factor = if (previousSpread > 1f) spread / previousSpread else 1f
                                val pan = centre - before
                                if (twoFinger == 0) {
                                    zoomSoFar *= factor
                                    panSoFar += pan
                                    if (abs(zoomSoFar - 1f) > 0.12f) twoFinger = 1
                                    else if (panSoFar.getDistance() > slop) twoFinger = 2
                                }
                                if (twoFinger == 1) {
                                    zoom.zoomBy(factor, pan)
                                } else if (twoFinger == 2) {
                                    scrollPending += pan.y
                                    if (abs(scrollPending) >= 15f) {
                                        // Natural scrolling: fingers down shows what's above. 120 is one wheel notch.
                                        pointer("wheel", centre) { it.put("dy", (scrollPending * 4).toInt()) }
                                        scrollPending = 0f
                                    }
                                }
                            }
                            previousCentre = centre
                            previousSpread = spread
                            continue
                        }
                        if (mode == 2 || mode == 3) { previousCentre = null; continue }
                        val position = pressed[0].position
                        if (mode == 0 && (position - first.position).getDistance() > slop) {
                            mode = 1
                            pointer("down", first.position, "l")
                        }
                        if (mode == 1) {
                            last = position
                            val time = System.currentTimeMillis()
                            if (time - lastMove > 33) {
                                lastMove = time
                                pointer("move", position)
                            }
                        }
                    }
                }
            },
        contentAlignment = Alignment.Center,
    ) {
        // A new call controller (after reconnecting) needs a new view attached to it.
        if (controller != null) key(controller) {
            Box(
                Modifier.aspectRatio(zoom.aspect).graphicsLayer {
                    scaleX = zoom.scale
                    scaleY = zoom.scale
                    translationX = zoom.offset.x
                    translationY = zoom.offset.y
                },
            ) {
                AndroidView(
                    factory = { context ->
                        TextureRenderer(context).apply {
                            init(controller.egl.eglBaseContext)
                            onFrameSize = { w, h -> if (w > 0 && h > 0) zoom.aspect = w.toFloat() / h }
                            controller.setRenderer(this)
                        }
                    },
                    onRelease = { renderer ->
                        controller.clearRenderer(renderer)
                        renderer.release()
                    },
                    modifier = Modifier.fillMaxSize(),
                )
            }
        }
        tap?.let { at ->
            Canvas(Modifier.fillMaxSize()) {
                drawCircle(Red, radius = 18.dp.toPx(), center = at, style = Stroke(2.dp.toPx()))
                drawCircle(Red, radius = 4.dp.toPx(), center = at)
            }
        }
        if (reconnecting) {
            var left by remember { mutableLongStateOf(15) }
            LaunchedEffect(reconnectUntil) {
                while (true) { left = ((reconnectUntil - System.currentTimeMillis() + 999) / 1000).coerceAtLeast(0); delay(250) }
            }
            Column(
                Modifier.fillMaxSize().background(Color(0xB3000000)).semantics { contentDescription = "Reconnecting to the laptop" },
                horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center,
            ) {
                CircularProgressIndicator(color = Red, strokeWidth = 2.dp, modifier = Modifier.size(28.dp))
                Text("RECONNECTING", Modifier.padding(top = 12.dp), fontFamily = Chakra, fontWeight = FontWeight.Bold,
                    fontSize = 16.sp, letterSpacing = 3.sp, color = TextMain)
                Text("Picking the call up again · ${left}s", Modifier.padding(top = 4.dp), fontSize = 13.sp, color = Soft)
            }
        } else if (!connected) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                CircularProgressIndicator(color = Red, strokeWidth = 2.dp, modifier = Modifier.size(28.dp))
                Text(if (screen) "STARTING THE SCREEN VIEW" else "STARTING THE LAPTOP CAMERA", Modifier.padding(top = 12.dp), fontFamily = Chakra,
                    fontSize = 12.sp, letterSpacing = 2.sp, color = Muted)
            }
        }
        if (controlling && zoom.scale > 1.01f) {
            Joystick(zoom, Modifier.align(Alignment.BottomStart).padding(16.dp))
            MiniMap(zoom, Modifier.align(Alignment.TopEnd).padding(10.dp))
        }
    }
}

/** Landscape, edge to edge: the laptop's screen fills the phone and the controls float over it. */
@Composable
private fun FullscreenControl(
    call: com.sanezire.remotelock.CallState, controller: CallController?, zoom: ZoomState, seconds: Long, message: String?,
    composing: Boolean, onCompose: () -> Unit, composer: @Composable (Boolean) -> Unit,
    onExit: () -> Unit, onEnd: () -> Unit, onInput: (JSONObject) -> Unit,
) {
    var shown by remember { mutableStateOf(true) }
    var touched by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(shown, touched, composing) { if (shown && !composing) { delay(4000); shown = false } }
    fun poke() { touched = System.currentTimeMillis() }
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        Video(controller, call.connected, true, true, call.reconnecting, call.reconnectUntil, onInput, Modifier.fillMaxSize(), zoom, framed = false)
        if (shown) {
            Row(Modifier.align(Alignment.TopCenter).fillMaxWidth().padding(horizontal = 40.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(Modifier.clip(Cut).background(Color(0xB308080A)).padding(horizontal = 12.dp, vertical = 9.dp),
                    verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.size(8.dp).clip(CircleShape).background(Red))
                    Text("CONTROLLING %02d:%02d".format(seconds / 60, seconds % 60), Modifier.padding(start = 8.dp),
                        fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 12.sp, letterSpacing = 1.5.sp, color = RedText)
                }
                ZoomBar(zoom, compact = true)
                Box(Modifier.weight(1f))
                SmallAction("MSG", primary = false, active = composing) { onCompose(); poke() }
                SmallAction("EXIT FULL SCREEN", primary = false) { onExit() }
                SmallAction("END", primary = true, onClick = onEnd)
            }
        } else {
            SmallAction("⌄ CONTROLS", primary = false, Modifier.align(Alignment.TopCenter).padding(top = 8.dp)) { shown = true; poke() }
        }
        Column(Modifier.align(Alignment.BottomEnd).padding(horizontal = 40.dp, vertical = 16.dp).fillMaxWidth(0.55f),
            horizontalAlignment = Alignment.End, verticalArrangement = Arrangement.spacedBy(6.dp)) {
            message?.let {
                Text(it, Modifier.clip(Cut).background(Color(0xCC08080A)).padding(horizontal = 12.dp, vertical = 6.dp),
                    color = Soft, fontSize = 13.sp)
            }
            if (composing) Box(Modifier.fillMaxWidth(0.8f)) { composer(true) }
            else ControlKeys(call.editing, call.typingInto, onInput, compact = true)
        }
    }
}

/** Another call has the phone's audio: say so, and offer to take it back once that call ends. */
@Composable
private fun SoundOffNote(onSoundOn: () -> Unit) {
    Row(Modifier.fillMaxWidth().clip(Cut).background(Color(0xFF1A0507)).border(1.dp, Color(0x73E8102A), Cut).padding(start = 12.dp, end = 6.dp, top = 8.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Text("You're in another call, so live view has no sound. End that call, then turn sound on.",
            Modifier.weight(1f).padding(end = 8.dp), color = Soft, fontSize = 13.sp, lineHeight = 18.sp)
        SmallAction("SOUND ON", primary = true, onClick = onSoundOn)
    }
}

private const val MessageMax = 140

/** A short message to the laptop's screen (or its lock screen when locked) without leaving the call. */
@Composable
private fun MessageComposer(locked: Boolean, dark: Boolean, onClose: () -> Unit, onSend: (String, Boolean, Boolean) -> Unit) {
    var text by rememberSaveable { mutableStateOf("") }
    var keep by rememberSaveable { mutableStateOf(false) }
    var sound by rememberSaveable { mutableStateOf(true) }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
    fun send() { if (text.isNotBlank()) { onSend(text.trim(), keep && !locked, sound); text = "" } }
    Column(
        Modifier.fillMaxWidth().clip(Cut).background(if (dark) Color(0xE008080A) else Raised)
            .border(1.dp, Color(0x73E8102A), Cut)
            .pointerInput(Unit) { awaitEachGesture { awaitFirstDown(requireUnconsumed = false) } }
            .padding(10.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(if (locked) "MESSAGE TO THE LOCK SCREEN" else "MESSAGE TO THE LAPTOP", Modifier.weight(1f),
                fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 11.sp, letterSpacing = 2.sp, color = Red)
            Box(Modifier.size(32.dp).selectable(false, role = Role.Button, onClick = onClose)
                .semantics { contentDescription = "Close message" }, contentAlignment = Alignment.Center) {
                Text("✕", color = Muted, fontSize = 16.sp)
            }
        }
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
            BasicTextField(
                value = text,
                onValueChange = { text = it.replace('\n', ' ').take(MessageMax) },
                singleLine = true,
                textStyle = TextStyle(color = TextMain, fontSize = 15.sp),
                cursorBrush = androidx.compose.ui.graphics.SolidColor(Red),
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Send),
                keyboardActions = androidx.compose.foundation.text.KeyboardActions(onSend = { send() }),
                modifier = Modifier.weight(1f).heightIn(min = 44.dp).clip(Cut).background(Color(0x1AFFFFFF))
                    .padding(horizontal = 12.dp, vertical = 12.dp).focusRequester(focus)
                    .semantics { contentDescription = "Message, up to $MessageMax characters" },
            )
            SmallAction("SEND", primary = true, Modifier.heightIn(min = 44.dp).alpha(if (text.isBlank()) 0.5f else 1f)) { send() }
        }
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
            if (!locked) Chip("KEEP", keep, "Keep it on screen") { keep = !keep }
            Chip("SOUND", sound, "Play a sound") { sound = !sound }
            Box(Modifier.weight(1f))
            Text("${text.length} / $MessageMax", color = Muted, fontSize = 12.sp)
        }
    }
}

@Composable
private fun Chip(text: String, on: Boolean, label: String, onClick: () -> Unit) {
    Box(
        Modifier.heightIn(min = 34.dp).clip(Cut).background(if (on) Red else Color(0x1AFFFFFF))
            .selectable(on, role = Role.Checkbox, onClick = onClick).padding(horizontal = 12.dp)
            .semantics { contentDescription = "$label, ${if (on) "on" else "off"}" },
        contentAlignment = Alignment.Center,
    ) {
        Text(if (on) "✓ $text" else text, fontFamily = Chakra, fontWeight = FontWeight.SemiBold, fontSize = 12.sp,
            letterSpacing = 1.sp, color = if (on) Color.White else Soft)
    }
}

private const val Sentinel = "​​​​"

/** The key row and the hidden field that brings up the phone's keyboard and turns typing into input. */
@Composable
private fun ControlKeys(editing: Boolean, typingInto: String?, onInput: (JSONObject) -> Unit, compact: Boolean = false) {
    var more by remember { mutableStateOf(false) }
    var mods by remember { mutableStateOf(setOf<String>()) }
    var field by remember { mutableStateOf(TextFieldValue(Sentinel, TextRange(Sentinel.length))) }
    var keyboardOpen by remember { mutableStateOf(false) }
    val focus = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    val focusManager = LocalFocusManager.current

    fun key(name: String) {
        onInput(JSONObject().put("t", "key").put("k", name).put("mods", JSONArray(mods.toList())))
        mods = emptySet()
    }

    val clipboard = androidx.compose.ui.platform.LocalClipboardManager.current
    fun sendCopied() {
        val text = clipboard.getText()?.text.orEmpty()
        if (text.isEmpty()) return
        onInput(JSONObject().put("t", "clip").put("s", text.take(10_000)).put("paste", true))
    }
    fun getCopied() = onInput(JSONObject().put("t", "getclip"))

    fun openKeyboard(open: Boolean) {
        keyboardOpen = open
        if (open) { runCatching { focus.requestFocus() }; keyboard?.show() }
        else { keyboard?.hide(); focusManager.clearFocus() }
    }

    // The laptop says a text field has focus: bring the keyboard up (and down again when it hasn't).
    LaunchedEffect(editing) { openKeyboard(editing) }

    if (editing) {
        Row(Modifier.fillMaxWidth().clip(Cut).background(Red.copy(alpha = 0.12f)).padding(horizontal = 12.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(8.dp).rotate(45f).background(Red))
            Text(if (typingInto != null) "Typing into $typingInto" else "Typing into a text field",
                Modifier.padding(start = 10.dp), fontSize = 13.sp, color = Soft, maxLines = 1)
        }
    }

    if (compact) {
        // Landscape: the main keys, and ⋯ for the rest.
        if (more) Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
            KeyButton("TAB", dark = true) { key("tab") }
            KeyButton("←", label = "Left", dark = true) { key("left") }
            KeyButton("↑", label = "Up", dark = true) { key("up") }
            KeyButton("↓", label = "Down", dark = true) { key("down") }
            KeyButton("→", label = "Right", dark = true) { key("right") }
            KeyButton("DEL", dark = true) { key("delete") }
            KeyButton("SEND COPIED", label = "Paste this phone's copied text on the laptop", dark = true) { sendCopied() }
            KeyButton("GET COPIED", label = "Copy the laptop's copied text to this phone", dark = true) { getCopied() }
        }
        Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
            KeyButton("⌨", active = keyboardOpen, label = "Keyboard", dark = true) { openKeyboard(!keyboardOpen) }
            KeyButton("ESC", dark = true) { key("esc") }
            listOf("ctrl" to "CTRL", "alt" to "ALT", "win" to "WIN").forEach { (name, text) ->
                KeyButton(text, active = name in mods, label = "$text, held for the next key", dark = true) {
                    mods = if (name in mods) mods - name else mods + name
                }
            }
            KeyButton("⋯", active = more, label = "More keys", dark = true) { more = !more }
        }
    } else Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
        KeyButton("⌨", active = keyboardOpen, label = "Keyboard") { openKeyboard(!keyboardOpen) }
        KeyButton("ESC") { key("esc") }
        KeyButton("TAB") { key("tab") }
        listOf("ctrl" to "CTRL", "alt" to "ALT", "win" to "WIN").forEach { (name, text) ->
            KeyButton(text, active = name in mods, label = "$text, held for the next key") {
                mods = if (name in mods) mods - name else mods + name
            }
        }
        KeyButton("←", label = "Left") { key("left") }
        KeyButton("↑", label = "Up") { key("up") }
        KeyButton("↓", label = "Down") { key("down") }
        KeyButton("→", label = "Right") { key("right") }
        KeyButton("DEL") { key("delete") }
        KeyButton("SEND COPIED", label = "Paste this phone's copied text on the laptop") { sendCopied() }
        KeyButton("GET COPIED", label = "Copy the laptop's copied text to this phone") { getCopied() }
    }

    // Invisible field: what the keyboard types into it is sent to the laptop as it changes.
    BasicTextField(
        value = field,
        onValueChange = { next ->
            val before = field.text
            val after = next.text
            var same = 0
            while (same < before.length && same < after.length && before[same] == after[same]) same++
            repeat(before.length - same) { key("backspace") }
            val added = after.substring(same)
            if (added.isNotEmpty()) {
                if (mods.isNotEmpty() && added.length == 1 && added[0].isLetterOrDigit()) key(added.lowercase())
                else onInput(JSONObject().put("t", "text").put("s", added))
            }
            field = if (next.composition == null && (after.length > 64 || !after.startsWith(Sentinel)))
                TextFieldValue(Sentinel, TextRange(Sentinel.length)) else next
        },
        textStyle = TextStyle(color = Color.Transparent, fontSize = 1.sp),
        keyboardOptions = KeyboardOptions(
            capitalization = KeyboardCapitalization.None, autoCorrectEnabled = false,
            keyboardType = KeyboardType.Text, imeAction = ImeAction.None,
        ),
        modifier = Modifier.size(1.dp).alpha(0f).focusRequester(focus).semantics { contentDescription = "Typing for the laptop" },
    )
}

@Composable
private fun KeyButton(text: String, active: Boolean = false, label: String = text, dark: Boolean = false, onClick: () -> Unit) {
    Box(
        Modifier.heightIn(min = 44.dp).clip(Cut).background(if (active) Red else if (dark) Color(0xB308080A) else Raised)
            .selectable(active, role = Role.Button, onClick = onClick).padding(horizontal = 12.dp)
            .semantics { contentDescription = label },
        contentAlignment = Alignment.Center,
    ) {
        Text(text, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp, letterSpacing = 1.sp, color = Color.White)
    }
}

@Composable
private fun ControlButton(starting: Boolean, onClick: () -> Unit) {
    Box(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(Cut).background(Red.copy(alpha = 0.12f))
            .border(1.dp, Red.copy(alpha = 0.6f), Cut)
            .selectable(false, enabled = !starting, role = Role.Button, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(if (starting) "ASKING THE LAPTOP…" else "CONTROL THE LAPTOP", fontFamily = Chakra, fontWeight = FontWeight.Bold,
            fontSize = 15.sp, letterSpacing = 1.5.sp, color = TextMain)
    }
}

@Composable
private fun SmallAction(text: String, primary: Boolean, modifier: Modifier = Modifier, active: Boolean = false, onClick: () -> Unit) {
    Box(
        modifier.heightIn(min = 40.dp).clip(Cut).background(if (primary) Red else if (active) Color(0xFF5A1018) else Color(0xCC1E1E24))
            .selectable(false, role = Role.Button, onClick = onClick).padding(horizontal = 14.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 12.sp, letterSpacing = 1.sp, color = Color.White)
    }
}

@Composable
private fun ViewTab(label: String, selected: Boolean, modifier: Modifier, onClick: () -> Unit) {
    Box(
        modifier.height(44.dp).background(if (selected) Red else Color.Transparent)
            .selectable(selected, role = Role.Tab, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 14.sp, letterSpacing = 2.sp,
            color = if (selected) Color.White else Muted)
    }
}

@Composable
private fun LevelMeter(level: Float) {
    Row(horizontalArrangement = Arrangement.spacedBy(3.dp), verticalAlignment = Alignment.Bottom, modifier = Modifier.height(22.dp)) {
        repeat(6) { i ->
            val lit = level * 6 > i
            Box(Modifier.width(4.dp).height((8 + i * 3).dp).background(if (lit) Red else Raised))
        }
    }
}

@Composable
private fun CallButton(label: String, active: Boolean, onClick: () -> Unit, modifier: Modifier) {
    Button(
        onClick = onClick,
        modifier = modifier.height(64.dp),
        shape = Cut,
        colors = ButtonDefaults.buttonColors(containerColor = if (active) Red else Raised, contentColor = Color.White),
    ) { Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 14.sp, letterSpacing = 1.sp, maxLines = 1) }
}
