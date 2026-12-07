package com.deskscreen.companion.tools

import java.time.Instant
import java.time.ZoneId

object QuietHours {
    fun contains(minuteOfDay: Int, startMinutes: Int, endMinutes: Int): Boolean {
        val minute = minuteOfDay.mod(1440)
        val start = startMinutes.mod(1440)
        val end = endMinutes.mod(1440)
        if (start == end) return false
        return if (start < end) {
            minute >= start && minute < end
        } else {
            minute >= start || minute < end
        }
    }

    fun nextEndEpochMs(
        nowMs: Long,
        startMinutes: Int,
        endMinutes: Int,
        zone: ZoneId = ZoneId.systemDefault(),
    ): Long {
        val now = Instant.ofEpochMilli(nowMs).atZone(zone)
        val end = endMinutes.mod(1440)
        var candidate = now.toLocalDate().atStartOfDay(zone).plusMinutes(end.toLong())
        if (!candidate.isAfter(now)) {
            candidate = candidate.plusDays(1)
        }
        return candidate.toInstant().toEpochMilli()
    }
}

/**
 * Water reminders use wall-clock time so quiet hours behave across app restarts.
 * Reminders due inside quiet hours are postponed to the end of the quiet window.
 */
class WaterReminderScheduler(
    private val zone: ZoneId = ZoneId.systemDefault(),
    private val clock: () -> Long = { System.currentTimeMillis() },
) {
    var nextAtMs: Long = 0L
        private set

    fun initialize(savedNextAtMs: Long, settings: ToolSettings, nowMs: Long = clock()) {
        nextAtMs = if (savedNextAtMs > 0) {
            savedNextAtMs
        } else {
            scheduleFrom(nowMs, settings)
        }
    }

    fun tick(settings: ToolSettings, nowMs: Long = clock()): Boolean {
        if (!settings.waterEnabled || settings.waterPaused) {
            return false
        }

        if (nextAtMs <= 0) {
            nextAtMs = scheduleFrom(nowMs, settings)
            return false
        }

        if (nowMs < nextAtMs) {
            return false
        }

        if (isQuietNow(nowMs, settings)) {
            nextAtMs = QuietHours.nextEndEpochMs(
                nowMs,
                settings.waterQuietStartMinutes,
                settings.waterQuietEndMinutes,
                zone,
            )
            return false
        }

        nextAtMs = scheduleFrom(nowMs, settings)
        return true
    }

    fun acknowledge(settings: ToolSettings, nowMs: Long = clock()) {
        nextAtMs = scheduleFrom(nowMs, settings)
    }

    fun onSettingsChanged(settings: ToolSettings, nowMs: Long = clock()) {
        if (!settings.waterEnabled || settings.waterPaused) {
            return
        }

        nextAtMs = scheduleFrom(nowMs, settings)
    }

    private fun scheduleFrom(nowMs: Long, settings: ToolSettings): Long {
        val candidate = nowMs + settings.waterIntervalMinutes.coerceIn(15, 240) * 60_000L
        val candidateMinute = Instant.ofEpochMilli(candidate).atZone(zone).toLocalTime().let {
            it.hour * 60 + it.minute
        }
        return if (QuietHours.contains(
                candidateMinute,
                settings.waterQuietStartMinutes,
                settings.waterQuietEndMinutes,
            )
        ) {
            QuietHours.nextEndEpochMs(
                candidate,
                settings.waterQuietStartMinutes,
                settings.waterQuietEndMinutes,
                zone,
            )
        } else {
            candidate
        }
    }

    private fun isQuietNow(nowMs: Long, settings: ToolSettings): Boolean {
        val time = Instant.ofEpochMilli(nowMs).atZone(zone).toLocalTime()
        return QuietHours.contains(
            time.hour * 60 + time.minute,
            settings.waterQuietStartMinutes,
            settings.waterQuietEndMinutes,
        )
    }
}
