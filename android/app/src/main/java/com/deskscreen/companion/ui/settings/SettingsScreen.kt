package com.deskscreen.companion.ui.settings

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.core.content.ContextCompat
import com.deskscreen.companion.BuildConfig
import com.deskscreen.companion.connection.ConnectionUiState
import com.deskscreen.companion.ui.FluidDrawer
import com.deskscreen.companion.ui.LocalCompactLayout
import com.deskscreen.companion.ui.components.MinimalChip
import com.deskscreen.companion.ui.components.MinimalCloseButton
import com.deskscreen.companion.ui.components.MinimalPillButton
import com.deskscreen.companion.ui.components.MinimalSection
import com.deskscreen.companion.ui.components.MinimalSwitch
import com.deskscreen.companion.ui.components.MinimalToggleRow
import com.deskscreen.companion.ui.components.liquidGlass
import com.deskscreen.companion.ui.help.HelpDialog
import com.deskscreen.companion.ui.local.ToolsUiState
import com.deskscreen.companion.weather.WeatherUiState
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter

private val BrightnessOptions = listOf("跟随系统", "低", "中", "高")
private val ScreenTimeoutLabels = listOf("跟随系统", "5 分钟", "15 分钟", "30 分钟", "常亮")
private val ScreenTimeoutValues = listOf(0, 5, 15, 30, -1)
private val FontScaleOptions = listOf("标准", "大", "特大")
private const val FeedbackEmail = "3066680645@qq.com"

