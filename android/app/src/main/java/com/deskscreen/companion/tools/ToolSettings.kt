package com.deskscreen.companion.tools

import android.content.Context
import android.content.SharedPreferences
import kotlinx.serialization.Serializable
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json

@Serializable
data class ToolSettings(
    val pomodoroFocusMinutes: Int = 25,
    val pomodoroBreakMinutes: Int = 5,
    val countdownMinutes: Int = 5,
    val waterEnabled: Boolean = true,
    val waterIntervalMinutes: Int = 60,
    val waterQuietStartMinutes: Int = 22 * 60,
    val waterQuietEndMinutes: Int = 8 * 60,
    val waterPaused: Boolean = false,
    val waterNextAtMs: Long = 0L,
    val waterCountDate: String = "",
    val waterCount: Int = 0,
    val pomodoroCountDate: String = "",
    val pomodoroCount: Int = 0,
    val nightDimEnabled: Boolean = false,
    val keepScreenOnDuringFocus: Boolean = true,
    val sharedBackdropEnabled: Boolean = true,
    /** 音乐播放页顶部是否显示时间。 */
    val musicClockEnabled: Boolean = true,
    val reminderSoundEnabled: Boolean = true,
    val reminderVibrationEnabled: Boolean = true,
    val systemNotificationEnabled: Boolean = true,
    val burnInGuardEnabled: Boolean = true,
    /** 0 跟随系统，1 低，2 中，3 高。 */
    val brightnessLevel: Int = 0,
    /** 0 跟随系统，-1 始终常亮，>0 无操作多少分钟后允许息屏。 */
    val screenTimeoutMinutes: Int = 0,
    /** 0 标准，1 大，2 特大。 */
    val fontScaleLevel: Int = 0,
) {
    fun normalized(): ToolSettings = copy(
        pomodoroFocusMinutes = pomodoroFocusMinutes.coerceIn(1, 180),
        pomodoroBreakMinutes = pomodoroBreakMinutes.coerceIn(1, 60),
        countdownMinutes = countdownMinutes.coerceIn(1, 180),
        waterIntervalMinutes = waterIntervalMinutes.coerceIn(15, 240),
        waterQuietStartMinutes = waterQuietStartMinutes.mod(1440),
        waterQuietEndMinutes = waterQuietEndMinutes.mod(1440),
        waterNextAtMs = waterNextAtMs.coerceAtLeast(0L),
        waterCount = waterCount.coerceAtLeast(0),
        pomodoroCount = pomodoroCount.coerceAtLeast(0),
        brightnessLevel = brightnessLevel.coerceIn(0, 3),
        screenTimeoutMinutes = screenTimeoutMinutes.coerceIn(-1, 120),
        fontScaleLevel = fontScaleLevel.coerceIn(0, 2),
    )
}

class ToolSettingsStore(context: Context) {
    private val preferences: SharedPreferences =
        context.getSharedPreferences(PREFERENCES_NAME, Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }

    fun load(): ToolSettings {
        val raw = preferences.getString(KEY_SETTINGS, null) ?: return ToolSettings()
        val parsed = runCatching { json.decodeFromString<ToolSettings>(raw) }.getOrNull()
        return (parsed ?: ToolSettings()).normalized()
    }

    fun save(settings: ToolSettings) {
        preferences.edit()
            .putString(KEY_SETTINGS, json.encodeToString(settings.normalized()))
            .apply()
    }

    private companion object {
        const val PREFERENCES_NAME = "local_tools"
        const val KEY_SETTINGS = "settings"
    }
}
