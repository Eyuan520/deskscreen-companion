package com.deskscreen.companion.ui.music

import android.graphics.Bitmap
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.dp
import androidx.palette.graphics.Palette
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private const val TWO_PI = (PI * 2).toFloat()

/** 播放页封面光影背景，供音乐、时钟与连接页共用；光团流动在所有页面保持一致。 */
@Composable
internal fun CoverFlowBackdrop(
    cover: Bitmap?,
    baseColor: Color,
    accentColor: Color,
    modifier: Modifier = Modifier,
) {
    val transition = rememberInfiniteTransition(label = "coverFlow")
    val driftX by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 26_000, easing = LinearEasing),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "coverDriftX",
    )
    val driftY by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 31_000, easing = LinearEasing),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "coverDriftY",
    )
    val breathe by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 34_000, easing = LinearEasing),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "coverBreathe",
    )
    val glow by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 19_000, easing = LinearEasing),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "coverGlow",
    )
    // 流动光团：沿椭圆轨道缓慢掠过，营造画面的持续流动感。
    val flow by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 60_000, easing = LinearEasing),
            repeatMode = RepeatMode.Restart,
        ),
        label = "coverFlowOrbit",
    )

    Box(
        modifier = modifier
            .fillMaxSize()
            .background(Color(0xFF05070A)),
    ) {
        if (cover != null) {
            Crossfade(targetState = cover, label = "coverFlowCover") { bitmap ->
                Image(
                    bitmap = bitmap.asImageBitmap(),
                    contentDescription = null,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer {
                            val scale = 1.36f + breathe * 0.18f
                            scaleX = scale
                            scaleY = scale
                            translationX = (driftX - 0.5f) * size.width * 0.18f
                            translationY = (driftY - 0.5f) * size.height * 0.15f
                            rotationZ = (driftX - 0.5f) * 3.4f
                            alpha = 0.64f
                        }
                        .blur(88.dp),
                )
            }
        } else {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.linearGradient(
                            listOf(baseColor, blendColors(baseColor, Color(0xFF05070A), 0.55f), Color(0xFF05070A)),
                        ),
                    ),
            )
        }

        Box(
            modifier = Modifier
                .fillMaxSize()
                .drawBehind {
                    drawRect(
                        brush = Brush.radialGradient(
                            colors = listOf(accentColor.copy(alpha = 0.26f), Color.Transparent),
                            center = Offset(
                                x = size.width * (0.18f + glow * 0.55f),
                                y = size.height * (0.16f + glow * 0.32f),
                            ),
                            radius = size.height * 0.82f,
                        ),
                    )
                    drawRect(
                        brush = Brush.radialGradient(
                            colors = listOf(baseColor.copy(alpha = 0.5f), Color.Transparent),
                            center = Offset(
                                x = size.width * (0.86f - glow * 0.26f),
                                y = size.height * 0.82f,
                            ),
                            radius = size.height * 0.7f,
                        ),
                    )
                },
        )

        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(
                    Brush.verticalGradient(
                        listOf(
                            Color.Black.copy(alpha = 0.58f),
                            Color.Black.copy(alpha = 0.28f),
                            Color.Black.copy(alpha = 0.74f),
                        ),
                    ),
                ),
        )

        // 流动光团置于暗化层之上，避免被压暗后几乎不可见。
        Box(
            modifier = Modifier
                .fillMaxSize()
                .drawBehind {
                    val radii = listOf(
                        Triple(0.44f, 0.28f, 0.66f),
                        Triple(0.32f, 0.42f, 0.52f),
                        Triple(0.38f, 0.24f, 0.60f),
                    )
                    radii.forEachIndexed { index, (rx, ry, sizeRatio) ->
                        // 相位 = (flow + 偏移) × 2π，倍频取整数：
                        // flow 从 1 跳回 0 时角度正好少走整数圈，画面可无缝衔接，不会抽动。
                        val phase = (flow + index / 3f) * TWO_PI
                        val cx = size.width * (0.5f + rx * cos(phase * (index + 1)))
                        val cy = size.height * (0.5f + ry * sin(phase * (index + 2)))
                        val radius = size.height * sizeRatio
                        drawCircle(
                            brush = Brush.radialGradient(
                                colors = listOf(
                                    accentColor.copy(alpha = 0.20f),
                                    accentColor.copy(alpha = 0.07f),
                                    Color.Transparent,
                                ),
                                center = Offset(cx, cy),
                                radius = radius,
                            ),
                            radius = radius,
                            center = Offset(cx, cy),
                        )
                    }
                },
        )
    }
}

@Composable
internal fun rememberCoverPalette(cover: Bitmap?): CoverPalette {
    val palette by produceState(initialValue = CoverPalette.Default, key1 = cover) {
        value = if (cover == null) {
            CoverPalette.Default
        } else {
            withContext(Dispatchers.Default) { extractCoverPalette(cover) }
        }
    }
    return palette
}

private fun extractCoverPalette(bitmap: Bitmap): CoverPalette {
    val palette = Palette.from(bitmap)
        .maximumColorCount(24)
        .generate()
    val accentSwatch = palette.lightVibrantSwatch
        ?: palette.vibrantSwatch
        ?: palette.lightMutedSwatch
        ?: palette.mutedSwatch
    val darkSwatch = palette.darkMutedSwatch
        ?: palette.darkVibrantSwatch
        ?: palette.dominantSwatch
    val accent = accentSwatch?.let { blendColors(Color(it.rgb), Color.White, 0.14f) }
        ?: CoverPalette.Default.accent
    val base = darkSwatch?.let { Color(it.rgb) } ?: Color(0xFF171C25)
    return CoverPalette(
        background = blendColors(base, Color(0xFF06080C), 0.7f),
        accent = accent,
    )
}

internal data class CoverPalette(
    val background: Color,
    val accent: Color,
) {
    companion object {
        val Default = CoverPalette(
            background = Color(0xFF0B0F14),
            accent = Color(0xFF8AB4F8),
        )
    }
}

internal fun blendColors(start: Color, end: Color, fraction: Float): Color = Color(
    red = start.red + (end.red - start.red) * fraction,
    green = start.green + (end.green - start.green) * fraction,
    blue = start.blue + (end.blue - start.blue) * fraction,
    alpha = start.alpha + (end.alpha - start.alpha) * fraction,
)
