package com.deskscreen.companion.ui

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.GenericShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.draw.BlurredEdgeTreatment
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.lerp
import com.deskscreen.companion.ui.components.liquidGlass
import kotlin.math.PI
import kotlin.math.sin

/**
 * 流体胶囊抽屉：从被点击的功能菜单项位置展开为右侧面板。
 * 遮罩覆盖整块屏幕（含系统安全区），仅面板下方区域对页面底层做 6dp 模糊。
 */
@Composable
fun FluidDrawer(
    open: Boolean,
    originIndex: Int,
    onClose: () -> Unit,
    modifier: Modifier = Modifier,
    backdrop: (@Composable () -> Unit)? = null,
    content: @Composable () -> Unit,
) {
    val progress = remember { Animatable(if (open) 1f else 0f) }

    LaunchedEffect(open) {
        if (open) {
            progress.animateTo(
                targetValue = 1f,
                animationSpec = spring(
                    dampingRatio = 0.76f,
                    stiffness = Spring.StiffnessLow,
                ),
            )
        } else {
            progress.animateTo(
                targetValue = 0f,
                animationSpec = tween(durationMillis = 340, easing = FastOutSlowInEasing),
            )
        }
    }

    if (!open && progress.value <= 0.001f) {
        return
    }

    val p = progress.value
    val origin = originIndex.coerceIn(0, 5)
    val openAnchorTop = 20.dp + (origin * 50).dp
    // 打开时从被点击的菜单项位置生长；关闭时统一缩回右上角功能键位置。
    val anchorTop = if (open) openAnchorTop else 12.dp
    val anchorEnd = if (open) 26.dp else 18.dp

    BackHandler(enabled = open) { onClose() }

    BoxWithConstraints(modifier = modifier.fillMaxSize()) {
        val layoutDirection = LocalLayoutDirection.current
        val safePadding = WindowInsets.safeDrawing.asPaddingValues()
        val safeLeft = safePadding.calculateLeftPadding(layoutDirection)
        val safeTop = safePadding.calculateTopPadding()
        val safeRight = safePadding.calculateRightPadding(layoutDirection)
        val safeBottom = safePadding.calculateBottomPadding()
        val safeWidth = (maxWidth - safeLeft - safeRight).coerceAtLeast(0.dp)
        val safeHeight = (maxHeight - safeTop - safeBottom).coerceAtLeast(0.dp)
        // 手机竖屏下面板占满可用宽度，避免内容被压缩到无法操作。
        val finalWidth = if (maxWidth < CompactWidthThreshold) {
            (safeWidth - 24.dp).coerceAtLeast(44.dp)
        } else {
            minOf(safeWidth * 0.48f, 640.dp)
        }
        val finalHeight = (safeHeight - 24.dp).coerceAtLeast(44.dp)
        val panelWidth = lerp(44.dp, finalWidth, p)
        val panelHeight = lerp(44.dp, finalHeight, p)
        val panelTopInset = lerp(anchorTop, 12.dp, p)
        val panelEnd = lerp(anchorEnd, 18.dp, p)
        val panelLeft = maxWidth - safeRight - panelEnd - panelWidth
        val panelTop = safeTop + panelTopInset
        val shape = RoundedCornerShape(22.dp)
        val contentAlpha = ((p - 0.26f) / 0.74f).coerceIn(0f, 1f)
        val bulge = sin(p.coerceIn(0f, 1f) * PI).toFloat() * 0.018f

        // 只模糊面板覆盖的页面底层，其余区域保持清晰。
        if (backdrop != null && p > 0.01f) {
            val density = LocalDensity.current
            val leftPx = with(density) { panelLeft.toPx() }
            val topPx = with(density) { panelTop.toPx() }
            val widthPx = with(density) { panelWidth.toPx() }
            val heightPx = with(density) { panelHeight.toPx() }
            val cornerPx = with(density) { 22.dp.toPx() }
            val clipShape = remember(leftPx, topPx, widthPx, heightPx, cornerPx) {
                GenericShape { _, _ ->
                    addRoundRect(
                        RoundRect(
                            rect = Rect(leftPx, topPx, leftPx + widthPx, topPx + heightPx),
                            cornerRadius = CornerRadius(cornerPx),
                        ),
                    )
                }
            }
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .clip(clipShape)
                    .blur(6.dp, edgeTreatment = BlurredEdgeTreatment.Unbounded),
            ) {
                backdrop()
            }
        }

        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.40f * p))
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    onClick = onClose,
                )
                .semantics { contentDescription = "关闭面板" },
        )

        Box(
            modifier = Modifier
                .offset(x = panelLeft, y = panelTop)
                .width(panelWidth)
                .height(panelHeight)
                .graphicsLayer {
                    transformOrigin = TransformOrigin(1f, 0f)
                    scaleX = 1f + bulge
                    scaleY = 1f - bulge * 0.55f
                }
                .liquidGlass(
                    shape = shape,
                    darken = 0.58f,
                    elevation = 20.dp,
                )
                .semantics { contentDescription = "面板" },
        ) {
            Box(
                modifier = Modifier
                    .requiredSize(finalWidth, finalHeight)
                    .align(Alignment.TopEnd)
                    .alpha(contentAlpha),
            ) {
                BoxWithConstraints(modifier = Modifier.requiredSize(finalWidth, finalHeight)) {
                    CompositionLocalProvider(
                        LocalCompactLayout provides (maxWidth < CompactWidthThreshold),
                    ) {
                        content()
                    }
                }
            }
        }
    }
}
