package com.deskscreen.companion.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.connection.ConnectionPhase
import com.deskscreen.companion.connection.ConnectionSettings
import com.deskscreen.companion.connection.ConnectionUiState
import com.deskscreen.companion.connection.DiagnosticEntry
import com.deskscreen.companion.connection.DiagnosticLevel
import com.deskscreen.companion.connection.TabletStatus
import com.deskscreen.companion.ui.components.MinimalPillButton
import com.deskscreen.companion.ui.components.MinimalSwitch
import com.deskscreen.companion.ui.components.MinimalTextField
import com.deskscreen.companion.ui.components.liquidGlass
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter

@Composable
fun ConnectionScreen(
    viewModel: ConnectionViewModel,
    transparentBackground: Boolean = false,
) {
    val state by viewModel.state.collectAsStateWithLifecycle()
    ConnectionScreenContent(
        state = state,
        onApplySettings = viewModel::applySettings,
        onAutoConnectChange = viewModel::setAutoConnect,
        transparentBackground = transparentBackground,
    )
}

@Composable
private fun ConnectionScreenContent(
    state: ConnectionUiState,
    onApplySettings: (String, String) -> Boolean,
    onAutoConnectChange: (Boolean) -> Unit,
    transparentBackground: Boolean,
) {
    var hostInput by remember(state.settings.host) {
        mutableStateOf(state.settings.host)
    }
    var portInput by remember(state.settings.port) {
        mutableStateOf(state.settings.port.toString())
    }
    var settingsError by remember { mutableStateOf(false) }

    val hostError = when {
        hostInput.isBlank() -> "主机不能为空"
        !ConnectionSettings.isLoopbackHost(hostInput) -> "仅支持 127.0.0.1 或 localhost"
        else -> null
    }
    val portNumber = portInput.toIntOrNull()
    val portError = when {
        portNumber == null -> "端口必须是数字"
        portNumber !in 1..65535 -> "端口范围为 1–65535"
        else -> null
    }

    BoxWithConstraints(
        modifier = Modifier
            .fillMaxSize()
            .background(
                if (transparentBackground) {
                    Color.Black.copy(alpha = 0.30f)
                } else {
                    Color(0xFF07090D)
                },
            )
            .safeDrawingPadding(),
    ) {
        val useWideLayout = maxWidth >= 760.dp
        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(24.dp),
            verticalArrangement = Arrangement.spacedBy(20.dp),
        ) {
            Header()
            if (useWideLayout) {
                Row(horizontalArrangement = Arrangement.spacedBy(20.dp)) {
                    Column(
                        modifier = Modifier.weight(1.2f),
                        verticalArrangement = Arrangement.spacedBy(20.dp),
                    ) {
                        StatusPanel(state)
                        DetailsPanel(state)
                        LastEventPanel(state)
                    }
                    Column(
                        modifier = Modifier.weight(1f),
                        verticalArrangement = Arrangement.spacedBy(20.dp),
                    ) {
                        SettingsPanel(
                            state = state,
                            hostInput = hostInput,
                            portInput = portInput,
                            hostError = hostError,
                            portError = portError,
                            settingsError = settingsError,
                            onHostChange = {
                                hostInput = it
                                settingsError = false
                            },
                            onPortChange = {
                                portInput = it
                                settingsError = false
                            },
                            onApply = {
                                settingsError = !onApplySettings(hostInput, portInput)
                            },
                            onAutoConnectChange = onAutoConnectChange,
                        )
                        DiagnosticsPanel(state.diagnostics)
                    }
                }
            } else {
                StatusPanel(state)
                DetailsPanel(state)
                LastEventPanel(state)
                SettingsPanel(
                    state = state,
                    hostInput = hostInput,
                    portInput = portInput,
                    hostError = hostError,
                    portError = portError,
                    settingsError = settingsError,
                    onHostChange = {
                        hostInput = it
                        settingsError = false
                    },
                    onPortChange = {
                        portInput = it
                        settingsError = false
                    },
                    onApply = {
                        settingsError = !onApplySettings(hostInput, portInput)
                    },
                    onAutoConnectChange = onAutoConnectChange,
                )
                DiagnosticsPanel(state.diagnostics)
            }
        }
    }
}

