package com.deskscreen.companion.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable

private val DarkColors = darkColorScheme(
    primary = androidx.compose.ui.graphics.Color(0xFF8AB4F8),
    onPrimary = androidx.compose.ui.graphics.Color(0xFF0B0F14),
    primaryContainer = androidx.compose.ui.graphics.Color(0xFF20344D),
    onPrimaryContainer = androidx.compose.ui.graphics.Color(0xFFD7E3FF),
    secondary = androidx.compose.ui.graphics.Color(0xFF9FB3C8),
    onSecondary = androidx.compose.ui.graphics.Color(0xFF0B0F14),
    background = androidx.compose.ui.graphics.Color(0xFF0B0F14),
    onBackground = androidx.compose.ui.graphics.Color(0xFFE6EDF5),
    surface = androidx.compose.ui.graphics.Color(0xFF131A22),
    onSurface = androidx.compose.ui.graphics.Color(0xFFE6EDF5),
    surfaceVariant = androidx.compose.ui.graphics.Color(0xFF1A2430),
    onSurfaceVariant = androidx.compose.ui.graphics.Color(0xFF9FB3C8),
    outline = androidx.compose.ui.graphics.Color(0xFF2A3848),
    error = androidx.compose.ui.graphics.Color(0xFFEB6B6B),
    onError = androidx.compose.ui.graphics.Color(0xFF0B0F14),
)

@Composable
fun DeskscreenTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = DarkColors,
        content = content,
    )
}
