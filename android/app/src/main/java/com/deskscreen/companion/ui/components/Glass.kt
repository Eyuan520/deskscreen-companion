package com.deskscreen.companion.ui.components

import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.drawOutline
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/**
 * glass-ui（crenspire/glass-ui）clear 材质在 Compose 中的映射。
 * 配置：材质 clear、色调不着色、饱和度 110%、内高光 25%、边缘透镜折射开启。
 *
 * Android 原生无法采样自身绘制结果作为背景，因此按该库的 CSS 玻璃回退配方实现：
 * 低透明度白色洗色 + 渐变边缘 + 内高光 + 边缘折射光带，不叠加任何色调。
 */
object GlassTokens {
    /** 背景饱和增益，WebGL 版本使用；原生层以洗色与边缘光带等效表达。 */
    const val Saturation = 1.10f

    /** clear 材质在暗色主题下的基础洗色。 */
    const val BaseWash = 0.04f

    /** 不着色。 */
    val Tint = Color.Transparent

    /** 边缘亮部与暗部：对应 --lg-rim-hi / --lg-rim-lo 暗色值。 */
    val RimHigh = Color.White.copy(alpha = 0.34f)
    val RimLow = Color.White.copy(alpha = 0.06f)

    /** 内高光 25%。 */
    val InnerHighlight = Color.White.copy(alpha = 0.25f)

    /** 边缘透镜折射开关。 */
    const val EdgeRefraction = true

    /** 面板类玻璃的中性深色底，保证文字可读性且不引入色调。 */
    val PanelBase = Color(0xFF0A0A0B)
}

/**
 * 液态玻璃表面：洗色、渐变边缘、内高光与边缘透镜折射。
 *
 * @param shape 形状与裁切
 * @param washAlpha 洗色强度，控件可略高于 clear 基础值以增强轮廓
 * @param darken 深色底透明度，抽屉/对话框等大面积面板使用
 * @param elevation 阴影高度
 * @param refraction 是否绘制边缘折射光带
 */
fun Modifier.liquidGlass(
    shape: Shape,
    washAlpha: Float = GlassTokens.BaseWash,
    darken: Float = 0f,
    elevation: Dp = 0.dp,
    refraction: Boolean = GlassTokens.EdgeRefraction,
): Modifier {
    val shadowModifier = if (elevation > 0.dp) {
        Modifier.shadow(
            elevation = elevation,
            shape = shape,
            clip = false,
            ambientColor = Color.Black.copy(alpha = 0.5f),
            spotColor = Color.Black.copy(alpha = 0.45f),
        )
    } else {
        Modifier
    }
    return this
        .then(shadowModifier)
        .clip(shape)
        .drawBehind {
            if (darken > 0f) {
                drawRect(GlassTokens.PanelBase.copy(alpha = darken))
            }
            drawRect(
                brush = Brush.linearGradient(
                    colors = listOf(
                        Color.White.copy(alpha = washAlpha + 0.012f),
                        Color.White.copy(alpha = (washAlpha - 0.012f).coerceAtLeast(0f)),
                    ),
                    start = Offset.Zero,
                    end = Offset(size.width, size.height),
                ),
            )
        }
        .drawWithContent {
            drawContent()
            drawGlassFinish(shape, refraction)
        }
}

private fun DrawScope.drawGlassFinish(shape: Shape, refraction: Boolean) {
    val outline = shape.createOutline(size, layoutDirection, this)

    if (refraction) {
        // 透镜折射：左上受光增亮、右下弯折压暗
        drawOutline(
            outline = outline,
            brush = Brush.linearGradient(
                colorStops = arrayOf(
                    0f to Color.White.copy(alpha = 0.09f),
                    0.45f to Color.Transparent,
                    0.65f to Color.Transparent,
                    1f to Color.Black.copy(alpha = 0.16f),
                ),
                start = Offset.Zero,
                end = Offset(size.width, size.height),
            ),
            style = Stroke(width = 7.dp.toPx()),
        )
    }

    // 1px 渐变边缘
    drawOutline(
        outline = outline,
        brush = Brush.linearGradient(
            colorStops = arrayOf(
                0f to GlassTokens.RimHigh,
                0.35f to GlassTokens.RimLow,
                0.65f to GlassTokens.RimLow,
                1f to GlassTokens.RimHigh,
            ),
            start = Offset.Zero,
            end = Offset(size.width, size.height),
        ),
        style = Stroke(width = 1.dp.toPx()),
    )

    // 内高光：沿顶部轮廓淡出
    drawOutline(
        outline = outline,
        brush = Brush.verticalGradient(
            colorStops = arrayOf(
                0f to GlassTokens.InnerHighlight,
                0.34f to Color.Transparent,
            ),
            startY = 0f,
            endY = size.height,
        ),
        style = Stroke(width = 1.4.dp.toPx()),
    )
}