@Composable
private fun Header() {
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(
            text = "桌面伴侣",
            fontSize = 22.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color.White,
        )
        Text(
            text = "Android · 连接状态 · 通信协议 v1",
            fontSize = 11.sp,
            color = Color.White.copy(alpha = 0.38f),
        )
    }
}

@Composable
private fun StatusPanel(state: ConnectionUiState) {
    val statusColor = when (state.status) {
        TabletStatus.DISCONNECTED -> Color(0xFF9FB3C8)
        TabletStatus.STANDBY -> Color(0xFF8AB4F8)
        TabletStatus.PLAYING -> Color(0xFF7BD88F)
        TabletStatus.PAUSED -> Color(0xFFF2C94C)
        TabletStatus.DEGRADED -> Color(0xFFEB6B6B)
    }
    Panel {
        Row(
            modifier = Modifier.padding(20.dp),
            horizontalArrangement = Arrangement.spacedBy(14.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(
                modifier = Modifier
                    .size(10.dp)
                    .clip(CircleShape)
                    .background(statusColor),
            )
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(
                    text = "主状态",
                    fontSize = 11.sp,
                    letterSpacing = 0.12.em,
                    color = Color.White.copy(alpha = 0.4f),
                )
                Text(
                    text = state.status.label,
                    fontSize = 24.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = Color.White,
                )
                Text(
                    text = phaseDescription(state),
                    fontSize = 12.sp,
                    color = Color.White.copy(alpha = 0.42f),
                )
            }
        }
    }
}

@Composable
private fun DetailsPanel(state: ConnectionUiState) {
    Panel {
        Column(
            modifier = Modifier.padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            SectionTitle("连接详情")
            DetailRow("通道", "USB / ADB 转发")
            DetailRow("目标", state.settings.endpoint)
            DetailRow("会话", state.sessionId ?: "—")
            DetailRow("协议", "v1")
            DetailRow("快照", state.snapshot?.snapshotId ?: "—")
            DetailRow("事件序号", state.lastSequence.toString())
            DetailRow("最近报文", formatTimestamp(state.lastPacketAt))
            if (state.nextReconnectDelayMs != null) {
                DetailRow("重连退避", "%.1f 秒".format(state.nextReconnectDelayMs / 1000.0))
            }
        }
    }
}

@Composable
private fun LastEventPanel(state: ConnectionUiState) {
    Panel {
        Column(
            modifier = Modifier.padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            SectionTitle("最近事件")
            Text(
                text = state.lastEvent?.description ?: "暂无事件",
                fontSize = 13.sp,
                color = Color.White.copy(alpha = 0.85f),
            )
            Text(
                text = state.lastEvent?.let { formatTimestamp(it.timestamp) } ?: "—",
                fontSize = 10.sp,
                color = Color.White.copy(alpha = 0.38f),
                fontFamily = FontFamily.Monospace,
            )
        }
    }
}

@Composable
private fun SettingsPanel(
    state: ConnectionUiState,
    hostInput: String,
    portInput: String,
    hostError: String?,
    portError: String?,
    settingsError: Boolean,
    onHostChange: (String) -> Unit,
    onPortChange: (String) -> Unit,
    onApply: () -> Unit,
    onAutoConnectChange: (Boolean) -> Unit,
) {
    Panel {
        Column(
            modifier = Modifier.padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            SectionTitle("连接设置")
            MinimalTextField(
                value = hostInput,
                onValueChange = onHostChange,
                label = "主机",
                isError = hostError != null,
                supportingText = hostError,
                modifier = Modifier.fillMaxWidth(),
            )
            MinimalTextField(
                value = portInput,
                onValueChange = onPortChange,
                label = "端口",
                keyboardType = androidx.compose.ui.text.input.KeyboardType.Number,
                isError = portError != null,
                supportingText = portError,
                modifier = Modifier.fillMaxWidth(),
            )
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column {
                    Text(
                        text = "自动连接",
                        fontSize = 14.sp,
                        color = Color.White.copy(alpha = 0.9f),
                    )
                    Text(
                        text = "应用回到前台时自动维护连接",
                        fontSize = 11.sp,
                        color = Color.White.copy(alpha = 0.38f),
                    )
                }
                MinimalSwitch(
                    checked = state.settings.autoConnect,
                    onCheckedChange = onAutoConnectChange,
                )
            }
            if (settingsError) {
                Text(
                    text = "设置无效，请检查主机和端口",
                    fontSize = 11.sp,
                    color = Color(0xFFFF8A8A),
                )
            }
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                MinimalPillButton(
                    text = "应用设置",
                    onClick = onApply,
                    primary = true,
                    enabled = hostError == null && portError == null,
                )
            }
        }
    }
}

