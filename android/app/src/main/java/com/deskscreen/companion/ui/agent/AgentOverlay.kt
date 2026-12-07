package com.deskscreen.companion.ui.agent

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.connection.TabletStatus
import com.deskscreen.companion.protocol.AgentTask
import com.deskscreen.companion.ui.ConnectionViewModel
import com.deskscreen.companion.ui.components.liquidGlass
import java.time.Instant
import java.util.Locale
import kotlin.math.roundToInt
import kotlinx.coroutines.delay

@Composable
fun AgentOverlayLayer(viewModel: ConnectionViewModel) {
    val state by viewModel.state.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val positionStore = remember(context) { AgentOverlayPositionStore(context) }

    val tasks = state.snapshot?.agentTasks.orEmpty().filter { it.isRunning }
    if (!state.status.isPcConnected() || tasks.isEmpty()) {
        return
    }

    var nowMs by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(Unit) {
        while (true) {
            delay(1_000)
            nowMs = System.currentTimeMillis()
        }
    }

    AgentOverlay(
        tasks = tasks,
        serverNowMs = nowMs - state.serverClockOffsetMs,
        positionStore = positionStore,
    )
}

@Composable
private fun AgentOverlay(
    tasks: List<AgentTask>,
    serverNowMs: Long,
    positionStore: AgentOverlayPositionStore,
) {
    val savedPosition = remember { positionStore.load() }
    var offsetPx by remember { mutableStateOf(IntOffset.Zero) }
    var positioned by remember { mutableStateOf(false) }
    var containerSize by remember { mutableStateOf(IntSize.Zero) }
    var contentSize by remember { mutableStateOf(IntSize.Zero) }
    var expanded by rememberSaveable { mutableStateOf(false) }

    LaunchedEffect(containerSize, contentSize) {
        val maxX = (containerSize.width - contentSize.width).coerceAtLeast(0)
        val maxY = (containerSize.height - contentSize.height).coerceAtLeast(0)
        if (containerSize.width == 0 || contentSize.width == 0) {
            return@LaunchedEffect
        }

        offsetPx = if (positioned) {
            IntOffset(offsetPx.x.coerceIn(0, maxX), offsetPx.y.coerceIn(0, maxY))
        } else {
            positioned = true
            IntOffset(
                (maxX * savedPosition.xFraction).roundToInt(),
                (maxY * savedPosition.yFraction).roundToInt(),
            )
        }
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .safeDrawingPadding()
            .onSizeChanged { containerSize = it },
    ) {
        Column(
            modifier = Modifier
                .onSizeChanged { contentSize = it }
                .offset { offsetPx }
                .widthIn(max = 320.dp)
                .pointerInput(containerSize, contentSize) {
                    detectDragGestures(
                        onDragEnd = {
                            val maxX = (containerSize.width - contentSize.width).coerceAtLeast(0)
                            val maxY = (containerSize.height - contentSize.height).coerceAtLeast(0)
                            positionStore.save(
                                OverlayPosition(
                                    xFraction = if (maxX > 0) offsetPx.x.toFloat() / maxX else 0f,
                                    yFraction = if (maxY > 0) offsetPx.y.toFloat() / maxY else 0f,
                                ),
                            )
                        },
                    ) { change, dragAmount ->
                        change.consume()
                        val maxX = (containerSize.width - contentSize.width).coerceAtLeast(0)
                        val maxY = (containerSize.height - contentSize.height).coerceAtLeast(0)
                        offsetPx = IntOffset(
                            (offsetPx.x + dragAmount.x.roundToInt()).coerceIn(0, maxX),
                            (offsetPx.y + dragAmount.y.roundToInt()).coerceIn(0, maxY),
                        )
                    }
                },
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            TaskCard(
                tasks = tasks,
                serverNowMs = serverNowMs,
                expanded = expanded,
                onToggleExpanded = { expanded = !expanded },
            )
        }
    }
}

@Composable
private fun TaskCard(
    tasks: List<AgentTask>,
    serverNowMs: Long,
    expanded: Boolean,
    onToggleExpanded: () -> Unit,
) {
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .liquidGlass(
                shape = RoundedCornerShape(18.dp),
                darken = 0.78f,
                elevation = 10.dp,
            ),
    ) {
        Column(
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Box(
                    modifier = Modifier
                        .size(8.dp)
                        .clip(CircleShape)
                        .background(MaterialTheme.colorScheme.primary),
                )
                Text(
                    text = "Agent 任务",
                    style = MaterialTheme.typography.labelLarge,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.weight(1f),
                )
                Text(
                    text = tasks.size.toString(),
                    style = MaterialTheme.typography.labelLarge.copy(fontFeatureSettings = "tnum"),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.clickable(onClick = onToggleExpanded),
                )
            }

            tasks.take(MAX_VISIBLE_TASKS).forEach { task ->
                TaskRow(task = task, serverNowMs = serverNowMs, expanded = expanded)
            }
            if (tasks.size > MAX_VISIBLE_TASKS) {
                Text(
                    text = "+${tasks.size - MAX_VISIBLE_TASKS}",
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}

@Composable
private fun TaskRow(
    task: AgentTask,
    serverNowMs: Long,
    expanded: Boolean,
) {
    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = task.appName.ifBlank { "Agent" },
                style = MaterialTheme.typography.bodyMedium,
                fontWeight = FontWeight.Medium,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            if (!task.isDedicated) {
                InferredTag()
            }
            Text(
                text = durationLabel(task.startedAt, serverNowMs),
                style = MaterialTheme.typography.labelMedium.copy(fontFeatureSettings = "tnum"),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        if (expanded && task.title.isNotBlank()) {
            Text(
                text = task.title,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

@Composable
private fun InferredTag() {
    Surface(
        shape = RoundedCornerShape(5.dp),
        color = Color(0xFF3A2E14),
    ) {
        Text(
            text = "推测",
            style = MaterialTheme.typography.labelSmall,
            color = Color(0xFFF2C94C),
            modifier = Modifier.padding(horizontal = 5.dp, vertical = 1.dp),
        )
    }
}

private fun TabletStatus.isPcConnected(): Boolean =
    this == TabletStatus.STANDBY || this == TabletStatus.PLAYING || this == TabletStatus.PAUSED

private fun durationLabel(startedAt: String?, serverNowMs: Long): String {
    val startMs = startedAt?.let {
        runCatching { Instant.parse(it).toEpochMilli() }.getOrNull()
    } ?: return "—"
    val totalSeconds = ((serverNowMs - startMs) / 1000).coerceAtLeast(0)
    val hours = totalSeconds / 3600
    val minutes = (totalSeconds % 3600) / 60
    val seconds = totalSeconds % 60
    return if (hours > 0) {
        String.format(Locale.ROOT, "%d:%02d:%02d", hours, minutes, seconds)
    } else {
        String.format(Locale.ROOT, "%02d:%02d", minutes, seconds)
    }
}

private const val MAX_VISIBLE_TASKS = 3