@Composable
fun SettingsLayer(
    open: Boolean,
    originIndex: Int,
    onClose: () -> Unit,
    connectionState: ConnectionUiState,
    weather: WeatherUiState,
    tools: ToolsUiState,
    onOpenConnectionDetails: () -> Unit,
    onOpenGuide: () -> Unit,
    onAutoConnectChange: (Boolean) -> Unit,
    onRefreshWeather: () -> Unit,
    onRequestLocation: () -> Unit,
    onNightDim: (Boolean) -> Unit,
    onKeepScreenOn: (Boolean) -> Unit,
    onSharedBackdropChange: (Boolean) -> Unit,
    onMusicClockChange: (Boolean) -> Unit,
    onReminderSound: (Boolean) -> Unit,
    onReminderVibration: (Boolean) -> Unit,
    onSystemNotification: (Boolean) -> Unit,
    onBurnInGuard: (Boolean) -> Unit,
    onBrightnessLevel: (Int) -> Unit,
    onScreenTimeout: (Int) -> Unit,
    onFontScale: (Int) -> Unit,
    backdrop: (@Composable () -> Unit)? = null,
) {
    FluidDrawer(
        open = open,
        originIndex = originIndex,
        onClose = onClose,
        backdrop = backdrop,
    ) {
        SettingsPanel(
            open = open,
            connectionState = connectionState,
            weather = weather,
            tools = tools,
            onClose = onClose,
            onOpenConnectionDetails = onOpenConnectionDetails,
            onOpenGuide = onOpenGuide,
            onAutoConnectChange = onAutoConnectChange,
            onRefreshWeather = onRefreshWeather,
            onRequestLocation = onRequestLocation,
            onNightDim = onNightDim,
            onKeepScreenOn = onKeepScreenOn,
            onSharedBackdropChange = onSharedBackdropChange,
            onMusicClockChange = onMusicClockChange,
            onReminderSound = onReminderSound,
            onReminderVibration = onReminderVibration,
            onSystemNotification = onSystemNotification,
            onBurnInGuard = onBurnInGuard,
            onBrightnessLevel = onBrightnessLevel,
            onScreenTimeout = onScreenTimeout,
            onFontScale = onFontScale,
        )
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun SettingsPanel(
    open: Boolean,
    connectionState: ConnectionUiState,
    weather: WeatherUiState,
    tools: ToolsUiState,
    onClose: () -> Unit,
    onOpenConnectionDetails: () -> Unit,
    onOpenGuide: () -> Unit,
    onAutoConnectChange: (Boolean) -> Unit,
    onRefreshWeather: () -> Unit,
    onRequestLocation: () -> Unit,
    onNightDim: (Boolean) -> Unit,
    onKeepScreenOn: (Boolean) -> Unit,
    onSharedBackdropChange: (Boolean) -> Unit,
    onMusicClockChange: (Boolean) -> Unit,
    onReminderSound: (Boolean) -> Unit,
    onReminderVibration: (Boolean) -> Unit,
    onSystemNotification: (Boolean) -> Unit,
    onBurnInGuard: (Boolean) -> Unit,
    onBrightnessLevel: (Int) -> Unit,
    onScreenTimeout: (Int) -> Unit,
    onFontScale: (Int) -> Unit,
) {
    val context = LocalContext.current
    val powerManager = remember(context) { context.getSystemService(PowerManager::class.java) }
    var notificationsGranted by remember { mutableStateOf(hasNotificationPermission(context)) }
    var batteryUnrestricted by remember {
        mutableStateOf(isBatteryUnrestricted(powerManager, context))
    }
    var showHelp by rememberSaveable { mutableStateOf(false) }
    var showFeedback by rememberSaveable { mutableStateOf(false) }
    val notificationLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted -> notificationsGranted = granted }

    LaunchedEffect(open) {
        notificationsGranted = hasNotificationPermission(context)
        batteryUnrestricted = isBatteryUnrestricted(powerManager, context)
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(
                horizontal = if (LocalCompactLayout.current) 20.dp else 32.dp,
                vertical = 24.dp,
            ),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = "设置",
                fontSize = 22.sp,
                fontWeight = FontWeight.SemiBold,
                color = Color.White,
            )
            Spacer(Modifier.weight(1f))
            MinimalCloseButton(onClick = onClose)
        }

        Spacer(Modifier.height(18.dp))

        Column(
            modifier = Modifier
                .fillMaxWidth()
                .weight(1f)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(18.dp),
        ) {
            MinimalSection(title = "连接与设备") {
                LabeledValueRow("当前状态", connectionState.status.label)
                LabeledValueRow("目标", connectionState.settings.endpoint)
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = "自动连接",
                        fontSize = 14.sp,
                        color = Color.White.copy(alpha = 0.9f),
                        modifier = Modifier.weight(1f),
                    )
                    MinimalSwitch(
                        checked = connectionState.settings.autoConnect,
                        onCheckedChange = onAutoConnectChange,
                    )
                }
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    MinimalPillButton(text = "连接详情与诊断", onClick = onOpenConnectionDetails)
                    MinimalPillButton(text = "连接引导", onClick = onOpenGuide)
                }
            }

            MinimalSection(title = "提醒") {
                MinimalToggleRow(
                    title = "系统通知",
                    description = "息屏或后台时用系统通知提醒",
                    checked = tools.settings.systemNotificationEnabled,
                    onCheckedChange = onSystemNotification,
                )
                if (!notificationsGranted) {
                    MinimalPillButton(
                        text = "授权通知",
                        onClick = {
                            notificationLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                        },
                        primary = true,
                    )
                }
                MinimalToggleRow(
                    title = "提示音",
                    description = "提醒时播放系统提示音",
                    checked = tools.settings.reminderSoundEnabled,
                    onCheckedChange = onReminderSound,
                )
                MinimalToggleRow(
                    title = "振动",
                    description = "提醒时振动",
                    checked = tools.settings.reminderVibrationEnabled,
                    onCheckedChange = onReminderVibration,
                )
            }

            MinimalSection(title = "天气") {
                Text(
                    text = weatherStatusText(weather),
                    fontSize = 13.sp,
                    color = Color.White.copy(alpha = 0.82f),
                )
                Text(
                    text = "使用平板定位获取当前城市天气，失败时保留最近缓存",
                    fontSize = 11.sp,
                    color = Color.White.copy(alpha = 0.38f),
                )
                if (weather.needsLocationPermission) {
                    MinimalPillButton(
                        text = "允许定位",
                        onClick = onRequestLocation,
                        primary = true,
                    )
                } else {
                    MinimalPillButton(
                        text = if (weather.loading) "正在定位…" else "重新定位",
                        onClick = onRefreshWeather,
                        enabled = !weather.loading,
                    )
                }
            }

            MinimalSection(title = "显示") {
                MinimalToggleRow(
                    title = "共用播放背景",
                    description = "时钟与连接页使用播放页封面背景",
                    checked = tools.settings.sharedBackdropEnabled,
                    onCheckedChange = onSharedBackdropChange,
                )
                MinimalToggleRow(
                    title = "音乐页时间",
                    description = "播放页顶部显示当前时间",
                    checked = tools.settings.musicClockEnabled,
                    onCheckedChange = onMusicClockChange,
                )
                MinimalToggleRow(
                    title = "夜间降低亮度",
                    description = "22:00 至 07:00 自动压暗主舞台",
                    checked = tools.settings.nightDimEnabled,
                    onCheckedChange = onNightDim,
                )
                MinimalToggleRow(
                    title = "专注时保持亮屏",
                    description = "番茄钟专注期间不自动息屏",
                    checked = tools.settings.keepScreenOnDuringFocus,
                    onCheckedChange = onKeepScreenOn,
                )
                MinimalToggleRow(
                    title = "防烧屏",
                    description = "空闲时轻微移动画面",
                    checked = tools.settings.burnInGuardEnabled,
                    onCheckedChange = onBurnInGuard,
                )
                OptionRow(
                    label = "亮度",
                    labels = BrightnessOptions,
                    values = List(BrightnessOptions.size) { it },
                    selected = tools.settings.brightnessLevel,
                    onSelect = onBrightnessLevel,
                )
                OptionRow(
                    label = "自动息屏",
                    labels = ScreenTimeoutLabels,
                    values = ScreenTimeoutValues,
                    selected = tools.settings.screenTimeoutMinutes,
                    onSelect = onScreenTimeout,
                )
                OptionRow(
                    label = "字号",
                    labels = FontScaleOptions,
                    values = List(FontScaleOptions.size) { it },
                    selected = tools.settings.fontScaleLevel,
                    onSelect = onFontScale,
                )
            }

            MinimalSection(title = "后台") {
                if (batteryUnrestricted) {
                    Text(
                        text = "已允许后台运行",
                        fontSize = 13.sp,
                        color = Color.White.copy(alpha = 0.82f),
                    )
                } else {
                    MinimalPillButton(
                        text = "允许后台运行",
                        onClick = { openBatteryOptimizationSettings(context) },
                    )
                }
            }

            MinimalSection(title = "帮助与反馈") {
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    MinimalPillButton(
                        text = "常见问题",
                        onClick = { showHelp = true },
                    )
                    MinimalPillButton(
                        text = "反馈",
                        onClick = { showFeedback = true },
                    )
                }
            }
        }
    }

    if (showHelp) {
        HelpDialog(onDismiss = { showHelp = false })
    }

    if (showFeedback) {
        FeedbackDialog(
            onCopy = { copyFeedbackEmail(context) },
            onSend = { sendFeedbackEmail(context) },
            onDismiss = { showFeedback = false },
        )
    }
}

