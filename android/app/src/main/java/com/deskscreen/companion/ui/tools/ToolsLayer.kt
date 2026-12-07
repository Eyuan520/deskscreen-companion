package com.deskscreen.companion.ui.tools

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.tools.PomodoroPhase
import com.deskscreen.companion.ui.CompactWidthThreshold
import com.deskscreen.companion.ui.FluidDrawer
import com.deskscreen.companion.ui.LocalCompactLayout
import com.deskscreen.companion.ui.components.MinimalChip
import com.deskscreen.companion.ui.components.MinimalCloseButton
import com.deskscreen.companion.ui.components.MinimalNumberField
import com.deskscreen.companion.ui.components.MinimalPillButton
import com.deskscreen.companion.ui.components.MinimalSwitch
import com.deskscreen.companion.ui.components.liquidGlass
import com.deskscreen.companion.ui.local.LocalFeaturesViewModel
import com.deskscreen.companion.ui.local.ToolsUiState
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

enum class ToolTab(val label: String) {
    POMODORO("番茄钟"),
    COUNTDOWN("倒计时"),
    STOPWATCH("秒表"),
    WATER("喝水"),
}

@Composable
fun ToolsLayer(
    viewModel: LocalFeaturesViewModel,
    panelOpen: Boolean,
    requestedTab: ToolTab?,
    originIndex: Int,
    controlsVisible: Boolean,
    onOpenPanel: () -> Unit,
    onClosePanel: () -> Unit,
    backdrop: (@Composable () -> Unit)? = null,
) {
    val state by viewModel.toolsState.collectAsStateWithLifecycle()
    var selectedTabName by rememberSaveable { mutableStateOf(ToolTab.POMODORO.name) }
    val selectedTab = ToolTab.entries.firstOrNull { it.name == selectedTabName } ?: ToolTab.POMODORO

    LaunchedEffect(panelOpen, requestedTab) {
        if (panelOpen && requestedTab != null) {
            selectedTabName = requestedTab.name
        }
    }

    Box(modifier = Modifier.fillMaxSize()) {
        BoxWithConstraints(
            modifier = Modifier
                .fillMaxSize()
                .safeDrawingPadding(),
        ) {
            if (!panelOpen) {
                AnimatedVisibility(
                    visible = controlsVisible,
                    enter = fadeIn(tween(260)),
                    exit = fadeOut(tween(380)),
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(top = 12.dp, end = 88.dp),
                ) {
                    ActiveTimerBar(
                        state = state,
                        modifier = Modifier.widthIn(
                            max = if (maxWidth < CompactWidthThreshold) {
                                (maxWidth - 170.dp).coerceAtLeast(120.dp)
                            } else {
                                300.dp
                            },
                        ),
                        onOpen = { tab ->
                            selectedTabName = tab.name
                            onOpenPanel()
                        },
                        onPause = {
                            when (activeTab(state)) {
                                ToolTab.POMODORO -> viewModel.pomodoroPause()
                                ToolTab.COUNTDOWN -> viewModel.countdownPause()
                                ToolTab.STOPWATCH -> viewModel.stopwatchPause()
                                else -> Unit
                            }
                        },
                        onResume = {
                            when (activeTab(state)) {
                                ToolTab.POMODORO -> viewModel.pomodoroStart()
                                ToolTab.COUNTDOWN -> viewModel.countdownStart()
                                ToolTab.STOPWATCH -> viewModel.stopwatchStart()
                                else -> Unit
                            }
                        },
                    )
                }
            }
        }

        FluidDrawer(
            open = panelOpen,
            originIndex = originIndex,
            onClose = onClosePanel,
            backdrop = backdrop,
        ) {
            ToolsPanel(
                state = state,
                selectedTab = selectedTab,
                onSelectTab = { selectedTabName = it.name },
                onClose = onClosePanel,
                onPomodoroStart = viewModel::pomodoroStart,
                onPomodoroPause = viewModel::pomodoroPause,
                onPomodoroReset = viewModel::pomodoroReset,
                onPomodoroPreset = viewModel::setPomodoroPreset,
                onCountdownMinutes = viewModel::setCountdownMinutes,
                onCountdownStart = viewModel::countdownStart,
                onCountdownPause = viewModel::countdownPause,
                onCountdownReset = viewModel::countdownReset,
                onStopwatchStart = viewModel::stopwatchStart,
                onStopwatchPause = viewModel::stopwatchPause,
                onStopwatchLap = viewModel::stopwatchLap,
                onStopwatchReset = viewModel::stopwatchReset,
                onWaterEnabled = viewModel::setWaterEnabled,
                onWaterPaused = viewModel::setWaterPaused,
                onWaterInterval = viewModel::setWaterInterval,
                onWaterQuiet = viewModel::setWaterQuiet,
                onWaterCheckIn = viewModel::acknowledgeWater,
                onWaterRemindNow = viewModel::triggerWaterReminderNow,
            )
        }
    }
}

