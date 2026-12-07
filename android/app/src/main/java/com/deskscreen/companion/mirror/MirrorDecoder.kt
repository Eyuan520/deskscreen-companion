package com.deskscreen.companion.mirror

import android.media.MediaCodec
import android.media.MediaFormat
import android.view.Surface
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicLong

/**
 * H.264 硬解到 Surface。使用 MediaCodec 同步模式，在每次送帧后立即排空输出，
 * 保证镜像的显示延迟不随缓冲累积。
 */
class MirrorDecoder(
    private val surface: Surface,
    config: MirrorCodecConfig,
) {
    private val codec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
    private val bufferInfo = MediaCodec.BufferInfo()
    private val renderedFrames = AtomicLong()
    private var inputEpochUs = 0L

    init {
        val format = MediaFormat.createVideoFormat(
            MediaFormat.MIMETYPE_VIDEO_AVC,
            config.width,
            config.height,
        )
        format.setByteBuffer("csd-0", ByteBuffer.wrap(config.sps))
        format.setByteBuffer("csd-1", ByteBuffer.wrap(config.pps))
        // 低延迟：不要求解码器提前缓冲多帧。
        runCatching { format.setInteger(MediaFormat.KEY_LATENCY, 0) }
        runCatching { format.setInteger(MediaFormat.KEY_PRIORITY, 0) }
        codec.configure(format, surface, null, 0)
        codec.start()
    }

    /** 送入一帧 Annex B 码流。解码速度跟不上时丢弃该帧，保持实时性优先。 */
    fun submit(data: ByteArray, size: Int, keyFrame: Boolean) {
        drain()
        val index = codec.dequeueInputBuffer(TIMEOUT_US)
        if (index < 0) {
            return
        }

        val buffer = codec.getInputBuffer(index) ?: return
        buffer.clear()
        if (buffer.capacity() < size) {
            codec.queueInputBuffer(index, 0, 0, 0, 0)
            return
        }

        buffer.put(data, 0, size)
        val ptsUs = if (keyFrame || inputEpochUs == 0L) {
            inputEpochUs = renderedFrames.get() * FRAME_INTERVAL_US
            inputEpochUs
        } else {
            inputEpochUs += FRAME_INTERVAL_US
            inputEpochUs
        }
        codec.queueInputBuffer(index, 0, size, ptsUs, 0)
        drain()
    }

    private fun drain() {
        while (true) {
            val index = codec.dequeueOutputBuffer(bufferInfo, 0)
            if (index >= 0) {
                // 渲染到 SurfaceView；false 表示不等待下一帧再展示，尽量即时上屏。
                codec.releaseOutputBuffer(index, true)
                renderedFrames.incrementAndGet()
                continue
            }

            if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                continue
            }

            if (index == MediaCodec.INFO_TRY_AGAIN_LATER) {
                return
            }

            return
        }
    }

    fun release() {
        runCatching { codec.stop() }
        runCatching { codec.release() }
    }

    private companion object {
        const val TIMEOUT_US = 2_000L
        const val FRAME_INTERVAL_US = 33_333L
    }
}
