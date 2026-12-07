package com.deskscreen.companion.mirror

import android.util.Log
import android.view.Surface
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * 副屏视频客户端。与主连接完全独立：只读取 H.264 帧并交给 [MirrorDecoder] 渲染，
 * 副屏页面关闭即断开连接，PC 侧随之停止采集。
 */
class MirrorClient(
    private val host: String,
    private val port: Int,
    private val clockOffsetMs: Long,
    private val scope: CoroutineScope,
    initialMode: MirrorMode = MirrorMode.MIRROR,
    private val requestWidth: Int = MAX_REQUEST_WIDTH,
    private val requestHeight: Int = MAX_REQUEST_HEIGHT,
) {
    private val _state = MutableStateFlow(MirrorUiState())
    val state: StateFlow<MirrorUiState> = _state.asStateFlow()

    private var mode = initialMode
    private var blocked = false
    private var job: Job? = null
    private var socket: Socket? = null
    private var output: OutputStream? = null
    private val outputLock = Any()
    private val generationLock = Any()
    private var generation = 0L

    private var surface: Surface? = null
    private var decoder: MirrorDecoder? = null
    private var pendingConfig: MirrorCodecConfig? = null
    private var needKeyFrame = true
    private var payloadBuffer: ByteArray = ByteArray(0)

    // 触控与按钮事件发生在主线程，网络写入必须切到 IO 线程，且通过队列保证按下/移动/抬起顺序。
    private val sendQueue = Channel<ByteArray>(Channel.UNLIMITED)
    private var writerJob: Job? = null

    private var framesInWindow = 0L
    private var droppedFrames = 0L
    private var warnedNoConfig = false
    private var warnedNoSurface = false
    private var touchLogCount = 0
    private var writeFailureLogged = false
    private var windowStartMs = 0L
    private var bytesInWindow = 0L
    private var lastLatencyMs = 0L

    fun start(surface: Surface) {
        Log.i(TAG, "启动镜像客户端 connecting=$host:$port surfaceValid=${surface.isValid}")
        this.surface = surface
        if (writerJob == null) {
            writerJob = scope.launch(Dispatchers.IO) { writeLoop() }
        }

        synchronized(generationLock) {
            if (job?.isActive == true) {
                return
            }

            generation += 1
            val current = generation
            job = scope.launch(Dispatchers.IO) { runLoop(current) }
        }
    }

    /**
     * Surface 重建时只释放解码器，保持 TCP 连接与编码参数，
     * 避免 SurfaceView 生命周期抖动导致反复断线重连。
     */
    fun detachSurface() {
        Log.i(TAG, "Surface 已销毁，保留连接等待重建")
        surface = null
        releaseDecoder()
    }

    fun stop() {
        val currentJob: Job?
        val currentSocket: Socket?
        synchronized(generationLock) {
            generation += 1
            currentJob = job
            currentSocket = socket
            job = null
            socket = null
        }

        synchronized(outputLock) {
            output = null
        }
        runCatching { currentSocket?.close() }
        currentJob?.cancel()
        releaseDecoder()
        pendingConfig = null
        blocked = false
        writerJob?.cancel()
        writerJob = null
        while (sendQueue.tryReceive().isSuccess) {
            // 丢弃未发送的触控，避免下次打开页面时补发陈旧点击。
        }
        _state.value = MirrorUiState()
    }

    /** 切换镜像/扩展模式，保持当前 Surface 立即重连。 */
    fun setMode(newMode: MirrorMode) {
        if (mode == newMode) {
            return
        }

        mode = newMode
        blocked = false
        restartInternal()
    }

    /** 用户在电脑端安装驱动或修复后手动重试。 */
    fun retry() {
        if (!blocked) {
            return
        }

        blocked = false
        restartInternal()
    }

    private fun restartInternal() {
        val target = surface ?: run {
            _state.value = MirrorUiState()
            return
        }

        val previousJob: Job?
        val previousSocket: Socket?
        synchronized(generationLock) {
            generation += 1
            previousJob = job
            previousSocket = socket
            job = null
            socket = null
        }

        synchronized(outputLock) {
            output = null
        }
        runCatching { previousSocket?.close() }
        previousJob?.cancel()
        releaseDecoder()
        pendingConfig = null
        warnedNoConfig = false
        warnedNoSurface = false
        while (sendQueue.tryReceive().isSuccess) {
            // 切换模式时丢弃旧会话未发送的触控。
        }
        _state.value = MirrorUiState()
        start(target)
    }

    fun sendTouch(action: Int, x: Float, y: Float) {
        if (touchLogCount < 5) {
            touchLogCount++
            Log.d(TAG, "发送触控 action=$action x=${"%.2f".format(x)} y=${"%.2f".format(y)}")
        }
        write(MirrorProtocol.buildTouch(action, x, y))
    }

    fun sendScroll(delta: Int) {
        write(MirrorProtocol.buildScroll(delta))
    }

    private fun write(data: ByteArray) {
        // 主线程只入队，实际 Socket 写入由 writeLoop 在 IO 线程按顺序完成。
        sendQueue.trySend(data)
    }

    private suspend fun writeLoop() {
        for (data in sendQueue) {
            val stream = synchronized(outputLock) { output } ?: continue
            try {
                synchronized(outputLock) {
                    stream.write(data)
                    stream.flush()
                }
            } catch (error: Exception) {
                if (!writeFailureLogged) {
                    writeFailureLogged = true
                    Log.w(TAG, "发送数据失败", error)
                }
            }
        }
    }

    private suspend fun runLoop(current: Long) {
        var attempt = 0
        while (scope.isActive && isCurrent(current)) {
            publish(MirrorStatus.CONNECTING, error = null)
            val client = Socket()
            try {
                client.connect(InetSocketAddress(host, port), CONNECT_TIMEOUT_MS)
                client.tcpNoDelay = true
                synchronized(generationLock) {
                    if (!isCurrent(current)) {
                        return
                    }

                    socket = client
                }

                val input = client.getInputStream().buffered(READ_BUFFER_SIZE)
                val out = client.getOutputStream()
                synchronized(outputLock) {
                    output = out
                }
                writeFailureLogged = false
                val flags = if (mode == MirrorMode.EXTENDED) MirrorProtocol.FLAG_EXTENDED else 0
                out.write(
                    MirrorProtocol.buildHandshake(
                        requestWidth.coerceAtLeast(1),
                        requestHeight.coerceAtLeast(1),
                        flags,
                    ),
                )
                out.flush()

                publish(MirrorStatus.WAITING_STREAM)
                needKeyFrame = true
                readLoop(input, current)
                attempt = 0
            } catch (error: MirrorBlockedException) {
                if (isCurrent(current)) {
                    Log.w(TAG, "镜像会话被阻止", error)
                    publish(MirrorStatus.BLOCKED, error = error.message)
                }
                return
            } catch (error: Exception) {
                if (!isCurrent(current)) {
                    return
                }

                Log.w(TAG, "镜像会话异常", error)
                publish(MirrorStatus.ERROR, error = describe(error))
            } finally {
                runCatching { client.close() }
                // 旧会话在模式切换后收尾时，不能清理新会话的 Socket、输出流与解码器。
                if (isCurrent(current)) {
                    synchronized(generationLock) {
                        if (socket === client) {
                            socket = null
                        }
                    }
                    synchronized(outputLock) {
                        output = null
                    }
                    releaseDecoder()
                }
            }

            if (!isCurrent(current)) {
                return
            }

            attempt = (attempt + 1).coerceAtMost(3)
            publish(MirrorStatus.CONNECTING)
            delay(RECONNECT_DELAYS_MS[attempt - 1])
        }
    }

    private fun readLoop(input: InputStream, current: Long) {
        while (isCurrent(current)) {
            val type = input.read()
            if (type < 0) {
                throw EOFException("PC 关闭了镜像连接")
            }

            when (type) {
                MirrorProtocol.TYPE_CONFIG -> readConfig(input)
                MirrorProtocol.TYPE_FRAME -> readFrame(input)
                MirrorProtocol.TYPE_ERROR -> readError(input)
                else -> throw IOException("未知的镜像消息类型 0x${type.toString(16)}")
            }
        }
    }

    private fun readConfig(input: InputStream) {
        val head = readExact(input, 8)
        val buffer = ByteBuffer.wrap(head).order(ByteOrder.LITTLE_ENDIAN)
        val width = buffer.getShort(0).toInt() and 0xFFFF
        val height = buffer.getShort(2).toInt() and 0xFFFF
        val spsLength = buffer.getShort(6).toInt() and 0xFFFF
        val sps = readExact(input, spsLength)
        val ppsLengthBytes = readExact(input, 2)
        val ppsLength = ByteBuffer.wrap(ppsLengthBytes).order(ByteOrder.LITTLE_ENDIAN).short.toInt() and 0xFFFF
        val pps = readExact(input, ppsLength)

        pendingConfig = MirrorCodecConfig(width, height, sps, pps)
        needKeyFrame = true
        decoder?.release()
        decoder = null
        Log.i(TAG, "收到编码配置 ${width}x${height} sps=${sps.size} pps=${pps.size}")
        _state.value = _state.value.copy(
            status = MirrorStatus.WAITING_STREAM,
            width = width,
            height = height,
            error = null,
        )
    }

    private fun readFrame(input: InputStream) {
        // 帧头共 18 字节，其中首字节 type 已在读循环中消费，这里读取剩余 17 字节。
        val rest = readExact(input, MirrorProtocol.FRAME_HEADER_SIZE - 1)
        val buffer = ByteBuffer.wrap(rest).order(ByteOrder.LITTLE_ENDIAN)
        val capturedAtMs = buffer.getLong(4)
        val flags = rest[12].toInt() and 0xFF
        val payloadLength = buffer.getInt(13)
        if (payloadLength <= 0 || payloadLength > MAX_FRAME_BYTES) {
            throw IOException("镜像帧长度异常：$payloadLength")
        }

        if (payloadBuffer.size < payloadLength) {
            payloadBuffer = ByteArray(payloadLength)
        }
        readExactInto(input, payloadBuffer, payloadLength)
        val keyFrame = flags and 1 != 0

            val activeDecoder = decoder ?: run {
                val config = pendingConfig ?: run {
                    if (!warnedNoConfig) {
                        warnedNoConfig = true
                        Log.w(TAG, "收到视频帧但尚无编码配置，已丢弃")
                    }
                    return
                }
                val target = surface ?: run {
                    if (!warnedNoSurface) {
                        warnedNoSurface = true
                        Log.w(TAG, "收到视频帧但 Surface 未就绪，已丢弃")
                    }
                    return
                }
                Log.i(TAG, "初始化解码器 ${config.width}x${config.height} sps=${config.sps.size} pps=${config.pps.size}")
                val created = runCatching { MirrorDecoder(target, config) }.getOrElse { error ->
                    Log.w(TAG, "解码器初始化失败", error)
                    publish(MirrorStatus.ERROR, error = "解码器初始化失败：${error.message}")
                    return
                }
                decoder = created
                needKeyFrame = true
                warnedNoConfig = false
                warnedNoSurface = false
                created
            }

            // 等待关键帧，避免解码器从 P 帧中途起播产生花屏。
            if (needKeyFrame && !keyFrame) {
                droppedFrames++
                return
            }

            needKeyFrame = false
            activeDecoder.submit(payloadBuffer, payloadLength, keyFrame)

        framesInWindow++
        bytesInWindow += payloadLength.toLong()
        lastLatencyMs = System.currentTimeMillis() - capturedAtMs + clockOffsetMs
        val now = System.currentTimeMillis()
        if (windowStartMs == 0L) {
            windowStartMs = now
        }

        if (now - windowStartMs >= 1_000) {
            val elapsed = (now - windowStartMs) / 1000.0
            _state.value = _state.value.copy(
                status = MirrorStatus.STREAMING,
                fps = framesInWindow / elapsed,
                bitrateKbps = ((bytesInWindow * 8) / elapsed / 1000).toInt(),
                latencyMs = lastLatencyMs,
                droppedFrames = droppedFrames,
                width = pendingConfig?.width ?: _state.value.width,
                height = pendingConfig?.height ?: _state.value.height,
                error = null,
            )
            framesInWindow = 0
            bytesInWindow = 0
            windowStartMs = now
        } else if (_state.value.status != MirrorStatus.STREAMING) {
            _state.value = _state.value.copy(status = MirrorStatus.STREAMING)
        }
    }

    private fun readError(input: InputStream) {
        val head = readExact(input, 3)
        val code = head[0].toInt() and 0xFF
        val length = ByteBuffer.wrap(head, 1, 2).order(ByteOrder.LITTLE_ENDIAN).short.toInt() and 0xFFFF
        val message = String(readExact(input, length), Charsets.UTF_8)

        // 扩展屏驱动缺失等错误需要用户在电脑端处理，停止自动重连并显示引导。
        if (code == MirrorProtocol.ERROR_VDD_NOT_INSTALLED ||
            code == MirrorProtocol.ERROR_VIRTUAL_DISPLAY_UNAVAILABLE ||
            code == MirrorProtocol.ERROR_EXTENSION_DISABLED
        ) {
            blocked = true
            throw MirrorBlockedException(message)
        }

        publish(MirrorStatus.ERROR, error = "PC 镜像错误 $code：$message")
    }

    private fun publish(status: MirrorStatus, error: String? = null) {
        _state.value = _state.value.copy(status = status, error = error)
    }

    private fun releaseDecoder() {
        decoder?.release()
        decoder = null
        needKeyFrame = true
        framesInWindow = 0
        bytesInWindow = 0
        windowStartMs = 0
    }

    private fun isCurrent(value: Long): Boolean = synchronized(generationLock) { generation == value }

    private fun describe(error: Throwable): String = when (error) {
        is EOFException -> "镜像连接已断开"
        is IOException -> "镜像连接失败：${error.message ?: "网络错误"}"
        else -> "镜像异常：${error.message ?: error.javaClass.simpleName}"
    }

    private fun readExact(input: InputStream, length: Int): ByteArray {
        val data = ByteArray(length)
        readExactInto(input, data, length)
        return data
    }

    private fun readExactInto(input: InputStream, target: ByteArray, length: Int) {
        var read = 0
        while (read < length) {
            val count = input.read(target, read, length - read)
            if (count < 0) {
                throw EOFException("镜像数据不完整")
            }

            read += count
        }
    }

    private companion object {
        const val TAG = "MirrorClient"
        const val CONNECT_TIMEOUT_MS = 4_000
        const val READ_BUFFER_SIZE = 256 * 1024
        const val MAX_FRAME_BYTES = 16 * 1024 * 1024
        const val MAX_REQUEST_WIDTH = 1920
        const val MAX_REQUEST_HEIGHT = 1200
        val RECONNECT_DELAYS_MS = longArrayOf(1_500, 3_000, 5_000)
    }
}

private class MirrorBlockedException(message: String) : IOException(message)
