package com.deskscreen.companion.tools

import android.os.SystemClock

data class CountdownSnapshot(
    val running: Boolean,
    val remainingMs: Long,
    val durationMs: Long,
    val selectedMinutes: Int,
)

class CountdownTimer(
    private val clock: () -> Long = { SystemClock.elapsedRealtime() },
) {
    private var selectedMinutes = 5
    private var durationMs = selectedMinutes * 60_000L
    private var remainingMs = durationMs
    private var running = false
    private var deadlineMs = 0L

    fun setDuration(minutes: Int) {
        selectedMinutes = minutes.coerceIn(1, 180)
        durationMs = selectedMinutes * 60_000L
        remainingMs = durationMs
        running = false
    }

    fun start(nowMs: Long = clock()) {
        if (running) return
        if (remainingMs <= 0) {
            remainingMs = durationMs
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
        running = false
        remainingMs = durationMs
    }

    /** Returns true exactly once when the countdown reaches zero. */
    fun tick(nowMs: Long = clock()): Boolean {
        if (!running) return false
        if (nowMs < deadlineMs) {
            remainingMs = deadlineMs - nowMs
            return false
        }

        running = false
        remainingMs = 0
        return true
    }

    fun snapshot(nowMs: Long = clock()): CountdownSnapshot {
        val remaining = if (running) (deadlineMs - nowMs).coerceAtLeast(0) else remainingMs
        return CountdownSnapshot(
            running = running,
            remainingMs = remaining,
            durationMs = durationMs,
            selectedMinutes = selectedMinutes,
        )
    }
}