@Composable
private fun DiagnosticsPanel(diagnostics: List<DiagnosticEntry>) {
    Panel {
        Column(
            modifier = Modifier.padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            SectionTitle("诊断")
            if (diagnostics.isEmpty()) {
                Text(
                    text = "暂无诊断",
                    fontSize = 12.sp,
                    color = Color.White.copy(alpha = 0.38f),
                )
            } else {
                LazyColumn(
                    modifier = Modifier
                        .fillMaxWidth()
                        .heightIn(max = 220.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    items(diagnostics) { diagnostic ->
                        DiagnosticRow(diagnostic)
                    }
                }
            }
        }
    }
}

@Composable
private fun DiagnosticRow(diagnostic: DiagnosticEntry) {
    val levelColor = when (diagnostic.level) {
        DiagnosticLevel.INFO -> Color.White.copy(alpha = 0.45f)
        DiagnosticLevel.WARN -> Color(0xFFF2C94C)
        DiagnosticLevel.ERROR -> Color(0xFFFF8A8A)
    }
    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Box(
            modifier = Modifier
                .padding(top = 6.dp)
                .size(6.dp)
                .clip(CircleShape)
                .background(levelColor),
        )
        Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                text = diagnostic.message,
                fontSize = 12.sp,
                color = Color.White.copy(alpha = 0.8f),
            )
            Text(
                text = formatTimestamp(diagnostic.timestamp),
                fontSize = 10.sp,
                color = Color.White.copy(alpha = 0.35f),
                fontFamily = FontFamily.Monospace,
            )
        }
    }
}

@Composable
private fun Panel(content: @Composable () -> Unit) {
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .liquidGlass(RoundedCornerShape(24.dp), washAlpha = 0.03f),
    ) {
        content()
    }
}

@Composable
private fun SectionTitle(text: String) {
    Text(
        text = text,
        fontSize = 11.sp,
        letterSpacing = 0.14.em,
        fontWeight = FontWeight.Medium,
        color = Color.White.copy(alpha = 0.42f),
    )
}

@Composable
private fun DetailRow(label: String, value: String) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Text(
            text = label,
            fontSize = 12.sp,
            color = Color.White.copy(alpha = 0.42f),
            modifier = Modifier.widthIn(min = 76.dp),
        )
        Text(
            text = value,
            fontSize = 12.sp,
            color = Color.White.copy(alpha = 0.85f),
            fontFamily = FontFamily.Monospace,
        )
    }
}

private fun phaseDescription(state: ConnectionUiState): String = when (state.phase) {
    ConnectionPhase.IDLE ->
        if (state.settings.autoConnect) "等待连接" else "自动连接已关闭"

    ConnectionPhase.CONNECTING -> "正在连接（内部状态）"
    ConnectionPhase.HANDSHAKING -> "正在握手（内部状态）"
    ConnectionPhase.CONNECTED -> "会话在线"
    ConnectionPhase.RECONNECTING -> "连接已断开，等待重连"
}

private fun formatTimestamp(value: String?): String {
    if (value == null) return "—"
    return runCatching {
        Instant.parse(value)
            .atZone(ZoneId.systemDefault())
            .format(DateTimeFormatter.ofPattern("HH:mm:ss"))
    }.getOrElse { value }
}
