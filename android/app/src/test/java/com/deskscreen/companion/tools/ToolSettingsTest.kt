package com.deskscreen.companion.tools

import org.junit.Assert.assertEquals
import org.junit.Test

class ToolSettingsTest {
    @Test
    fun normalizationClampsDurationsAndIntervals() {
        val settings = ToolSettings(
            pomodoroFocusMinutes = 0,
            pomodoroBreakMinutes = 99,
            countdownMinutes = 500,
            waterIntervalMinutes = 5,
            waterQuietStartMinutes = 1500,
            waterQuietEndMinutes = -30,
            waterCount = -2,
            pomodoroCount = -3,
            waterNextAtMs = -10,
        ).normalized()

        assertEquals(1, settings.pomodoroFocusMinutes)
        assertEquals(60, settings.pomodoroBreakMinutes)
        assertEquals(180, settings.countdownMinutes)
        assertEquals(15, settings.waterIntervalMinutes)
        assertEquals(60, settings.waterQuietStartMinutes)
        assertEquals(1410, settings.waterQuietEndMinutes)
        assertEquals(0, settings.waterCount)
        assertEquals(0, settings.pomodoroCount)
        assertEquals(0L, settings.waterNextAtMs)
    }

    @Test
    fun normalizationClampsDisplayOptions() {
        val settings = ToolSettings(
            brightnessLevel = 9,
            screenTimeoutMinutes = -5,
            fontScaleLevel = 7,
        ).normalized()

        assertEquals(3, settings.brightnessLevel)
        assertEquals(-1, settings.screenTimeoutMinutes)
        assertEquals(2, settings.fontScaleLevel)
    }
}
