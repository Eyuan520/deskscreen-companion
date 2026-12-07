package com.deskscreen.companion.tools

import java.time.ZoneId
import java.time.ZonedDateTime
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class WaterScheduleTest {
    private val zone = ZoneId.of("Asia/Shanghai")
    private var now = 0L

    @Test
    fun quietHoursWrapAcrossMidnight() {
        assertTrue(QuietHours.contains(23 * 60, 22 * 60, 8 * 60))
        assertTrue(QuietHours.contains(7 * 60 + 59, 22 * 60, 8 * 60))
        assertFalse(QuietHours.contains(8 * 60, 22 * 60, 8 * 60))
        assertFalse(QuietHours.contains(12 * 60, 22 * 60, 8 * 60))
        assertFalse(QuietHours.contains(0, 0, 0))
        assertTrue(QuietHours.contains(13 * 60, 12 * 60, 14 * 60))
    }

    @Test
    fun quietEndMovesToNextMorningWhenAlreadyPast() {
        val nowMs = epoch(2026, 12, 1, 23, 0)
        val end = QuietHours.nextEndEpochMs(nowMs, 22 * 60, 8 * 60, zone)
        assertEquals(epoch(2026, 12, 2, 8, 0), end)
    }

    @Test
    fun nextReminderIsScheduledInsideAwakeHours() {
        val settings = baseSettings()
        now = epoch(2026, 12, 1, 12, 0)
        val scheduler = WaterReminderScheduler(zone) { now }
        scheduler.initialize(0, settings)
        assertEquals(epoch(2026, 12, 1, 13, 0), scheduler.nextAtMs)

        now = epoch(2026, 12, 1, 13, 0)
        assertTrue(scheduler.tick(settings))
        assertEquals(epoch(2026, 12, 1, 14, 0), scheduler.nextAtMs)
    }

    @Test
    fun reminderScheduledIntoQuietHoursMovesToQuietEnd() {
        val settings = baseSettings()
        now = epoch(2026, 12, 1, 21, 30)
        val scheduler = WaterReminderScheduler(zone) { now }
        scheduler.initialize(0, settings)
        assertEquals(epoch(2026, 12, 2, 8, 0), scheduler.nextAtMs)
    }

    @Test
    fun dueReminderInsideQuietHoursIsPostponed() {
        val settings = baseSettings()
        now = epoch(2026, 12, 1, 22, 5)
        val scheduler = WaterReminderScheduler(zone) { now }
        scheduler.initialize(epoch(2026, 12, 1, 22, 10), settings)

        now = epoch(2026, 12, 1, 22, 10)
        assertFalse(scheduler.tick(settings))
        assertEquals(epoch(2026, 12, 2, 8, 0), scheduler.nextAtMs)
    }

    @Test
    fun pausedOrDisabledSchedulerNeverFires() {
        val settings = baseSettings().copy(waterPaused = true)
        now = epoch(2026, 12, 1, 12, 0)
        val scheduler = WaterReminderScheduler(zone) { now }
        scheduler.initialize(0, settings)
        now += 2 * 60 * 60_000L
        assertFalse(scheduler.tick(settings))

        assertFalse(scheduler.tick(settings.copy(waterPaused = false, waterEnabled = false)))
    }

    @Test
    fun acknowledgeReschedulesFromNow() {
        val settings = baseSettings()
        now = epoch(2026, 12, 1, 12, 0)
        val scheduler = WaterReminderScheduler(zone) { now }
        scheduler.initialize(0, settings)
        now = epoch(2026, 12, 1, 12, 30)
        scheduler.acknowledge(settings)
        assertEquals(epoch(2026, 12, 1, 13, 30), scheduler.nextAtMs)
    }

    private fun baseSettings() = ToolSettings(
        waterEnabled = true,
        waterIntervalMinutes = 60,
        waterQuietStartMinutes = 22 * 60,
        waterQuietEndMinutes = 8 * 60,
    )

    private fun epoch(year: Int, month: Int, day: Int, hour: Int, minute: Int): Long =
        ZonedDateTime.of(year, month, day, hour, minute, 0, 0, zone).toInstant().toEpochMilli()
}
