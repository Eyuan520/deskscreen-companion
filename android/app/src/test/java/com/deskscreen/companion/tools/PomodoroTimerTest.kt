package com.deskscreen.companion.tools

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PomodoroTimerTest {
    private var now = 0L

    @Test
    fun focusFinishStartsBreakAndBreakFinishReturnsToStoppedFocus() {
        val timer = PomodoroTimer { now }
        timer.configure(25, 5)
        timer.start()

        now = 25 * 60_000L - 1
        assertNull(timer.tick())
        assertTrue(timer.snapshot().running)

        now = 25 * 60_000L
        assertEquals(PomodoroEvent.FOCUS_FINISHED, timer.tick())
        val breakSnapshot = timer.snapshot()
        assertEquals(PomodoroPhase.BREAK, breakSnapshot.phase)
        assertTrue(breakSnapshot.running)
        assertEquals(5 * 60_000L, breakSnapshot.remainingMs)
        assertEquals(1, breakSnapshot.completedCount)

        now += 5 * 60_000L
        assertEquals(PomodoroEvent.BREAK_FINISHED, timer.tick())
        val focusSnapshot = timer.snapshot()
        assertEquals(PomodoroPhase.FOCUS, focusSnapshot.phase)
        assertFalse(focusSnapshot.running)
        assertEquals(25 * 60_000L, focusSnapshot.remainingMs)
    }

    @Test
    fun pauseKeepsRemainingAndResumeContinuesFromIt() {
        val timer = PomodoroTimer { now }
        timer.configure(25, 5)
        timer.start()

        now = 60_000L
        timer.pause()
        assertEquals(24 * 60_000L, timer.snapshot().remainingMs)

        now += 10 * 60_000L
        assertNull(timer.tick())
        assertEquals(24 * 60_000L, timer.snapshot().remainingMs)

        timer.start()
        now += 24 * 60_000L
        assertEquals(PomodoroEvent.FOCUS_FINISHED, timer.tick())
    }

    @Test
    fun configureResetsPhaseAndRunningState() {
        val timer = PomodoroTimer { now }
        timer.configure(50, 10)
        timer.start()
        now = 25 * 60_000L
        timer.tick()

        timer.configure(25, 5)
        val snapshot = timer.snapshot()
        assertEquals(25, snapshot.focusMinutes)
        assertEquals(5, snapshot.breakMinutes)
        assertEquals(PomodoroPhase.FOCUS, snapshot.phase)
        assertFalse(snapshot.running)
        assertEquals(25 * 60_000L, snapshot.remainingMs)
    }
}
