package com.deskscreen.companion.ui.clock

import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color

/** 时钟页默认背景：纯黑叠加蓝紫径向光晕。 */
internal fun Modifier.clockBackdrop(): Modifier = drawBehind {
    drawRect(Color.Black)
    drawRect(
        Brush.radialGradient(
            colors = listOf(Color(0x3D244C8A), Color.Transparent),
            center = Offset(size.width * 0.24f, size.height * 0.16f),
            radius = size.height * 0.92f,
        ),
    )
    drawRect(
        Brush.radialGradient(
            colors = listOf(Color(0x2E2C1C52), Color.Transparent),
            center = Offset(size.width * 0.82f, size.height * 0.88f),
            radius = size.height * 0.84f,
        ),
    )
}