@Composable
private fun ActiveTimerBar(
    state: ToolsUiState,
    onOpen: (ToolTab) -> Unit,
    onPause: () -> Unit,
    onResume: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val tab = activeTab(state) ?: return
    val label = when (tab) {
        ToolTab.POMODORO -> {
            val phase = if (state.pomodoro.phase == PomodoroPhase.FOCUS) "专注" else "休息"
            "$phase ${formatDuration(state.pomodoro.remainingMs)}"
        }

        ToolTab.COUNTDOWN -> "倒计时 ${formatDuration(state.countdown.remainingMs)}"
        ToolTab.STOPWATCH -> "秒表 ${formatStopwatch(state.stopwatch.elapsedMs)}"
        else -> return
    }
    val running = when (tab) {
        ToolTab.POMODORO -> state.pomodoro.running
        ToolTab.COUNTDOWN -> state.countdown.running
        ToolTab.STOPWATCH -> state.stopwatch.running
        else -> false
    }
    val shape = RoundedCornerShape(percent = 50)

    Box(
        modifier = modifier
            .liquidGlass(shape, darken = 0.55f, elevation = 8.dp),
    ) {
        Row(
            modifier = Modifier
                .clickable { onOpen(tab) }
                .padding(start = 14.dp, end = 4.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(
                modifier = Modifier
                    .size(6.dp)
                    .clip(CircleShape)
                    .background(Color(0xFF8ED0FF)),
            )
            Text(
                text = label,
                fontSize = 12.sp,
                color = Color.White.copy(alpha = 0.82f),
                maxLines = 1,
            )
            Text(
                text = if (running) "暂停" else "继续",
                fontSize = 11.sp,
                color = Color.White.copy(alpha = 0.5f),
                modifier = Modifier
                    .clip(RoundedCornerShape(percent = 50))
                    .clickable { if (running) onPause() else onResume() }
                    .padding(horizontal = 10.dp, vertical = 8.dp),
            )
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ToolsPanel(
    state: ToolsUiState,
    selectedTab: ToolTab,
    onSelectTab: (ToolTab) -> Unit,
    onClose: () -> Unit,
    onPomodoroStart: () -> Unit,
    onPomodoroPause: () -> Unit,
    onPomodoroReset: () -> Unit,
    onPomodoroPreset: (Int, Int) -> Unit,
    onCountdownMinutes: (Int) -> Unit,
    onCountdownStart: () -> Unit,
    onCountdownPause: () -> Unit,
    onCountdownReset: () -> Unit,
    onStopwatchStart: () -> Unit,
    onStopwatchPause: () -> Unit,
    onStopwatchLap: () -> Unit,
    onStopwatchReset: () -> Unit,
    onWaterEnabled: (Boolean) -> Unit,
    onWaterPaused: (Boolean) -> Unit,
    onWaterInterval: (Int) -> Unit,
    onWaterQuiet: (Int, Int) -> Unit,
    onWaterCheckIn: () -> Unit,
    onWaterRemindNow: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(
                horizontal = if (LocalCompactLayout.current) 20.dp else 32.dp,
                vertical = 24.dp,
            ),
        verticalArrangement = Arrangement.spacedBy(18.dp),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = "工具",
                fontSize = 22.sp,
                fontWeight = FontWeight.SemiBold,
                color = Color.White,
            )
            Spacer(Modifier.weight(1f))
            MinimalCloseButton(onClick = onClose)
        }

        FlowRow(
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            ToolTab.entries.forEach { tab ->
                MinimalChip(
                    text = tab.label,
                    selected = tab == selectedTab,
                    onClick = { onSelectTab(tab) },
                )
            }
        }

        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(1.dp)
                .background(Color.White.copy(alpha = 0.06f)),
        )

        Box(
            modifier = Modifier
                .fillMaxWidth()
                .weight(1f),
        ) {
            when (selectedTab) {
                ToolTab.POMODORO -> PomodoroPane(
                    state = state,
                    onStart = onPomodoroStart,
                    onPause = onPomodoroPause,
                    onReset = onPomodoroReset,
                    onPreset = onPomodoroPreset,
                )

                ToolTab.COUNTDOWN -> CountdownPane(
                    state = state,
                    onMinutes = onCountdownMinutes,
                    onStart = onCountdownStart,
                    onPause = onCountdownPause,
                    onReset = onCountdownReset,
                )

                ToolTab.STOPWATCH -> StopwatchPane(
                    state = state,
                    onStart = onStopwatchStart,
                    onPause = onStopwatchPause,
                    onLap = onStopwatchLap,
                    onReset = onStopwatchReset,
                )

                ToolTab.WATER -> WaterPane(
                    state = state,
                    onEnabled = onWaterEnabled,
                    onPaused = onWaterPaused,
                    onInterval = onWaterInterval,
                    onQuiet = onWaterQuiet,
                    onCheckIn = onWaterCheckIn,
                    onRemindNow = onWaterRemindNow,
                )
            }
        }
    }
}

