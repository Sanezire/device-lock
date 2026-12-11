package com.sanezire.remotelock.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

val Ink = Color(0xFF101A2B)
val Paper = Color(0xFFF4F6F8)
val Slate = Color(0xFF5B6678)
val Brass = Color(0xFFE0A526)
val Green = Color(0xFF2F8F6B)

private val Light = lightColorScheme(
    primary = Ink, onPrimary = Color.White, background = Paper, onBackground = Ink,
    surface = Color.White, onSurface = Ink, onSurfaceVariant = Slate,
)
private val Dark = darkColorScheme(
    primary = Brass, onPrimary = Ink, background = Ink, onBackground = Paper,
    surface = Color(0xFF1B2740), onSurface = Paper, onSurfaceVariant = Color(0xFFB8C2D1),
)

@Composable
fun RemoteLockTheme(content: @Composable () -> Unit) =
    MaterialTheme(colorScheme = if (isSystemInDarkTheme()) Dark else Light, content = content)
