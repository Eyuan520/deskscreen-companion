package com.deskscreen.companion.tools

import android.os.SystemClock

enum class PomodoroPhase {
    FOCUS,
    BREAK,
}

enum class PomodoroEvent {
    FOCUS_FINISHED,
    BREAK_FINISHED,
}

data class PomodoroSnapshot(
    val phase: PomodoroPhase,
    val running: Boolean,
    val remainingMs: Long,
    val focusMinutes: Int,
    val breakMinutes: Int,
    val completedCount: Int,
)

/**
 * Deadline-based pomodoro timer. A finished focus phase starts the break
 * automatically; a finished break returns to a stopped focus phase.
 */
class PomodoroTimer(
    private val clock: () -> Long = { SystemClock.elapsedRealtime() },
) {
    private var phase = PomodoroPhase.FOCUS
    private var running = false
    private var remainingMs = 25 * 60_000L
    private var deadlineMs = 0L
    private var focusMinutes = 25
    private var breakMinutes = 5
    private var completedCount = 0

    fun configure(focusMinutes: Int, breakMinutes: Int) {
        this.focusMinutes = focusMinutes.coerceIn(1, 180)
        this.breakMinutes = breakMinutes.coerceIn(1, 60)
        phase = PomodoroPhase.FOCUS
        running = false
        remainingMs = this.focusMinutes * 60_000L
    }

    fun setCompletedCount(count: Int) {
        completedCount = count.coerceAtLeast(0)
    }

    fun start(nowMs: Long = clock()) {
        if (running) return
        if (remainingMs <= 0) {
            remainingMs = durationMs(phase)
        }
        deadlineMs = nowMs + remainingMs
        running = true
    }

    fun pause(nowMs: Long = clock()) {
        if (!running) return
        remainingMs = (deadlineMs - nowMs).coerceAtLeast(0)
        running = false
    }

    fun reset() {
        phase = PomodoroPhase.FOCUS
        running = false
        remainingMs = durationMs(phase)
    }

    fun tick(nowMs: Long = clock()): PomodoroEvent? {
        if (!running) return null
        if (nowMs < deadlineMs) {
            remainingMs = deadlineMs - nowMs
            return null
        }

        return if (phase == PomodoroPhase.FOCUS) {
            completedCount += 1
            phase = PomodoroPhase.BREAK
            remainingMs = durationMs(phase)
            deadlineMs = nowMs + remainingMs
            PomodoroEvent.FOCUS_FINISHED
        } else {
            phase = PomodoroPhase.FOCUS
            running = false
            remainingMs = durationMs(phase)
            PomodoroEvent.BREAK_FINISHED
        }
    }

    fun snapshot(nowMs: Long = clock()): PomodoroSnapshot {
        val remaining = if (running) (deadlineMs - nowMs).coerceAtLeast(0) else remainingMs
        return PomodoroSnapshot(
            phase = phase,
            running = running,
            remainingMs = remaining,
            focusMinutes = focusMinutes,
            breakMinutes = breakMinutes,
            completedCount = completedCount,
        )
    }

    private fun durationMs(phase: PomodoroPhase): Long =
        (if (phase == PomodoroPhase.FOCUS) focusMinutes else breakMinutes) * 60_000L
}
