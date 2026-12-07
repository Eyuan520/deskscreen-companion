package com.deskscreen.companion.ui

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.Icon
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathBuilder
import androidx.compose.ui.graphics.vector.path
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.deskscreen.companion.ui.components.liquidGlass
import kotlin.math.PI
import kotlin.math.sin

enum class StageFunction {
    SETTINGS,
    POMODORO,
    COUNTDOWN,
    STOPWATCH,
    MIRROR,
    MORE,
}

/**
 * 主舞台通用顶栏：左上切换页，右上功能键。
 * 功能键点击后以流体胶囊形态展开设置与快捷工具入口，“更多”进入详细功能页。
 */
@Composable
fun StageChrome(
    switchIcon: ImageVector,
    switchDescription: String,
    onSwitch: () -> Unit,
    onOpenFunction: (StageFunction) -> Unit,
    modifier: Modifier = Modifier,
    showSwitch: Boolean = true,
    toolsActive: Boolean = false,
    active: Boolean = true,
) {
    var expanded by rememberSaveable { mutableStateOf(false) }

    LaunchedEffect(active) {
        if (!active) {
            expanded = false
        }
    }

    BackHandler(enabled = expanded) { expanded = false }

    Box(modifier = modifier.fillMaxSize()) {
        if (showSwitch) {
            Row(
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .safeDrawingPadding()
                    .padding(start = 18.dp, top = 12.dp),
            ) {
                StageCircleButton(
                    icon = switchIcon,
                    description = switchDescription,
                    onClick = onSwitch,
                )
            }
        }

        if (expanded) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null,
                    ) { expanded = false }
                    .semantics { contentDescription = "关闭功能菜单" },
            )
        }

        FunctionCapsule(
            expanded = expanded,
            toolsActive = toolsActive,
            onExpand = { expanded = true },
            onFunction = { function ->
                expanded = false
                onOpenFunction(function)
            },
            modifier = Modifier
                .align(Alignment.TopEnd)
                .safeDrawingPadding()
                .padding(end = 18.dp, top = 12.dp),
        )
    }
}

@Composable
private fun FunctionCapsule(
    expanded: Boolean,
    toolsActive: Boolean,
    onExpand: () -> Unit,
    onFunction: (StageFunction) -> Unit,
    modifier: Modifier = Modifier,
) {
    val capsuleHeight by animateDpAsState(
        targetValue = if (expanded) 310.dp else 44.dp,
        animationSpec = spring(
            dampingRatio = 0.52f,
            stiffness = Spring.StiffnessMediumLow,
        ),
        label = "capsuleHeight",
    )
    val capsuleWidth by animateDpAsState(
        targetValue = if (expanded) 60.dp else 44.dp,
        animationSpec = spring(
            dampingRatio = 0.55f,
            stiffness = Spring.StiffnessMediumLow,
        ),
        label = "capsuleWidth",
    )
    val fluid by animateFloatAsState(
        targetValue = if (expanded) 1f else 0f,
        animationSpec = tween(durationMillis = 320, easing = FastOutSlowInEasing),
        label = "capsuleFluid",
    )
    val buttonAlpha by animateFloatAsState(
        targetValue = if (expanded) 0f else 1f,
        animationSpec = tween(durationMillis = if (expanded) 100 else 200),
        label = "capsuleButtonAlpha",
    )

    val entries = listOf(
        CapsuleEntry(Icons.Filled.Settings, "设置") { onFunction(StageFunction.SETTINGS) },
        CapsuleEntry(StagePomodoroIcon, "番茄钟") { onFunction(StageFunction.POMODORO) },
        CapsuleEntry(StageCountdownIcon, "倒计时") { onFunction(StageFunction.COUNTDOWN) },
        CapsuleEntry(StageStopwatchIcon, "秒表") { onFunction(StageFunction.STOPWATCH) },
        CapsuleEntry(StageMirrorIcon, "副屏") { onFunction(StageFunction.MIRROR) },
        CapsuleEntry(StageMoreIcon, "更多") { onFunction(StageFunction.MORE) },
    )
    val shape = RoundedCornerShape(percent = 50)

    Box(
        modifier = modifier
            .width(capsuleWidth)
            .height(capsuleHeight)
            .graphicsLayer {
                transformOrigin = TransformOrigin(1f, 0f)
                val bulge = sin(fluid * PI).toFloat() * 0.055f
                scaleX = 1f + bulge
                scaleY = 1f - bulge * 0.55f
            }
            .liquidGlass(shape, washAlpha = if (expanded) 0.055f else 0.07f)
            .then(
                if (expanded) {
                    Modifier
                } else {
                    Modifier
                        .clickable(
                            interactionSource = remember { MutableInteractionSource() },
                            indication = null,
                            onClick = onExpand,
                        )
                        .semantics { contentDescription = "功能" }
                },
            ),
    ) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(8.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            entries.forEachIndexed { index, entry ->
                val reveal by animateFloatAsState(
                    targetValue = if (expanded) 1f else 0f,
                    animationSpec = tween(
                        durationMillis = if (expanded) 220 else 120,
                        delayMillis = if (expanded) 70 + index * 35 else 0,
                    ),
                    label = "capsuleItemAlpha$index",
                )
                val itemScale by animateFloatAsState(
                    targetValue = if (expanded) 1f else 0.72f,
                    animationSpec = spring(
                        dampingRatio = 0.6f,
                        stiffness = Spring.StiffnessMedium,
                    ),
                    label = "capsuleItemScale$index",
                )
                CapsuleItem(
                    icon = entry.icon,
                    description = entry.description,
                    reveal = reveal,
                    scale = itemScale,
                    enabled = expanded,
                    onClick = entry.action,
                )
            }
        }

        Box(
            modifier = Modifier
                .align(Alignment.Center)
                .alpha(buttonAlpha),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = StageToolsIcon,
                contentDescription = null,
                tint = Color.White.copy(alpha = 0.88f),
                modifier = Modifier.size(22.dp),
            )
            if (toolsActive) {
                Box(
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(top = 8.dp, end = 8.dp)
                        .size(7.dp)
                        .clip(CircleShape)
                        .background(Color(0xFF8ED0FF)),
                )
            }
        }
    }
}

