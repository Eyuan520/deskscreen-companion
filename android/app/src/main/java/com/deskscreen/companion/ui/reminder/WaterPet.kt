package com.deskscreen.companion.ui.reminder

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.R
import com.deskscreen.companion.reminder.ReminderKind
import com.deskscreen.companion.reminder.ReminderQueue
import com.deskscreen.companion.ui.components.liquidGlass
import kotlin.math.PI
import kotlin.math.sin

private enum class WaterPetPhase {
    HIDDEN,
    ENTERING,
    IDLE,
    EXITING,
}

/**
 * 喝水提醒宠物：出场时从屏幕下方跳入并回弹，落定后完全静止等待点击，
 * 点击后下蹲起跳并向上退场。喝水提醒不再占用顶部横幅，由宠物接管。
 */
@Composable
fun WaterPetLayer(
    reminders: ReminderQueue,
    onAcknowledge: () -> Unit,
) {
    val batch by reminders.state.collectAsStateWithLifecycle()
    var phase by remember { mutableStateOf(WaterPetPhase.HIDDEN) }
    val enter = remember { Animatable(0f) }
    val exit = remember { Animatable(0f) }

    LaunchedEffect(batch) {
        val hasWater = batch?.items?.any { it.kind == ReminderKind.WATER_REMINDER } == true
        if (hasWater && phase == WaterPetPhase.HIDDEN) {
            reminders.dismissKinds(setOf(ReminderKind.WATER_REMINDER))
            phase = WaterPetPhase.ENTERING
        }
    }

    LaunchedEffect(phase) {
        when (phase) {
            WaterPetPhase.ENTERING -> {
                enter.snapTo(0f)
                exit.snapTo(0f)
                enter.animateTo(1f, spring(dampingRatio = 0.48f, stiffness = Spring.StiffnessLow))
                phase = WaterPetPhase.IDLE
            }

            WaterPetPhase.EXITING -> {
                exit.animateTo(1f, tween(durationMillis = 560, easing = FastOutSlowInEasing))
                onAcknowledge()
                phase = WaterPetPhase.HIDDEN
            }

            WaterPetPhase.HIDDEN, WaterPetPhase.IDLE -> Unit
        }
    }

    if (phase == WaterPetPhase.HIDDEN) {
        return
    }

    val entering = enter.value.coerceIn(0f, 1f)
    val exiting = exit.value
    val crouch = (exiting / 0.25f).coerceIn(0f, 1f)
    val rise = ((exiting - 0.25f) / 0.75f).coerceIn(0f, 1f)
    val airStretch = sin(entering * PI.toFloat())
    val petScaleY = when {
        exiting > 0f && exiting < 0.25f -> 1f - 0.16f * crouch
        exiting >= 0.25f -> 0.84f + 0.34f * rise
        else -> 1f + 0.18f * airStretch
    }
    val petScaleX = when {
        exiting > 0f && exiting < 0.25f -> 1f + 0.10f * crouch
        exiting >= 0.25f -> 1.10f - 0.22f * rise
        else -> 1f - 0.10f * airStretch
    }
    val petAlpha = entering * (1f - rise)

    BoxWithConstraints(
        modifier = Modifier
            .fillMaxSize()
            .safeDrawingPadding(),
    ) {
        // 宠物素材已裁掉背景与空白边，高度即角色高度；按屏幕高度的一半展示并居中。
        val petHeight = (maxHeight * 0.5f).coerceIn(168.dp, 560.dp)
        val travel = maxHeight * 0.75f
        val offsetY = travel * (1f - enter.value) - travel * rise

        Box(
            modifier = Modifier.fillMaxSize(),
            contentAlignment = Alignment.Center,
        ) {
            Column(
                modifier = Modifier
                    .offset(y = offsetY)
                    .graphicsLayer {
                        alpha = petAlpha
                        scaleX = petScaleX
                        scaleY = petScaleY
                        rotationZ = -12f * rise
                        transformOrigin = TransformOrigin(0.5f, 1f)
                    }
                    .clickable(enabled = phase == WaterPetPhase.IDLE) { phase = WaterPetPhase.EXITING }
                    .semantics { contentDescription = "喝水提醒宠物，点击打卡" },
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                PetBubble(text = "该喝水啦")
                Spacer(Modifier.height(12.dp))
                Image(
                    painter = painterResource(R.drawable.water_pet),
                    contentDescription = null,
                    contentScale = ContentScale.Fit,
                    modifier = Modifier.height(petHeight),
                )
            }
        }
    }
}

@Composable
private fun PetBubble(text: String) {
    Box(
        modifier = Modifier
            .liquidGlass(
                shape = RoundedCornerShape(22.dp),
                darken = 0.72f,
                elevation = 10.dp,
            )
            .padding(horizontal = 24.dp, vertical = 12.dp),
    ) {
        Text(
            text = text,
            fontSize = 20.sp,
            fontWeight = FontWeight.Medium,
            color = Color.White,
        )
    }
}
