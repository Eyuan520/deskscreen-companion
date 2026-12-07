package com.deskscreen.companion.ui.reminder

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.reminder.ReminderBatch
import com.deskscreen.companion.reminder.ReminderKind
import com.deskscreen.companion.reminder.ReminderQueue
import com.deskscreen.companion.ui.components.liquidGlass
import kotlinx.coroutines.delay

@Composable
fun ReminderBannerLayer(reminders: ReminderQueue) {
    val batch by reminders.state.collectAsStateWithLifecycle()
    // 退场动画期间仍需渲染最后一批内容，因此单独保留一份快照。
    var shown by remember { mutableStateOf<ReminderBatch?>(null) }
    LaunchedEffect(batch) {
        if (batch != null) {
            shown = batch
        }
    }

    LaunchedEffect(batch?.id) {
        val current = batch ?: return@LaunchedEffect
        delay(BANNER_MS)
        reminders.dismiss(current.id)
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .safeDrawingPadding(),
        contentAlignment = Alignment.TopCenter,
    ) {
        AnimatedVisibility(
            visible = batch != null,
            enter = slideInVertically(tween(320)) { -it } + fadeIn(tween(220)),
            exit = slideOutVertically(tween(260)) { -it } + fadeOut(tween(200)),
        ) {
            shown?.let { current ->
                ReminderBanner(
                    batch = current,
                    onDismiss = { reminders.dismiss(current.id) },
                    modifier = Modifier
                        .padding(top = 12.dp)
                        .widthIn(max = 560.dp),
                )
            }
        }
    }
}

@Composable
private fun ReminderBanner(
    batch: ReminderBatch,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val items = batch.items
    val agentOnly = items.all {
        it.kind == ReminderKind.AGENT_COMPLETED || it.kind == ReminderKind.AGENT_FAILED
    }
    val anyFailure = items.any { it.kind == ReminderKind.AGENT_FAILED }
    val accent = if (anyFailure) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.primary
    val title = when {
        batch.totalCount == 1 -> items.first().title
        agentOnly && items.all { it.kind == ReminderKind.AGENT_FAILED } -> "${batch.totalCount} 个任务失败"
        agentOnly -> "${batch.totalCount} 个任务完成"
        else -> "${batch.totalCount} 条提醒"
    }
    val detail = when {
        batch.totalCount > 1 -> items.joinToString(" · ") { it.title }
        items.first().detail.isNotBlank() -> items.first().detail
        else -> null
    }

    Box(
        modifier = modifier
            .liquidGlass(
                shape = RoundedCornerShape(16.dp),
                darken = 0.78f,
                elevation = 14.dp,
            )
            .clickable(onClick = onDismiss),
    ) {
        Row(
            modifier = Modifier.padding(start = 16.dp, top = 10.dp, bottom = 10.dp, end = 4.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(
                modifier = Modifier
                    .size(8.dp)
                    .clip(CircleShape)
                    .background(accent),
            )
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.spacedBy(2.dp),
            ) {
                Text(
                    text = title,
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                detail?.let {
                    Text(
                        text = it,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            IconButton(onClick = onDismiss, modifier = Modifier.size(32.dp)) {
                Icon(
                    imageVector = Icons.Filled.Close,
                    contentDescription = "关闭提醒",
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(18.dp),
                )
            }
        }
    }
}

private const val BANNER_MS = 8_000L
