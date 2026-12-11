package com.sanezire.remotelock.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import com.sanezire.remotelock.R

val Void = Color(0xFF060607)
val Panel = Color(0xFF0C0C0E)
val Raised = Color(0x1AFFFFFF)
val Line = Color(0x1FFFFFFF)
val TextMain = Color(0xFFF5F5F7)
val Soft = Color(0xFFC7C7CE)
val Muted = Color(0xFF9A9AA3)
val Red = Color(0xFFE8102A)
val RedText = Color(0xFFFF6B7C)

val Chakra = FontFamily(
    Font(R.font.chakra_petch_medium, FontWeight.Medium),
    Font(R.font.chakra_petch_semibold, FontWeight.SemiBold),
    Font(R.font.chakra_petch_bold, FontWeight.Bold),
)

private val Scheme = darkColorScheme(
    primary = Red, onPrimary = Color.White, background = Void, onBackground = TextMain,
    surface = Panel, onSurface = TextMain, onSurfaceVariant = Muted, error = RedText,
    surfaceContainerHigh = Panel,
)

private val Type = Typography().run {
    copy(
        bodyLarge = bodyLarge.copy(color = TextMain),
        bodyMedium = bodyMedium.copy(color = TextMain),
        titleLarge = TextStyle(fontFamily = Chakra, fontWeight = FontWeight.Bold),
        labelLarge = TextStyle(fontFamily = Chakra, fontWeight = FontWeight.Bold),
    )
}

/** Always dark: the black and red game look doesn't follow the system theme. */
@Composable
fun RemoteLockTheme(content: @Composable () -> Unit) =
    MaterialTheme(colorScheme = Scheme, typography = Type, content = content)