@Composable
private fun CapsuleItem(
    icon: ImageVector,
    description: String,
    reveal: Float,
    scale: Float,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    Box(
        modifier = Modifier
            .size(44.dp)
            .alpha(reveal)
            .graphicsLayer {
                scaleX = scale
                scaleY = scale
            }
            .liquidGlass(CircleShape, washAlpha = 0.05f)
            .then(
                if (enabled) {
                    Modifier.clickable(onClick = onClick)
                } else {
                    Modifier
                },
            )
            .semantics { contentDescription = description },
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            imageVector = icon,
            contentDescription = null,
            tint = Color.White.copy(alpha = 0.88f),
            modifier = Modifier.size(20.dp),
        )
    }
}

@Composable
private fun StageCircleButton(
    icon: ImageVector,
    description: String,
    onClick: () -> Unit,
) {
    Box(
        modifier = Modifier
            .size(44.dp)
            .liquidGlass(CircleShape, washAlpha = 0.06f)
            .clickable(onClick = onClick)
            .semantics { contentDescription = description },
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            imageVector = icon,
            contentDescription = null,
            tint = Color.White.copy(alpha = 0.88f),
            modifier = Modifier.size(22.dp),
        )
    }
}

private data class CapsuleEntry(
    val icon: ImageVector,
    val description: String,
    val action: () -> Unit,
)

val StageClockIcon: ImageVector = stageIcon("Clock") {
    circlePath(12f, 12f, 9.4f)
    circlePath(12f, 12f, 7.6f)
    moveTo(11.15f, 7f)
    lineTo(12.85f, 7f)
    lineTo(12.85f, 13f)
    lineTo(11.15f, 13f)
    close()
    moveTo(12f, 11.15f)
    lineTo(16.6f, 11.15f)
    lineTo(16.6f, 12.85f)
    lineTo(12f, 12.85f)
    close()
}

val StageMusicIcon: ImageVector = stageIcon("MusicNote") {
    moveTo(12f, 3f)
    lineTo(12f, 13.55f)
    curveTo(11.41f, 13.21f, 10.73f, 13f, 10f, 13f)
    curveTo(7.79f, 13f, 6f, 14.79f, 6f, 17f)
    curveTo(6f, 19.21f, 7.79f, 21f, 10f, 21f)
    curveTo(12.21f, 21f, 14f, 19.21f, 14f, 17f)
    lineTo(14f, 7f)
    lineTo(18f, 7f)
    lineTo(18f, 3f)
    close()
}

