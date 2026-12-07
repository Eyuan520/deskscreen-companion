package com.deskscreen.companion.music

import com.deskscreen.companion.protocol.MediaPlaybackState
import com.deskscreen.companion.protocol.MediaState
import java.time.Instant

data class MediaTimeline(
    val positionSeconds: Double,
    val durationSeconds: Double,
    val playbackRate: Double,
    val state: MediaPlaybackState,
)

class MediaPresentationState(
    private val monotonicTimeMs: () -> Long = { System.nanoTime() / 1_000_000 },
    private val localTime: () -> Instant = { Instant.now() },
) {
    private data class Anchor(
        val track: TrackKey,
        val positionSeconds: Double,
        val durationSeconds: Double,
        val playbackRate: Double,
        val state: MediaPlaybackState,
        val receivedElapsedMs: Long,
    )

    private data class TrackKey(
        val sourceId: String,
        val title: String,
        val artist: String,
    )

    private var anchor: Anchor? = null
    private var serverClockOffsetMs: Long = 0
    private var positionOffsetSeconds: Double = 0.0
    private var lastReportedPositionSeconds: Double = 0.0

    fun setServerClockOffsetMillis(offsetMs: Long) {
        serverClockOffsetMs = offsetMs
    }

    fun update(media: MediaState, receivedAt: Instant = localTime()): MediaTimeline {
        val rate = media.playbackRate.takeIf { it.isFinite() && it > 0.0 } ?: 1.0
        val reportedDuration = media.durationSeconds.takeIf { it.isFinite() && it >= 0.0 } ?: 0.0
        if (media.state == MediaPlaybackState.STOPPED) {
            anchor = null
            positionOffsetSeconds = 0.0
            lastReportedPositionSeconds = 0.0
            return MediaTimeline(0.0, reportedDuration, rate, media.state)
        }

        val previous = current()
        val elapsedMs = monotonicTimeMs()
        val updatedAtMs = runCatching { Instant.parse(media.updatedAt).toEpochMilli() }.getOrNull()
        val serverElapsedMs = updatedAtMs?.let {
            val serverNowMs = receivedAt.plusMillis(serverClockOffsetMs).toEpochMilli()
            (serverNowMs - it).coerceAtLeast(0L)
        } ?: 0L
        val trackKey = TrackKey(media.sourceId, media.title, media.artist)
        val trackChanged = anchor?.let { it.track != trackKey } == true
        if (trackChanged) {
            positionOffsetSeconds = 0.0
            lastReportedPositionSeconds = 0.0
        }
        val interpolationMs = if (media.state == MediaPlaybackState.PLAYING && !trackChanged) {
            serverElapsedMs
        } else {
            0L
        }
        val resumedFromPause = media.state == MediaPlaybackState.PLAYING &&
            previous.state == MediaPlaybackState.PAUSED
        if (!trackChanged &&
            media.state == MediaPlaybackState.PLAYING &&
            previous.state == MediaPlaybackState.PLAYING &&
            media.positionSeconds + 1.0 < lastReportedPositionSeconds
        ) {
            positionOffsetSeconds = 0.0
        }
        if (resumedFromPause &&
            !trackChanged &&
            media.positionSeconds < 0.5 &&
            previous.positionSeconds > 1.0
        ) {
            positionOffsetSeconds = (previous.positionSeconds - media.positionSeconds).coerceAtLeast(0.0)
        }
        val mayPreserveContinuity = !trackChanged &&
            media.positionSeconds < 0.5 &&
            previous.positionSeconds > 1.0 &&
            (media.state == MediaPlaybackState.PAUSED || resumedFromPause)
        val duration = if (reportedDuration > 0.0) {
            reportedDuration
        } else if (!trackChanged &&
            (media.state == MediaPlaybackState.PAUSED || resumedFromPause)
        ) {
            previous.durationSeconds
        } else {
            reportedDuration
        }
        val reportedPosition = media.positionSeconds +
            positionOffsetSeconds +
            interpolationMs / 1000.0 * rate
        val position = if (mayPreserveContinuity) {
            normalizePosition(
                if (resumedFromPause) previous.positionSeconds + interpolationMs / 1000.0 * rate
                else previous.positionSeconds,
                duration,
            )
        } else {
            normalizePosition(reportedPosition, duration)
        }
        lastReportedPositionSeconds = media.positionSeconds
        anchor = Anchor(
            track = trackKey,
            positionSeconds = position,
            durationSeconds = duration,
            playbackRate = rate,
            state = media.state,
            receivedElapsedMs = elapsedMs,
        )
        return snapshot(0L)
    }

    fun current(): MediaTimeline {
        val current = anchor ?: return MediaTimeline(
            positionSeconds = 0.0,
            durationSeconds = 0.0,
            playbackRate = 1.0,
            state = MediaPlaybackState.STOPPED,
        )
        val elapsedMs = if (current.state == MediaPlaybackState.PLAYING) {
            (monotonicTimeMs() - current.receivedElapsedMs).coerceAtLeast(0L)
        } else {
            0L
        }
        return snapshot(elapsedMs)
    }

    fun reset() {
        anchor = null
        serverClockOffsetMs = 0L
    }

    private fun snapshot(elapsedMs: Long): MediaTimeline {
        val current = anchor ?: return MediaTimeline(0.0, 0.0, 1.0, MediaPlaybackState.STOPPED)
        val interpolated = current.positionSeconds + elapsedMs / 1000.0 * current.playbackRate
        return MediaTimeline(
            positionSeconds = normalizePosition(interpolated, current.durationSeconds),
            durationSeconds = current.durationSeconds,
            playbackRate = current.playbackRate,
            state = current.state,
        )
    }

    private fun normalizePosition(position: Double, duration: Double): Double {
        val finitePosition = position.takeIf { it.isFinite() } ?: 0.0
        val nonNegative = finitePosition.coerceAtLeast(0.0)
        return if (duration > 0.0) nonNegative.coerceAtMost(duration) else nonNegative
    }
}
