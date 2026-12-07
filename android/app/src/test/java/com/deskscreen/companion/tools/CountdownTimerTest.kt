package com.deskscreen.companion.tools

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CountdownTimerTest {
    private var now = 0L

    @Test
    fun completesExactlyOnceAtDeadline() {
        val timer = CountdownTimer { now }
        timer.setDuration(3)
        timer.start()

        now = 3 * 60_000L - 1
        assertFalse(timer.tick())
        assertTrue(timer.snapshot().running)

        now = 3 * 60_000L
        assertTrue(timer.tick())
        assertFalse(timer.snapshot().running)
        assertEquals(0L, timer.snapshot().remainingMs)
        assertFalse(timer.tick())
    }

    @Test
    fun pauseKeepsRemainingAndResumeWorks() {
        val timer = CountdownTimer { now }
        timer.setDuration(5)
        timer.start()

        now = 60_000L
        timer.pause()
        assertEquals(4 * 60_000L, timer.snapshot().remainingMs)

        now += 60_000L
        assertFalse(timer.tick())

        timer.start()
        now += 4 * 60_000L
        assertTrue(timer.tick())
    }

    @Test
    fun changingDurationResetsTimer() {
        val timer = CountdownTimer { now }
        timer.setDuration(10)
        timer.start()
        now = 120_000L

        timer.setDuration(3)
        val snapshot = timer.snapshot()
        assertEquals(3, snapshot.selectedMinutes)
        assertFalse(snapshot.running)
        assertEquals(3 * 60_000L, snapshot.remainingMs)
    }
}