/** 反馈面板：展示邮箱，提供复制与发送两个明确动作，避免误入未配置的邮件引导页。 */
@Composable
private fun FeedbackDialog(
    onCopy: () -> Unit,
    onSend: () -> Unit,
    onDismiss: () -> Unit,
) {
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Box(
            modifier = Modifier
                .padding(24.dp)
                .widthIn(max = 420.dp)
                .liquidGlass(
                    shape = RoundedCornerShape(24.dp),
                    darken = 0.86f,
                    elevation = 24.dp,
                )
                .padding(24.dp),
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(16.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = "反馈",
                        style = MaterialTheme.typography.headlineSmall,
                        fontWeight = FontWeight.SemiBold,
                        color = Color.White,
                    )
                    Spacer(Modifier.weight(1f))
                    MinimalCloseButton(onClick = onDismiss)
                }
                Text(
                    text = FeedbackEmail,
                    fontSize = 16.sp,
                    fontWeight = FontWeight.Medium,
                    color = Color.White.copy(alpha = 0.9f),
                )
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    MinimalPillButton(text = "复制邮箱", onClick = onCopy)
                    MinimalPillButton(text = "发送邮件", onClick = onSend)
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun OptionRow(
    label: String,
    labels: List<String>,
    values: List<Int>,
    selected: Int,
    onSelect: (Int) -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            text = label,
            fontSize = 14.sp,
            color = Color.White.copy(alpha = 0.9f),
        )
        FlowRow(
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            labels.forEachIndexed { index, text ->
                MinimalChip(
                    text = text,
                    selected = values[index] == selected,
                    onClick = { onSelect(values[index]) },
                )
            }
        }
    }
}