private val StageToolsIcon: ImageVector = stageIcon("Tools") {
    toolSquare(4f, 4f)
    toolSquare(13.4f, 4f)
    toolSquare(4f, 13.4f)
    toolSquare(13.4f, 13.4f)
}

private val StagePomodoroIcon: ImageVector = stageIcon("Pomodoro", PathFillType.NonZero) {
    circlePath(12f, 13.6f, 7.2f)
    moveTo(11.3f, 7f)
    lineTo(12.7f, 7f)
    lineTo(12.7f, 4.4f)
    lineTo(11.3f, 4.4f)
    close()
    moveTo(12f, 5.6f)
    lineTo(8.8f, 2.8f)
    lineTo(12f, 1.2f)
    lineTo(15.2f, 2.8f)
    close()
}

private val StageCountdownIcon: ImageVector = stageIcon("Countdown") {
    moveTo(6.5f, 2.8f)
    lineTo(17.5f, 2.8f)
    lineTo(17.5f, 6.2f)
    lineTo(12.9f, 12f)
    lineTo(17.5f, 17.8f)
    lineTo(17.5f, 21.2f)
    lineTo(6.5f, 21.2f)
    lineTo(6.5f, 17.8f)
    lineTo(11.1f, 12f)
    lineTo(6.5f, 6.2f)
    close()
}

private val StageStopwatchIcon: ImageVector = stageIcon("Stopwatch") {
    circlePath(12f, 13.6f, 7.2f)
    circlePath(12f, 13.6f, 5.6f)
    moveTo(10.3f, 1.6f)
    lineTo(13.7f, 1.6f)
    lineTo(13.7f, 4.4f)
    lineTo(10.3f, 4.4f)
    close()
    moveTo(11.2f, 13.6f)
    lineTo(12.8f, 13.6f)
    lineTo(12.8f, 8.8f)
    lineTo(11.2f, 8.8f)
    close()
    moveTo(12.8f, 12.8f)
    lineTo(16.4f, 12.8f)
    lineTo(16.4f, 14.4f)
    lineTo(12.8f, 14.4f)
    close()
}

private val StageMoreIcon: ImageVector = stageIcon("More") {
    circlePath(12f, 5.5f, 1.6f)
    circlePath(12f, 12f, 1.6f)
    circlePath(12f, 18.5f, 1.6f)
}

private val StageMirrorIcon: ImageVector = stageIcon("Mirror") {
    // 显示器：外框 + 支架
    moveTo(3.2f, 4.6f)
    lineTo(20.8f, 4.6f)
    lineTo(20.8f, 15.6f)
    lineTo(3.2f, 15.6f)
    close()
    moveTo(10.6f, 17.2f)
    lineTo(13.4f, 17.2f)
    lineTo(13.4f, 20.2f)
    lineTo(10.6f, 20.2f)
    close()
    moveTo(7.6f, 20.6f)
    lineTo(16.4f, 20.6f)
    lineTo(16.4f, 21.9f)
    lineTo(7.6f, 21.9f)
    close()
}

private fun PathBuilder.circlePath(cx: Float, cy: Float, radius: Float) {
    moveTo(cx, cy - radius)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = cx + radius, y1 = cy)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = cx, y1 = cy + radius)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = cx - radius, y1 = cy)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = cx, y1 = cy - radius)
    close()
}

private fun PathBuilder.toolSquare(left: Float, top: Float) {
    val right = left + 6.6f
    val bottom = top + 6.6f
    val radius = 2.1f
    moveTo(left + radius, top)
    lineTo(right - radius, top)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = right, y1 = top + radius)
    lineTo(right, bottom - radius)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = right - radius, y1 = bottom)
    lineTo(left + radius, bottom)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = left, y1 = bottom - radius)
    lineTo(left, top + radius)
    arcTo(radius, radius, 0f, isMoreThanHalf = false, isPositiveArc = true, x1 = left + radius, y1 = top)
    close()
}

private fun stageIcon(
    name: String,
    pathFillType: PathFillType = PathFillType.EvenOdd,
    pathBuilder: PathBuilder.() -> Unit,
): ImageVector =
    ImageVector.Builder(
        name = name,
        defaultWidth = 24.dp,
        defaultHeight = 24.dp,
        viewportWidth = 24f,
        viewportHeight = 24f,
    ).apply {
        path(
            fill = SolidColor(Color.Black),
            pathFillType = pathFillType,
            pathBuilder = pathBuilder,
        )
    }.build()
