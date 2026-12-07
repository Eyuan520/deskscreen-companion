package com.deskscreen.companion.ui.mirror

import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.mirror.MirrorClient
import com.deskscreen.companion.mirror.MirrorMode
import com.deskscreen.companion.mirror.MirrorProtocol
import com.deskscreen.companion.mirror.MirrorStatus
import com.deskscreen.companion.ui.components.MinimalChip
import com.deskscreen.companion.ui.components.MinimalPillButton
import com.deskscreen.companion.ui.components.liquidGlass
import kotlin.math.abs

private const val SCROLL_STEP_PX = 60f

/**
 * 平板副屏：全屏渲染 PC 画面，并把单指触控与双指滑动回传为鼠标操作。
 * 支持镜像主屏与扩展桌面两种模式；副屏是独立页面，不影响主舞台五态状态机。
 */
@Composable
fun MirrorScreen(
    host: String,
    port: Int,
    clockOffsetMs: Long,
    onExit: () -> Unit,
) {
    val context = LocalContext.current
    val modeStore = remember { MirrorModeStore(context) }
    var mode by remember { mutableStateOf(modeStore.load()) }
    val scope = rememberCoroutineScope()
    val metrics = context.resources.displayMetrics
    val client = remember {
        MirrorClient(
            host = host,
            port = port,
            clockOffsetMs = clockOffsetMs,
            scope = scope,
            initialMode = mode,
            requestWidth = metrics.widthPixels,
            requestHeight = metrics.heightPixels,
        )
    }
    val state by client.state.collectAsStateWithLifecycle()
    var surfaceReady by remember { mutableStateOf(false) }
    var showControls by remember { mutableStateOf(true) }

    DisposableEffect(client) {
        onDispose { client.stop() }
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .pointerInput(client) {
                val width = size.width.toFloat().coerceAtLeast(1f)
                val height = size.height.toFloat().coerceAtLeast(1f)
                awaitEachGesture {
                    // 只把落在画面上的触摸回传给电脑；模式切换、返回等控件自行消费，避免误点 PC。
                    val down = awaitFirstDown(requireUnconsumed = true)
                    client.sendTouch(MirrorProtocol.ACTION_DOWN, down.position.x / width, down.position.y / height)
                    down.consume()
                    var lastY = down.position.y
                    var moved = false
                    var scrollAcc = 0f
                    while (true) {
                        val event = awaitPointerEvent()
                        val pressed = event.changes.filter { it.pressed }
                        if (pressed.isEmpty()) {
                            break
                        }

                        if (pressed.size >= 2) {
                            val y = (pressed[0].position.y + pressed[1].position.y) / 2f
                            scrollAcc += lastY - y
                            val steps = (scrollAcc / SCROLL_STEP_PX).toInt()
                            if (steps != 0) {
                                client.sendScroll(steps)
                                scrollAcc -= steps * SCROLL_STEP_PX
                            }

                            lastY = y
                            moved = true
                            pressed.forEach { it.consume() }
                        } else {
                            val change = pressed.first()
                            client.sendTouch(
                                MirrorProtocol.ACTION_MOVE,
                                change.position.x / width,
                                change.position.y / height,
                            )
                            if (abs(change.position.y - down.position.y) > 12f ||
                                abs(change.position.x - down.position.x) > 12f
                            ) {
                                moved = true
                            }

                            lastY = change.position.y
                            change.consume()
                        }
                    }

                    client.sendTouch(MirrorProtocol.ACTION_UP, down.position.x / width, down.position.y / height)
                    if (!moved) {
                        // 轻点屏幕切换状态栏与返回按钮的显隐。
                        showControls = !showControls
                    }
                }
            },
    ) {
        AndroidView(
            modifier = Modifier.fillMaxSize(),
            factory = { context ->
                MirrorSurfaceView(
                    context = context,
                    onSurfaceReady = { surface ->
                        surfaceReady = true
                        client.start(surface)
                    },
                    onSurfaceDestroyed = {
                        surfaceReady = false
                        // 只释放解码器，保持镜像连接，避免 Surface 重建导致反复握手。
                        client.detachSurface()
                    },
                )
            },
        )

        if (state.status != MirrorStatus.STREAMING || showControls) {
            MirrorOverlay(
                status = state.status,
                error = state.error,
                width = state.width,
                height = state.height,
                fps = state.fps,
                bitrateKbps = state.bitrateKbps,
                latencyMs = state.latencyMs,
                mode = mode,
                onModeChange = { requested ->
                    if (requested != mode) {
                        mode = requested
                        modeStore.save(requested)
                        showControls = true
                        client.setMode(requested)
                    }
                },
                onRetry = { client.retry() },
                onExit = onExit,
            )
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun MirrorOverlay(
    status: MirrorStatus,
    error: String?,
    width: Int,
    height: Int,
    fps: Double,
    bitrateKbps: Int,
    latencyMs: Long,
    mode: MirrorMode,
    onModeChange: (MirrorMode) -> Unit,
    onRetry: () -> Unit,
    onExit: () -> Unit,
) {
    Box(modifier = Modifier.fillMaxSize().safeDrawingPadding()) {
        Row(
            modifier = Modifier
                .align(Alignment.TopStart)
                .padding(20.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            MinimalChip(
                text = "镜像",
                selected = mode == MirrorMode.MIRROR,
                onClick = { onModeChange(MirrorMode.MIRROR) },
            )
            MinimalChip(
                text = "扩展",
                selected = mode == MirrorMode.EXTENDED,
                onClick = { onModeChange(MirrorMode.EXTENDED) },
            )
        }

        MinimalPillButton(
            text = "返回",
            onClick = onExit,
            modifier = Modifier
                .align(Alignment.TopEnd)
                .padding(20.dp),
        )

        val summary = when (status) {
            MirrorStatus.IDLE -> "正在准备副屏…"
            MirrorStatus.CONNECTING -> "正在连接电脑…"
            MirrorStatus.WAITING_STREAM -> "等待画面…"
            MirrorStatus.STREAMING -> null
            MirrorStatus.ERROR -> error ?: "副屏不可用"
            MirrorStatus.BLOCKED -> error ?: "扩展屏不可用"
        }

        if (summary != null) {
            Box(
                modifier = Modifier
                    .align(Alignment.Center)
                    .liquidGlass(RoundedCornerShape(20.dp), darken = 0.72f, elevation = 12.dp)
                    .padding(horizontal = 22.dp, vertical = 16.dp),
            ) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Text(
                        text = summary,
                        fontSize = 15.sp,
                        fontWeight = FontWeight.Medium,
                        color = Color.White,
                    )
                    if (status == MirrorStatus.ERROR) {
                        Spacer(Modifier.height(10.dp))
                        Text(
                            text = "请确认电脑伴侣程序正在运行，且平板已通过 USB 连接。",
                            fontSize = 11.sp,
                            color = Color.White.copy(alpha = 0.45f),
                        )
                    } else if (status == MirrorStatus.BLOCKED) {
                        Spacer(Modifier.height(10.dp))
                        Text(
                            text = "在电脑的「桌面伴侣」窗口点击「安装扩展屏驱动」，完成后点重试。",
                            fontSize = 11.sp,
                            color = Color.White.copy(alpha = 0.45f),
                        )
                        Spacer(Modifier.height(14.dp))
                        MinimalPillButton(text = "重试", onClick = onRetry)
                    }
                }
            }
        }

        if (status == MirrorStatus.STREAMING) {
            FlowRow(
                modifier = Modifier
                    .align(Alignment.BottomStart)
                    .padding(20.dp)
                    .liquidGlass(RoundedCornerShape(percent = 50), darken = 0.55f)
                    .padding(horizontal = 14.dp, vertical = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                MirrorStat("${width}×${height}")
                MirrorStat("${fps.toInt()} fps")
                MirrorStat("${bitrateKbps / 1000.0} Mbps")
                if (latencyMs > 0) {
                    MirrorStat("${latencyMs} ms")
                }
            }
        }
    }
}

@Composable
private fun MirrorStat(text: String) {
    Text(
        text = text,
        fontSize = 11.sp,
        color = Color.White.copy(alpha = 0.68f),
    )
}

/** 记住上次使用的副屏模式，默认镜像主屏。 */
private class MirrorModeStore(context: android.content.Context) {
    private val preferences =
        context.getSharedPreferences("mirror_settings", android.content.Context.MODE_PRIVATE)

    fun load(): MirrorMode {
        val stored = preferences.getString(KEY_MODE, null)
        return MirrorMode.entries.firstOrNull { it.name == stored } ?: MirrorMode.MIRROR
    }

    fun save(mode: MirrorMode) {
        preferences.edit().putString(KEY_MODE, mode.name).apply()
    }

    private companion object {
        const val KEY_MODE = "mode"
    }
}

/**
 * SurfaceView 承载硬解画面。触摸映射为归一化坐标回传 PC，
 * 双指上下滑动映射为滚轮。
 */
private class MirrorSurfaceView(
    context: android.content.Context,
    private val onSurfaceReady: (android.view.Surface) -> Unit,
    private val onSurfaceDestroyed: () -> Unit,
) : SurfaceView(context), SurfaceHolder.Callback {

    init {
        holder.addCallback(this)
        isFocusable = false
    }

    override fun surfaceCreated(holder: SurfaceHolder) {
        onSurfaceReady(holder.surface)
    }

    override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) = Unit

    override fun surfaceDestroyed(holder: SurfaceHolder) {
        onSurfaceDestroyed()
    }
}