@Composable
private fun LabeledValueRow(label: String, value: String) {
    Row(modifier = Modifier.fillMaxWidth()) {
        Text(
            text = label,
            fontSize = 12.sp,
            color = Color.White.copy(alpha = 0.42f),
            modifier = Modifier.width(88.dp),
        )
        Text(
            text = value,
            fontSize = 13.sp,
            color = Color.White.copy(alpha = 0.85f),
        )
    }
}

private fun hasNotificationPermission(context: Context): Boolean =
    ContextCompat.checkSelfPermission(
        context,
        Manifest.permission.POST_NOTIFICATIONS,
    ) == PackageManager.PERMISSION_GRANTED

private fun isBatteryUnrestricted(powerManager: PowerManager?, context: Context): Boolean =
    powerManager?.isIgnoringBatteryOptimizations(context.packageName) == true

private fun openBatteryOptimizationSettings(context: Context) {
    val request = Intent(
        Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
        Uri.parse("package:${context.packageName}"),
    )
    val fallback = Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)
    runCatching { context.startActivity(request) }
        .onFailure { runCatching { context.startActivity(fallback) } }
}

/** 把反馈邮箱复制到剪贴板。 */
private fun copyFeedbackEmail(context: Context) {
    context.getSystemService(ClipboardManager::class.java)
        ?.setPrimaryClip(ClipData.newPlainText("反馈邮箱", FeedbackEmail))
    Toast.makeText(context, "反馈邮箱已复制", Toast.LENGTH_SHORT).show()
}

/** 打开邮件客户端撰写反馈；没有邮件应用时退回复制地址。 */
private fun sendFeedbackEmail(context: Context) {
    val intent = Intent(Intent.ACTION_SENDTO, Uri.parse("mailto:$FeedbackEmail")).apply {
        putExtra(Intent.EXTRA_SUBJECT, "桌面伴侣反馈")
        putExtra(
            Intent.EXTRA_TEXT,
            "\n\n---\n版本：${BuildConfig.VERSION_NAME}\n设备：${Build.MODEL}\nAndroid：${Build.VERSION.RELEASE}",
        )
    }
    runCatching { context.startActivity(intent) }
        .onFailure { copyFeedbackEmail(context) }
}

private fun weatherStatusText(weather: WeatherUiState): String {
    val snapshot = weather.snapshot
    return when {
        snapshot == null && weather.loading -> "正在定位并获取天气…"
        snapshot == null && weather.needsLocationPermission -> "需要定位权限"
        snapshot == null && weather.error != null -> weather.error
        snapshot != null -> {
            val update = Instant.ofEpochMilli(snapshot.fetchedAtMs)
                .atZone(ZoneId.systemDefault())
                .format(DateTimeFormatter.ofPattern("HH:mm"))
            buildString {
                append("${snapshot.city} · ${snapshot.weatherText} ${snapshot.temperatureC}° · 更新 $update")
                if (weather.error != null) append(" · ${weather.error}")
            }
        }

        else -> "尚未获取天气"
    }
}
