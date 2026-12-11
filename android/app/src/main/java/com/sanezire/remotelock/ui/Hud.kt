package com.sanezire.remotelock.ui

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.shape.CutCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.shape.GenericShape

val Cut = CutCornerShape(topStart = 14.dp, bottomEnd = 14.dp)

val Hexagon: Shape = GenericShape { size, _ ->
    moveTo(size.width / 2, 0f)
    lineTo(size.width, size.height * 0.25f)
    lineTo(size.width, size.height * 0.75f)
    lineTo(size.width / 2, size.height)
    lineTo(0f, size.height * 0.75f)
    lineTo(0f, size.height * 0.25f)
    close()
}

/** Faint 32 dp grid behind every screen. */
fun Modifier.hudGrid(): Modifier = drawBehind {
    drawRect(Void)
    val step = 32.dp.toPx()
    val line = Color(0x09FFFFFF)
    var x = 0f
    while (x < size.width) { drawLine(line, Offset(x, 0f), Offset(x, size.height)); x += step }
    var y = 0f
    while (y < size.height) { drawLine(line, Offset(0f, y), Offset(size.width, y)); y += step }
}

@Composable
fun HazardStripe(color: Color, modifier: Modifier = Modifier) {
    Canvas(modifier.fillMaxWidth().height(5.dp)) {
        clipRect {
            val w = 14.dp.toPx()
            var x = -size.height
            while (x < size.width) {
                val p = Path().apply {
                    moveTo(x, size.height); lineTo(x + size.height, 0f); lineTo(x + size.height + w / 2, 0f); lineTo(x + w / 2, size.height); close()
                }
                drawPath(p, color)
                x += w
            }
        }
    }
}

@Composable
fun HudButton(label: String, enabled: Boolean, primary: Boolean, onClick: () -> Unit) {
    Button(
        onClick = onClick,
        enabled = enabled,
        modifier = Modifier.fillMaxWidth().height(60.dp),
        shape = Cut,
        colors = ButtonDefaults.buttonColors(
            containerColor = if (primary) Red else Raised,
            contentColor = if (primary) Color.White else TextMain,
            disabledContainerColor = Raised.copy(alpha = 0.06f),
            disabledContentColor = Muted,
        ),
    ) { Text(label, fontFamily = Chakra, fontWeight = FontWeight.Bold, fontSize = 18.sp, letterSpacing = 2.sp) }
}

/** Padlock drawn with strokes; [open] lifts the shackle. */
fun DrawScope.padlock(color: Color, open: Boolean) {
    val s = size.minDimension
    val stroke = s * 0.09f
    val bodyTop = s * 0.46f
    drawRect(color, Offset(s * 0.18f, bodyTop), Size(s * 0.64f, s * 0.42f), style = Stroke(stroke))
    val shackle = Path().apply {
        moveTo(s * 0.32f, bodyTop)
        lineTo(s * 0.32f, s * 0.3f)
        cubicTo(s * 0.32f, s * 0.08f, s * 0.68f, s * 0.08f, s * 0.68f, s * 0.3f)
        if (!open) lineTo(s * 0.68f, bodyTop)
    }
    drawPath(shackle, color, style = Stroke(stroke, cap = StrokeCap.Square))
}

/** Radar with a rotating sweep. Blips are placed by the caller. */
@Composable
fun Radar(modifier: Modifier = Modifier, content: @Composable () -> Unit = {}) {
    val sweep by rememberInfiniteTransition(label = "radar").animateFloat(
        0f, 360f, infiniteRepeatable(tween(2800, easing = LinearEasing), RepeatMode.Restart), label = "sweep",
    )
    Box(modifier) {
        Canvas(Modifier.matchParentSize()) {
            val c = center
            val r = size.minDimension / 2
            listOf(1f, 0.68f, 0.36f).forEach { f ->
                drawCircle(if (f < 0.4f) Red.copy(alpha = 0.5f) else Color(0x1FFFFFFF), r * f, c, style = Stroke(1.dp.toPx()))
            }
            rotate(sweep, c) {
                drawLine(Red.copy(alpha = 0.85f), c, Offset(c.x + r, c.y), strokeWidth = 2.dp.toPx())
            }
            rotate(45f, c) { drawRect(TextMain, Offset(c.x - 5.dp.toPx(), c.y - 5.dp.toPx()), Size(10.dp.toPx(), 10.dp.toPx())) }
        }
        content()
    }
}

