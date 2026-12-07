package com.deskscreen.companion.mirror

import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * 副屏视频通道的二进制协议，与 PC 端 `MirrorProtocol` 一一对应。
 *
 * 客户端 → PC 握手（12 字节）：magic "DSM1" + version + flags（bit0=扩展屏） + reserved + maxWidth + maxHeight
 * 客户端 → PC 触控（10 字节）：type=0x10 + action + x + y
 * 客户端 → PC 滚动（3 字节）：type=0x11 + delta
 * PC → 客户端 配置：type=0x02 + width + height + fps + reserved + sps + pps
 * PC → 客户端 视频帧：type=0x01 + sequence + capturedAtMs + flags + payloadLen + payload
 * PC → 客户端 错误：type=0x03 + code + messageLen + message
 */
object MirrorProtocol {
    const val MAGIC = 0x314D5344
    const val VERSION = 1

    const val TYPE_FRAME = 0x01
    const val TYPE_CONFIG = 0x02
    const val TYPE_ERROR = 0x03
    const val TYPE_TOUCH = 0x10
    const val TYPE_SCROLL = 0x11

    const val HANDSHAKE_SIZE = 12
    const val FRAME_HEADER_SIZE = 18
    const val TOUCH_SIZE = 10
    const val SCROLL_SIZE = 3

    const val ACTION_UP = 0
    const val ACTION_DOWN = 1
    const val ACTION_MOVE = 2

    /** 握手 flags 的 bit0：请求扩展屏而不是主屏镜像。 */
    const val FLAG_EXTENDED = 0x01

    const val ERROR_VDD_NOT_INSTALLED = 4
    const val ERROR_VIRTUAL_DISPLAY_UNAVAILABLE = 5
    const val ERROR_EXTENSION_DISABLED = 6

    /** 视频端口相对主连接端口的偏移，与 PC 端 Mirror.Port 默认值一致。 */
    const val PORT_OFFSET = 2

    fun buildHandshake(maxWidth: Int, maxHeight: Int, flags: Int = 0): ByteArray {
        val buffer = ByteBuffer.allocate(HANDSHAKE_SIZE).order(ByteOrder.LITTLE_ENDIAN)
        buffer.putInt(MAGIC)
        buffer.put(VERSION.toByte())
        buffer.put(flags.toByte())
        buffer.putShort(0)
        buffer.putShort(maxWidth.coerceIn(0, 65535).toShort())
        buffer.putShort(maxHeight.coerceIn(0, 65535).toShort())
        return buffer.array()
    }

    fun buildTouch(action: Int, x: Float, y: Float): ByteArray {
        val buffer = ByteBuffer.allocate(TOUCH_SIZE).order(ByteOrder.LITTLE_ENDIAN)
        buffer.put(TYPE_TOUCH.toByte())
        buffer.put(action.toByte())
        buffer.putFloat(x.coerceIn(0f, 1f))
        buffer.putFloat(y.coerceIn(0f, 1f))
        return buffer.array()
    }

    fun buildScroll(delta: Int): ByteArray {
        val buffer = ByteBuffer.allocate(SCROLL_SIZE).order(ByteOrder.LITTLE_ENDIAN)
        buffer.put(TYPE_SCROLL.toByte())
        buffer.putShort(delta.coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt()).toShort())
        return buffer.array()
    }
}

data class MirrorCodecConfig(
    val width: Int,
    val height: Int,
    val sps: ByteArray,
    val pps: ByteArray,
)

enum class MirrorMode {
    MIRROR,
    EXTENDED,
}

enum class MirrorStatus {
    IDLE,
    CONNECTING,
    WAITING_STREAM,
    STREAMING,
    ERROR,

    /** PC 缺少扩展屏驱动或虚拟显示器不可用，需要用户在电脑端处理后重试。 */
    BLOCKED,
}

data class MirrorUiState(
    val status: MirrorStatus = MirrorStatus.IDLE,
    val width: Int = 0,
    val height: Int = 0,
    val fps: Double = 0.0,
    val bitrateKbps: Int = 0,
    val latencyMs: Long = 0,
    val droppedFrames: Long = 0,
    val error: String? = null,
)