@Composable
private fun PomodoroPane(
    state: ToolsUiState,
    onStart: () -> Unit,
    onPause: () -> Unit,
    onReset: () -> Unit,
    onPreset: (Int, Int) -> Unit,
) {
    val pomodoro = state.pomodoro
    val compact = LocalCompactLayout.current
    val focusMinutes = pomodoro.focusMinutes
    val breakMinutes = pomodoro.breakMinutes
    var customFocus by rememberSaveable(focusMinutes) { mutableStateOf(focusMinutes.toString()) }
    var customBreak by rememberSaveable(breakMinutes) { mutableStateOf(breakMinutes.toString()) }
    val phaseLabel = when {
        pomodoro.phase == PomodoroPhase.BREAK && pomodoro.running -> "休息中"
        pomodoro.phase == PomodoroPhase.BREAK -> "休息 · 已暂停"
        pomodoro.running -> "专注中"
        pomodoro.remainingMs < focusMinutes * 60_000L -> "专注 · 已暂停"
        else -> "准备专注"
    }

    Column(
        modifier = Modifier.fillMaxSize(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Text(
            text = phaseLabel,
            fontSize = 12.sp,
            letterSpacing = 0.18.em,
            color = Color.White.copy(alpha = 0.5f),
        )
        Spacer(Modifier.height(8.dp))
        Text(
            text = formatDuration(pomodoro.remainingMs),
            fontSize = if (compact) 64.sp else 92.sp,
            fontWeight = FontWeight.Light,
            color = Color.White,
            style = LocalTimerTextStyle,
        )
        Spacer(Modifier.height(4.dp))
        Text(
            text = "今日完成 ${pomodoro.completedCount} 个番茄",
            fontSize = 12.sp,
            color = Color.White.copy(alpha = 0.38f),
        )

        Spacer(Modifier.height(28.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            MinimalChip(
                text = "25 / 5",
                selected = focusMinutes == 25 && breakMinutes == 5,
                onClick = { onPreset(25, 5) },
            )
            MinimalChip(
                text = "50 / 10",
                selected = focusMinutes == 50 && breakMinutes == 10,
                onClick = { onPreset(50, 10) },
            )
        }

        Spacer(Modifier.height(14.dp))
        Row(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.Bottom,
        ) {
            MinimalNumberField(
                value = customFocus,
                onValueChange = { customFocus = it.filter(Char::isDigit).take(3) },
                label = "专注分",
                modifier = Modifier.width(if (compact) 84.dp else 104.dp),
            )
            MinimalNumberField(
                value = customBreak,
                onValueChange = { customBreak = it.filter(Char::isDigit).take(2) },
                label = "休息分",
                modifier = Modifier.width(if (compact) 84.dp else 104.dp),
            )
            MinimalPillButton(
                text = "应用",
                onClick = {
                    val focus = customFocus.toIntOrNull()
                    val rest = customBreak.toIntOrNull()
                    if (focus != null && rest != null && focus in 1..180 && rest in 1..60) {
                        onPreset(focus, rest)
                    }
                },
            )
        }

        Spacer(Modifier.height(26.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            MinimalPillButton(
                text = when {
                    pomodoro.running -> "暂停"
                    pomodoro.remainingMs < if (pomodoro.phase == PomodoroPhase.FOCUS) {
                        focusMinutes * 60_000L
                    } else {
                        breakMinutes * 60_000L
                    } -> "继续"

                    else -> "开始"
                },
                onClick = { if (pomodoro.running) onPause() else onStart() },
                primary = true,
            )
            MinimalPillButton(text = "重置", onClick = onReset)
        }
    }
}

@Composable
private fun CountdownPane(
    state: ToolsUiState,
    onMinutes: (Int) -> Unit,
    onStart: () -> Unit,
    onPause: () -> Unit,
    onReset: () -> Unit,
) {
    val countdown = state.countdown
    val compact = LocalCompactLayout.current
    var customMinutes by rememberSaveable(countdown.selectedMinutes) {
        mutableStateOf(countdown.selectedMinutes.toString())
    }
    Column(
        modifier = Modifier.fillMaxSize(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Text(
            text = formatDuration(countdown.remainingMs),
            fontSize = if (compact) 64.sp else 92.sp,
            fontWeight = FontWeight.Light,
            color = Color.White,
            style = LocalTimerTextStyle,
        )
        Spacer(Modifier.height(4.dp))
        Text(
            text = if (countdown.running) "计时中" else "已停止",
            fontSize = 12.sp,
            letterSpacing = 0.18.em,
            color = Color.White.copy(alpha = 0.5f),
        )

        Spacer(Modifier.height(28.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            listOf(1, 3, 5, 10, 30).forEach { minutes ->
                MinimalChip(
                    text = "$minutes 分",
                    selected = countdown.selectedMinutes == minutes,
                    onClick = { onMinutes(minutes) },
                )
            }
        }

        Spacer(Modifier.height(14.dp))
        Row(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            MinimalNumberField(
                value = customMinutes,
                onValueChange = { customMinutes = it.filter(Char::isDigit).take(3) },
                label = "自定义分钟",
                modifier = Modifier.width(if (compact) 108.dp else 132.dp),
            )
            MinimalPillButton(
                text = "应用",
                onClick = {
                    customMinutes.toIntOrNull()
                        ?.takeIf { it in 1..180 }
                        ?.let(onMinutes)
                },
                modifier = Modifier.padding(top = 17.dp),
            )
        }

        Spacer(Modifier.height(26.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            MinimalPillButton(
                text = when {
                    countdown.running -> "暂停"
                    countdown.remainingMs in 1 until countdown.durationMs -> "继续"
                    else -> "开始"
                },
                onClick = { if (countdown.running) onPause() else onStart() },
                primary = true,
            )
            MinimalPillButton(text = "重置", onClick = onReset)
        }
    }
}

@Composable
private fun StopwatchPane(
    state: ToolsUiState,
    onStart: () -> Unit,
    onPause: () -> Unit,
    onLap: () -> Unit,
    onReset: () -> Unit,
) {
    val stopwatch = state.stopwatch
    val compact = LocalCompactLayout.current
    Column(
        modifier = Modifier.fillMaxSize(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Spacer(Modifier.height(10.dp))
        Text(
            text = formatStopwatch(stopwatch.elapsedMs),
            fontSize = if (compact) 52.sp else 78.sp,
            fontWeight = FontWeight.Light,
            color = Color.White,
            style = LocalTimerTextStyle,
        )
        Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            MinimalPillButton(
                text = if (stopwatch.running) "暂停" else "开始",
                onClick = { if (stopwatch.running) onPause() else onStart() },
                primary = true,
            )
            MinimalPillButton(text = "计次", onClick = onLap, enabled = stopwatch.running)
            MinimalPillButton(text = "清空", onClick = onReset)
        }

        if (stopwatch.laps.isNotEmpty()) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(1.dp)
                    .background(Color.White.copy(alpha = 0.06f)),
            )
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f)
                    .verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                stopwatch.laps.asReversed().take(20).forEach { lap ->
                    Row(modifier = Modifier.fillMaxWidth()) {
                        Text(
                            text = "第 ${lap.index} 次",
                            fontSize = 12.sp,
                            color = Color.White.copy(alpha = 0.42f),
                            modifier = Modifier.weight(1f),
                        )
                        Text(
                            text = formatStopwatch(lap.splitMs),
                            fontSize = 12.sp,
                            color = Color.White.copy(alpha = 0.82f),
                            style = LocalTimerTextStyle,
                            modifier = Modifier.width(110.dp),
                        )
                        Text(
                            text = formatStopwatch(lap.totalMs),
                            fontSize = 12.sp,
                            color = Color.White.copy(alpha = 0.42f),
                            style = LocalTimerTextStyle,
                            modifier = Modifier.width(120.dp),
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun WaterPane(
    state: ToolsUiState,
    onEnabled: (Boolean) -> Unit,
    onPaused: (Boolean) -> Unit,
    onInterval: (Int) -> Unit,
    onQuiet: (Int, Int) -> Unit,
    onCheckIn: () -> Unit,
    onRemindNow: () -> Unit,
) {
    val settings = state.settings
    val quietPreset = quietPresetLabel(settings.waterQuietStartMinutes, settings.waterQuietEndMinutes)
    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(18.dp),
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = when {
                        !settings.waterEnabled -> "提醒已关闭"
                        settings.waterPaused -> "提醒已暂停"
                        else -> "下次提醒 ${formatClock(state.waterNextAtMs)}"
                    },
                    fontSize = 18.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = Color.White,
                )
                Text(
                    text = "今日喝水 ${settings.waterCount} 次",
                    fontSize = 12.sp,
                    color = Color.White.copy(alpha = 0.38f),
                )
            }
            MinimalPillButton(text = "立即提醒", onClick = onRemindNow)
            MinimalPillButton(text = "打卡", onClick = onCheckIn, primary = true)
        }

        SettingRow(title = "启用提醒") {
            MinimalSwitch(checked = settings.waterEnabled, onCheckedChange = onEnabled)
        }
        SettingRow(title = "暂停提醒") {
            MinimalSwitch(
                checked = settings.waterPaused,
                onCheckedChange = onPaused,
                enabled = settings.waterEnabled,
            )
        }

        Text(
            text = "提醒间隔",
            fontSize = 11.sp,
            letterSpacing = 0.12.em,
            color = Color.White.copy(alpha = 0.4f),
        )
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            listOf(30, 60, 90, 120).forEach { minutes ->
                MinimalChip(
                    text = "$minutes 分",
                    selected = settings.waterIntervalMinutes == minutes,
                    onClick = { onInterval(minutes) },
                )
            }
        }

        Text(
            text = "免打扰时段",
            fontSize = 11.sp,
            letterSpacing = 0.12.em,
            color = Color.White.copy(alpha = 0.4f),
        )
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            listOf(
                Triple("22–08", 22 * 60, 8 * 60),
                Triple("23–07", 23 * 60, 7 * 60),
                Triple("关闭", 0, 0),
            ).forEach { (label, start, end) ->
                MinimalChip(
                    text = label,
                    selected = quietPreset == label,
                    onClick = { onQuiet(start, end) },
                )
            }
        }
    }
}

@Composable
private fun SettingRow(title: String, control: @Composable () -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = title,
            fontSize = 14.sp,
            color = Color.White.copy(alpha = 0.9f),
            modifier = Modifier.weight(1f),
        )
        control()
    }
}

private val LocalTimerTextStyle = androidx.compose.ui.text.TextStyle(
    fontFeatureSettings = "tnum",
)

private fun activeTab(state: ToolsUiState): ToolTab? = when {
    state.pomodoro.running -> ToolTab.POMODORO
    state.countdown.running -> ToolTab.COUNTDOWN
    state.stopwatch.running -> ToolTab.STOPWATCH
    else -> null
}

private fun quietPresetLabel(start: Int, end: Int): String = when {
    start == 22 * 60 && end == 8 * 60 -> "22–08"
    start == 23 * 60 && end == 7 * 60 -> "23–07"
    start == 0 && end == 0 -> "关闭"
    else -> ""
}

internal fun formatDuration(ms: Long): String {
    val totalSeconds = ((ms.coerceAtLeast(0) + 999) / 1000)
    val hours = totalSeconds / 3600
    val minutes = (totalSeconds % 3600) / 60
    val seconds = totalSeconds % 60
    return if (hours > 0) {
        String.format(Locale.ROOT, "%d:%02d:%02d", hours, minutes, seconds)
    } else {
        String.format(Locale.ROOT, "%02d:%02d", minutes, seconds)
    }
}

internal fun formatStopwatch(ms: Long): String {
    val value = ms.coerceAtLeast(0)
    val totalSeconds = value / 1000
    val hours = totalSeconds / 3600
    val minutes = (totalSeconds % 3600) / 60
    val seconds = totalSeconds % 60
    val centis = (value % 1000) / 10
    return if (hours > 0) {
        String.format(Locale.ROOT, "%d:%02d:%02d.%02d", hours, minutes, seconds, centis)
    } else {
        String.format(Locale.ROOT, "%02d:%02d.%02d", minutes, seconds, centis)
    }
}

private fun formatClock(epochMs: Long): String {
    if (epochMs <= 0) return "—"
    return Instant.ofEpochMilli(epochMs)
        .atZone(ZoneId.systemDefault())
        .format(DateTimeFormatter.ofPattern("HH:mm"))
}
