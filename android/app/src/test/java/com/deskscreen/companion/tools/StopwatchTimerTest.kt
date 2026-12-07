package com.deskscreen.companion.tools

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class StopwatchTimerTest {
    private var now = 0L

    @Test
    fun runsPausesAndResets() {
        val timer = StopwatchTimer { now }
        timer.start()
        now = 1_500L
        assertEquals(1_500L, timer.snapshot().elapsedMs)

        timer.pause()
        now += 2_000L
        assertFalse(timer.snapshot().running)
        assertEquals(1_500L, timer.snapshot().elapsedMs)

        timer.start()
        now += 500L
        assertEquals(2_000L, timer.snapshot().elapsedMs)

        timer.reset()
        assertEquals(0L, timer.snapshot().elapsedMs)
        assertTrue(timer.snapshot().laps.isEmpty())
    }

    @Test
    fun lapsTrackSplitAndTotal() {
        val timer = StopwatchTimer { now }
        timer.start()
        now = 1_500L
        val first = timer.lap()
        assertEquals(1_500L, first.splitMs)
        assertEquals(1_500L, first.totalMs)

        now = 4_000L
        val second = timer.lap()
        assertEquals(2_500L, second.splitMs)
        assertEquals(4_000L, second.totalMs)
        assertEquals(listOf(1, 2), timer.snapshot().laps.map { it.index })
    }
}
