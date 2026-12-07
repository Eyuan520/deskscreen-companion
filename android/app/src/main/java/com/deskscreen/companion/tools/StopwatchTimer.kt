package com.deskscreen.companion.tools

import android.os.SystemClock

data class StopwatchLap(
    val index: Int,
    val totalMs: Long,
    val splitMs: Long,
)

data class StopwatchSnapshot(
    val running: Boolean,
    val elapsedMs: Long,
    val laps: List<StopwatchLap>,
)

class StopwatchTimer(
    private val clock: () -> Long = { SystemClock.elapsedRealtime() },
) {
    private var accumulatedMs = 0L
    private var startedAtMs = 0L
    private var running = false
    private var laps = emptyList<StopwatchLap>()
    private var lastLapTotalMs = 0L

    fun start(nowMs: Long = clock()) {
        if (running) return
        startedAtMs = nowMs
        running = true
    }

    fun pause(nowMs: Long = clock()) {
        if (!running) return
        accumulatedMs += (nowMs - startedAtMs).coerceAtLeast(0)
        running = false
    }

    fun reset() {
        accumulatedMs = 0
        running = false
        laps = emptyList()
        lastLapTotalMs = 0
    }

    fun lap(nowMs: Long = clock()): StopwatchLap {
        val total = elapsedMs(nowMs)
        val lap = StopwatchLap(
            index = laps.size + 1,
            totalMs = total,
            splitMs = (total - lastLapTotalMs).coerceAtLeast(0),
        )
        laps = laps + lap
        lastLapTotalMs = total
        return lap
    }

    fun elapsedMs(nowMs: Long = clock()): Long =
        if (running) accumulatedMs + (nowMs - startedAtMs).coerceAtLeast(0) else accumulatedMs

    fun snapshot(nowMs: Long = clock()): StopwatchSnapshot = StopwatchSnapshot(
        running = running,
        elapsedMs = elapsedMs(nowMs),
        laps = laps,
    )
}
