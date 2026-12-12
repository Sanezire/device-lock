package com.sanezire.remotelock.ui

import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.content.pm.ActivityInfo
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import kotlin.math.roundToInt

/** How the laptop's picture is zoomed and moved on the phone. Only the phone's view changes, never the laptop. */
@Stable
class ZoomState {
    var scale by mutableFloatStateOf(1f)
        private set
    var offset by mutableStateOf(Offset.Zero)
        private set
    /** The picture area's size, and the laptop screen's shape. */
    var box by mutableStateOf(Size.Zero)
    var aspect by mutableFloatStateOf(16f / 9f)

    /** Where the video sits inside the box before zooming (fitted and centred). */
    fun videoRect(): Pair<Offset, Size> {
        if (box.width <= 0f || box.height <= 0f) return Offset.Zero to Size.Zero
        val fitWidth = minOf(box.width, box.height * aspect)
        val size = Size(fitWidth, fitWidth / aspect)
        return Offset((box.width - size.width) / 2, (box.height - size.height) / 2) to size
    }

    private fun clamp(o: Offset): Offset {
        val (_, size) = videoRect()
        val maxX = (scale - 1f) * size.width / 2
        val maxY = (scale - 1f) * size.height / 2
        return Offset(o.x.coerceIn(-maxX, maxX), o.y.coerceIn(-maxY, maxY))
    }

    /** Picks a zoom level, keeping the middle of the view in place. */
    fun zoomTo(level: Float) {
        val target = level.coerceIn(1f, 4f)
        offset = offset * (target / scale)
        scale = target
        offset = clamp(offset)
    }

    fun zoomBy(factor: Float, pan: Offset) {
        scale = (scale * factor).coerceIn(1f, 4f)
        offset = clamp(offset + pan)
    }

    fun pan(by: Offset) { offset = clamp(offset + by) }

    fun reset() { scale = 1f; offset = Offset.Zero }

    /** A touch in the box to a fraction of the laptop's screen, or null outside the picture. */
    fun toScreen(touch: Offset): Pair<Double, Double>? {
        val (origin, size) = videoRect()
        if (size.width <= 0f) return null
        val centre = Offset(box.width / 2, box.height / 2)
        val p = centre + (touch - centre - offset) / scale
        val x = ((p.x - origin.x) / size.width).toDouble()
        val y = ((p.y - origin.y) / size.height).toDouble()
        return if (x in 0.0..1.0 && y in 0.0..1.0) x to y else null
    }

    /** The part of the laptop screen in view, as fractions of it. */
    fun viewport(): Rect {
        val (origin, size) = videoRect()
        if (size.width <= 0f) return Rect(0f, 0f, 1f, 1f)
        val centre = Offset(box.width / 2, box.height / 2)
        fun frac(q: Offset): Offset {
            val p = centre + (q - centre - offset) / scale
            return Offset(((p.x - origin.x) / size.width).coerceIn(0f, 1f), ((p.y - origin.y) / size.height).coerceIn(0f, 1f))
        }
        val tl = frac(Offset.Zero)
        val br = frac(Offset(box.width, box.height))
        return Rect(tl.x, tl.y, br.x, br.y)
    }

    /** Centres the view on a point of the laptop screen (fractions). */
    fun centreOn(fx: Float, fy: Float) {
        val (origin, size) = videoRect()
        val centre = Offset(box.width / 2, box.height / 2)
        val p = Offset(origin.x + fx * size.width, origin.y + fy * size.height)
        offset = clamp((centre - p) * scale)
    }
}

/** 1× 2× 3× 4× in place of pinching. */
@Composable
fun ZoomBar(zoom: ZoomState, modifier: Modifier = Modifier, compact: Boolean = false) {
    Row(modifier.clip(Cut).background(if (compact) Color(0xB308080A) else Raised).padding(4.dp), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        listOf(1f, 2f, 3f, 4f).forEach { level ->
            val active = (zoom.scale - level) in -0.25f..0.25f
            Box(
                Modifier.then(if (compact) Modifier.width(42.dp) else Modifier.weight(1f)).height(if (compact) 32.dp else 36.dp)
                    .background(if (active) Red else Color.Transparent)
                    .selectable(active, role = Role.Tab) { zoom.zoomTo(level) }
                    .semantics { contentDescription = "Zoom ${level.toInt()} times" },
                contentAlignment = Alignment.Center,
            ) {
                Text("${level.toInt()}×", fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 13.sp,
                    color = if (active) Color.White else Muted)
            }
        }
    }
}

