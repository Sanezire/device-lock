package com.sanezire.remotelock.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.ui.semantics.Role
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.sanezire.remotelock.CallController
import com.sanezire.remotelock.UiState
import kotlinx.coroutines.delay
import org.webrtc.RendererCommon
import org.webrtc.SurfaceViewRenderer

/** Watching and talking to whoever is at the laptop. */
@Composable
fun CallScreen(
    state: UiState, controller: CallController?, onEnd: () -> Unit, onMute: () -> Unit, onSpeaker: () -> Unit,
    onView: (screen: Boolean) -> Unit,
) {
    val call = state.call ?: return
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(call.connected) { while (true) { now = System.currentTimeMillis(); delay(500) } }
    val seconds = if (call.connected) ((now - call.startedAt) / 1000).coerceAtLeast(0) else 0

    Box(Modifier.fillMaxSize().hudGrid()) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 20.dp, vertical = 16.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                TextButton(onClick = onEnd) { Text("‹", fontSize = 22.sp, color = TextMain, fontFamily = Chakra) }
                Text(state.laptop?.name?.uppercase() ?: "", Modifier.weight(1f), fontFamily = Chakra, fontWeight = FontWeight.Bold,
                    fontSize = 13.sp, letterSpacing = 1.5.sp, color = TextMain, maxLines = 1)
                Box(Modifier.size(8.dp).clip(CircleShape).background(if (call.connected) Red else Muted))
                Text(if (call.connected) "LIVE %02d:%02d".format(seconds / 60, seconds % 60) else "CONNECTING",
                    fontFamily = Chakra, fontSize = 13.sp, letterSpacing = 1.5.sp, color = TextMain)
            }

            Row(Modifier.fillMaxWidth().clip(Cut).background(Raised).padding(4.dp), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                ViewTab("CAMERA", selected = !call.screen, Modifier.weight(1f)) { onView(false) }
                ViewTab("SCREEN", selected = call.screen, Modifier.weight(1f)) { onView(true) }
            }

            Box(Modifier.fillMaxWidth().weight(1f).background(Color(0xFF15161A)), contentAlignment = Alignment.Center) {
                if (controller != null) {
                    AndroidView(
                        factory = { context ->
                            SurfaceViewRenderer(context).apply {
                                init(controller.egl.eglBaseContext, null)
                                setScalingType(RendererCommon.ScalingType.SCALE_ASPECT_FIT)
                                controller.setRenderer(this)
                            }
                        },
                        onRelease = { renderer ->
                            controller.setRenderer(null)
                            renderer.release()
                        },
                        modifier = Modifier.fillMaxSize(),
                    )
                }
                if (!call.connected) {
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        CircularProgressIndicator(color = Red, strokeWidth = 2.dp, modifier = Modifier.size(28.dp))
                        Text(if (call.screen) "STARTING THE SCREEN VIEW" else "STARTING THE LAPTOP CAMERA", Modifier.padding(top = 12.dp), fontFamily = Chakra,
                            fontSize = 12.sp, letterSpacing = 2.sp, color = Muted)
                    }
                }
            }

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

            state.message?.let { Text(it, color = RedText, fontSize = 14.sp) }

            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                CallButton(if (call.muted) "UNMUTE" else "MUTE ME", active = call.muted, onMute, Modifier.weight(1f))
                CallButton(if (call.speaker) "SPEAKER" else "EARPIECE", active = false, onSpeaker, Modifier.weight(1f))
                CallButton("END", active = true, onEnd, Modifier.weight(1f))
            }
        }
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

