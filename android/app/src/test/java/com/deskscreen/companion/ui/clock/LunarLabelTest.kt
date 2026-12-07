package com.deskscreen.companion.ui.clock

import java.time.Instant
import java.time.ZoneId
import org.junit.Assert.assertEquals
import org.junit.Test

class LunarLabelTest {
    private val zone = ZoneId.of("Asia/Shanghai")

    private fun labelOf(isoDate: String): LunarLabel =
        lunarLabel(Instant.parse("${isoDate}T12:00:00+08:00").toEpochMilli(), zone)

    @Test
    fun formatsWinterMonthDate() {
        val label = labelOf("2026-01-07")

        assertEquals("十九", label.day)
        assertEquals("乙巳年冬月", label.yearMonth)
    }

    @Test
    fun formatsLunarNewYear() {
        val label = labelOf("2026-02-17")

        assertEquals("初一", label.day)
        assertEquals("丙午年正月", label.yearMonth)
    }
}