/** Push to move around the zoomed picture; the further you push, the faster it moves. Never clicks the laptop. */
@Composable
fun Joystick(zoom: ZoomState, modifier: Modifier = Modifier) {
    var knob by remember { mutableStateOf(Offset.Zero) }
    val radius = with(LocalDensity.current) { 34.dp.toPx() }
    val speed = with(LocalDensity.current) { 520.dp.toPx() } // per second at full push
    LaunchedEffect(Unit) {
        var last = 0L
        while (true) {
            withFrameNanos { now ->
                if (last != 0L && knob != Offset.Zero) {
                    val seconds = (now - last) / 1_000_000_000f
                    // Pushing right shows what's to the right, so the picture moves left.
                    zoom.pan(-(knob / radius) * speed * seconds)
                }
                last = now
            }
        }
    }
    Box(
        modifier.size(112.dp).clip(CircleShape).background(Color(0x8C08080A)).border(2.dp, Color(0x40FFFFFF), CircleShape)
            .pointerInput(Unit) {
                awaitEachGesture {
                    val down = awaitFirstDown()
                    down.consume()
                    val centre = Offset(size.width / 2f, size.height / 2f)
                    fun place(p: Offset) {
                        val d = p - centre
                        val length = d.getDistance()
                        knob = if (length > radius) d * (radius / length) else d
                    }
                    place(down.position)
                    while (true) {
                        val event = awaitPointerEvent()
                        val change = event.changes.firstOrNull { it.id == down.id } ?: break
                        event.changes.forEach { it.consume() }
                        if (!change.pressed) break
                        place(change.position)
                    }
                    knob = Offset.Zero
                }
            }
            .semantics { contentDescription = "Joystick: move around the zoomed screen" },
        contentAlignment = Alignment.Center,
    ) {
        Box(Modifier.offset { IntOffset(knob.x.roundToInt(), knob.y.roundToInt()) }.size(46.dp).clip(CircleShape).background(Red))
    }
}

/** Which part of the laptop screen is in view. Tap it to jump there. */
@Composable
fun MiniMap(zoom: ZoomState, modifier: Modifier = Modifier) {
    val view = zoom.viewport()
    Box(
        modifier.width(84.dp).aspectRatio(zoom.aspect).background(Color(0x9908080A)).border(1.dp, Color(0x40FFFFFF))
            .pointerInput(Unit) {
                awaitEachGesture {
                    val down = awaitFirstDown()
                    down.consume()
                    zoom.centreOn(down.position.x / size.width, down.position.y / size.height)
                    while (true) {
                        val event = awaitPointerEvent()
                        event.changes.forEach { it.consume() }
                        if (event.changes.none { it.pressed }) break
                    }
                }
            }
            .semantics { contentDescription = "Map of the laptop screen; tap to move the view" },
    ) {
        Canvas(Modifier.matchParentSize()) {
            drawRect(Red, topLeft = Offset(view.left * size.width, view.top * size.height),
                size = Size(view.width * size.width, view.height * size.height), style = Stroke(2.dp.toPx()))
        }
    }
}

/** Landscape with the system bars hidden while true; back to normal when false or left. */
@Composable
fun FullscreenEffect(on: Boolean) {
    val activity = LocalContext.current.findActivity() ?: return
    DisposableEffect(on) {
        val controller = WindowCompat.getInsetsController(activity.window, activity.window.decorView)
        if (on) {
            activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
            controller.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            controller.hide(WindowInsetsCompat.Type.systemBars())
        }
        onDispose {
            if (on) {
                activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
                controller.show(WindowInsetsCompat.Type.systemBars())
            }
        }
    }
}

private tailrec fun Context.findActivity(): Activity? = when (this) {
    is Activity -> this
    is ContextWrapper -> baseContext.findActivity()
    else -> null
}
