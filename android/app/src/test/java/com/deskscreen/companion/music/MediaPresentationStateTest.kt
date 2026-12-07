package com.deskscreen.companion.music

import com.deskscreen.companion.protocol.MediaPlaybackState
import com.deskscreen.companion.protocol.MediaState
import java.time.Instant
import org.junit.Assert.assertEquals
import org.junit.Test

class MediaPresentationStateTest {
    private var elapsedMs = 0L
    private var localTime = Instant.parse("2026-12-01T08:00:00Z")

    @Test
    fun usesServerTimestampAnchorThenInterpolatesWithMonotonicClock() {
        val state = presentationState()
        localTime = Instant.parse("2026-12-01T08:00:05Z")
        elapsedMs = 1_000L

        val initial = state.update(media(position = 10.0, updatedAt = "2026-12-01T08:00:00Z"))
        assertEquals(15.0, initial.positionSeconds, 0.0001)

        elapsedMs = 3_000L
        assertEquals(17.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun accountsForServerClockOffset() {
        val state = presentationState()
        state.setServerClockOffsetMillis(60_000L)
        localTime = Instant.parse("2026-12-01T08:00:05Z")

        val timeline = state.update(media(position = 10.0, updatedAt = "2026-12-01T08:01:00Z"))

        assertEquals(15.0, timeline.positionSeconds, 0.0001)
    }

    @Test
    fun interpolatesAtPlaybackRate() {
        val state = presentationState()
        state.update(media(position = 2.0, playbackRate = 1.5))

        elapsedMs = 2_000L

        assertEquals(5.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun pauseFreezesPositionAndKeepsTrackAnchor() {
        val state = presentationState()
        state.update(media(position = 1.0))
        elapsedMs = 4_000L
        assertEquals(5.0, state.current().positionSeconds, 0.0001)

        val paused = state.update(
            media(state = MediaPlaybackState.PAUSED, position = 7.0),
        )
        elapsedMs = 20_000L

        assertEquals(7.0, paused.positionSeconds, 0.0001)
        assertEquals(7.0, state.current().positionSeconds, 0.0001)
        assertEquals(MediaPlaybackState.PAUSED, state.current().state)
    }

    @Test
    fun pauseWithZeroPositionKeepsLastPositionAndDuration() {
        val state = presentationState()
        state.update(media(position = 10.0, duration = 180.0))
        elapsedMs = 5_000L
        assertEquals(15.0, state.current().positionSeconds, 0.0001)

        val paused = state.update(
            media(state = MediaPlaybackState.PAUSED, position = 0.0, duration = 0.0),
        )
        elapsedMs = 30_000L

        assertEquals(15.0, paused.positionSeconds, 0.0001)
        assertEquals(180.0, paused.durationSeconds, 0.0001)
        assertEquals(15.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun resumeWithZeroPositionKeepsPausedPositionAndDuration() {
        val state = presentationState()
        state.update(media(position = 10.0, duration = 180.0))
        elapsedMs = 5_000L
        state.update(media(state = MediaPlaybackState.PAUSED, position = 0.0, duration = 0.0))
        elapsedMs = 10_000L
        assertEquals(15.0, state.current().positionSeconds, 0.0001)

        val resumed = state.update(
            media(state = MediaPlaybackState.PLAYING, position = 0.0, duration = 0.0),
        )

        assertEquals(15.0, resumed.positionSeconds, 0.0001)
        assertEquals(180.0, resumed.durationSeconds, 0.0001)
        elapsedMs = 12_000L
        assertEquals(17.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun subsequentPlayingReportsKeepResumeOffset() {
        val state = presentationState()
        state.update(media(position = 10.0, duration = 275.0))
        elapsedMs = 5_000L
        state.update(media(state = MediaPlaybackState.PAUSED, position = 0.0, duration = 0.0))

        val resumed = state.update(
            media(state = MediaPlaybackState.PLAYING, position = 0.15, duration = 275.0),
        )
        val next = state.update(
            media(state = MediaPlaybackState.PLAYING, position = 1.0, duration = 275.0),
        )

        assertEquals(15.0, resumed.positionSeconds, 0.1)
        assertEquals(15.85, next.positionSeconds, 0.1)
    }

    @Test
    fun resumeContinuesFromFrozenPosition() {
        val state = presentationState()
        state.update(media(position = 4.0))
        state.update(media(state = MediaPlaybackState.PAUSED, position = 6.0))
        elapsedMs = 10_000L

        val resumed = state.update(media(position = 6.0))
        elapsedMs = 12_000L

        assertEquals(6.0, resumed.positionSeconds, 0.0001)
        assertEquals(8.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun trackChangeResetsInterpolationAnchor() {
        val state = presentationState()
        state.update(media(title = "第一首", position = 30.0))
        elapsedMs = 10_000L
        localTime = localTime.plusSeconds(10)

        val changed = state.update(
            media(title = "第二首", position = 0.0, updatedAt = localTime.toString()),
        )
        elapsedMs = 12_000L

        assertEquals(0.0, changed.positionSeconds, 0.0001)
        assertEquals(2.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun trackChangeStartsFromReportedPositionInsteadOfPreviousTrackTimestamp() {
        val state = presentationState()
        state.update(media(title = "第一首", position = 30.0))
        elapsedMs = 10_000L
        localTime = Instant.parse("2026-12-01T08:00:10Z")

        val changed = state.update(
            media(title = "第二首", position = 0.0, updatedAt = "2026-12-01T08:00:00Z"),
        )
        elapsedMs = 12_000L

        assertEquals(0.0, changed.positionSeconds, 0.0001)
        assertEquals(2.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun clampsToDurationAndResetsOnStop() {
        val state = presentationState()
        state.update(media(position = 99.0, duration = 30.0))
        assertEquals(30.0, state.current().positionSeconds, 0.0001)

        val stopped = state.update(media(state = MediaPlaybackState.STOPPED, position = 12.0))

        assertEquals(0.0, stopped.positionSeconds, 0.0001)
        assertEquals(MediaPlaybackState.STOPPED, state.current().state)
    }

    @Test
    fun openingMidSongCatchesUpFromTheServerTimestamp() {
        val state = presentationState()
        localTime = Instant.parse("2026-12-01T08:02:00Z")

        val timeline = state.update(
            media(position = 30.0, updatedAt = "2026-12-01T08:00:30Z"),
        )
        assertEquals(120.0, timeline.positionSeconds, 0.0001)

        elapsedMs = 3_000L
        assertEquals(123.0, state.current().positionSeconds, 0.0001)
    }

    @Test
    fun invalidTimestampDoesNotBreakPlaybackInterpolation() {
        val state = presentationState()
        state.update(media(position = 3.0, updatedAt = "invalid"))
        elapsedMs = 1_500L

        assertEquals(4.5, state.current().positionSeconds, 0.0001)
    }

    private fun presentationState() = MediaPresentationState(
        monotonicTimeMs = { elapsedMs },
        localTime = { localTime },
    )

    private fun media(
        state: MediaPlaybackState = MediaPlaybackState.PLAYING,
        title: String = "歌曲",
        position: Double = 0.0,
        duration: Double = 180.0,
        playbackRate: Double = 1.0,
        updatedAt: String = localTime.toString(),
    ) = MediaState(
        state = state,
        title = title,
        positionSeconds = position,
        durationSeconds = duration,
        playbackRate = playbackRate,
        updatedAt = updatedAt,
    )
}
