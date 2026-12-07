package com.deskscreen.companion.ui.local

import android.app.Application
import android.os.SystemClock
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.deskscreen.companion.CompanionApplication
import com.deskscreen.companion.reminder.ReminderItem
import com.deskscreen.companion.reminder.ReminderKeepAliveService
import com.deskscreen.companion.reminder.ReminderKind
import com.deskscreen.companion.reminder.ReminderQueue
import com.deskscreen.companion.tools.CountdownSnapshot
import com.deskscreen.companion.tools.CountdownTimer
import com.deskscreen.companion.tools.PomodoroEvent
import com.deskscreen.companion.tools.PomodoroPhase
import com.deskscreen.companion.tools.PomodoroSnapshot
import com.deskscreen.companion.tools.PomodoroTimer
import com.deskscreen.companion.tools.StopwatchSnapshot
import com.deskscreen.companion.tools.StopwatchTimer
import com.deskscreen.companion.tools.ToolSettings
import com.deskscreen.companion.tools.ToolSettingsStore
import com.deskscreen.companion.tools.WaterReminderScheduler
import com.deskscreen.companion.weather.LocationProvider
import com.deskscreen.companion.weather.WeatherRepository
import com.deskscreen.companion.weather.WeatherUiState
import java.time.LocalDate
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

data class ToolsUiState(
    val settings: ToolSettings = ToolSettings(),
    val pomodoro: PomodoroSnapshot = PomodoroSnapshot(
        phase = PomodoroPhase.FOCUS,
        running = false,
        remainingMs = 25 * 60_000L,
        focusMinutes = 25,
        breakMinutes = 5,
        completedCount = 0,
    ),
    val countdown: CountdownSnapshot = CountdownSnapshot(
        running = false,
        remainingMs = 5 * 60_000L,
        durationMs = 5 * 60_000L,
        selectedMinutes = 5,
    ),
    val stopwatch: StopwatchSnapshot = StopwatchSnapshot(running = false, elapsedMs = 0, laps = emptyList()),
    val wallNowMs: Long = 0L,
    val waterNextAtMs: Long = 0L,
)

class LocalFeaturesViewModel(application: Application) : AndroidViewModel(application) {
    private val reminders: ReminderQueue = (application as CompanionApplication).reminders
    private val settingsStore = ToolSettingsStore(application)
    private val weatherRepository = WeatherRepository(application)
    private val locationProvider = LocationProvider(application)
    private val pomodoro = PomodoroTimer()
    private val countdown = CountdownTimer()
    private val stopwatch = StopwatchTimer()
    private val water = WaterReminderScheduler()

    private var settings: ToolSettings = settingsStore.load()
    private var lastDateCheckMs = 0L
    private var lastWeatherAttemptMs = 0L
    private var keepAliveActive = false
    private val tickerWake = MutableSharedFlow<Unit>(
        extraBufferCapacity = 1,
        onBufferOverflow = BufferOverflow.DROP_OLDEST,
    )

    private val _tools = MutableStateFlow(createState())
    val toolsState: StateFlow<ToolsUiState> = _tools.asStateFlow()

    private val _weather = MutableStateFlow(
        WeatherUiState(
            snapshot = weatherRepository.loadCached(),
            needsLocationPermission = !locationProvider.hasPermission(),
        ),
    )
    val weatherState: StateFlow<WeatherUiState> = _weather.asStateFlow()

    init {
        applySettingsToEngines()
        rollDailyIfNeeded(force = true)
        water.initialize(settings.waterNextAtMs, settings)
        persistWaterNext()
        publish()
        startTicker()
        refreshWeatherByLocation()
    }

    fun onForeground() {
        rollDailyIfNeeded(force = true)
        wakeTicker()
        val cachedAt = _weather.value.snapshot?.fetchedAtMs ?: 0L
        if (!locationProvider.hasPermission()) {
            if (_weather.value.snapshot == null) {
                _weather.value = _weather.value.copy(
                    loading = false,
                    needsLocationPermission = true,
                    error = "需要定位权限",
                )
            }
            return
        }

        if (_weather.value.snapshot == null || System.currentTimeMillis() - cachedAt >= WEATHER_REFRESH_MS) {
            refreshWeatherByLocation()
        }
    }

    fun pomodoroStart() {
        pomodoro.start()
        publish()
        wakeTicker()
    }

    fun pomodoroPause() {
        pomodoro.pause()
        publish()
        wakeTicker()
    }

    fun pomodoroReset() {
        pomodoro.reset()
        publish()
        wakeTicker()
    }

    fun setPomodoroPreset(focusMinutes: Int, breakMinutes: Int) {
        val updated = settings.copy(
            pomodoroFocusMinutes = focusMinutes,
            pomodoroBreakMinutes = breakMinutes,
        ).normalized()
        settings = updated
        settingsStore.save(updated)
        pomodoro.configure(updated.pomodoroFocusMinutes, updated.pomodoroBreakMinutes)
        pomodoro.setCompletedCount(updated.pomodoroCount)
        publish()
        wakeTicker()
    }

    fun setCountdownMinutes(minutes: Int) {
        val updated = settings.copy(countdownMinutes = minutes).normalized()
        settings = updated
        settingsStore.save(updated)
        countdown.setDuration(updated.countdownMinutes)
        publish()
        wakeTicker()
    }

    fun countdownStart() {
        countdown.start()
        publish()
        wakeTicker()
    }

    fun countdownPause() {
        countdown.pause()
        publish()
        wakeTicker()
    }

    fun countdownReset() {
        countdown.reset()
        publish()
        wakeTicker()
    }

    fun stopwatchStart() {
        stopwatch.start()
        publish()
        wakeTicker()
    }

    fun stopwatchPause() {
        stopwatch.pause()
        publish()
        wakeTicker()
    }

    fun stopwatchLap() {
        stopwatch.lap()
        publish()
    }

    fun stopwatchReset() {
        stopwatch.reset()
        publish()
        wakeTicker()
    }

    fun setWaterEnabled(enabled: Boolean) {
        settings = settings.copy(waterEnabled = enabled).normalized()
        settingsStore.save(settings)
        if (enabled) {
            water.onSettingsChanged(settings)
            persistWaterNext()
        }
        publish()
    }

    fun setWaterPaused(paused: Boolean) {
        settings = settings.copy(waterPaused = paused).normalized()
        settingsStore.save(settings)
        if (!paused) {
            water.onSettingsChanged(settings)
            persistWaterNext()
        }
        publish()
    }

    fun setWaterInterval(minutes: Int) {
        settings = settings.copy(waterIntervalMinutes = minutes).normalized()
        settingsStore.save(settings)
        water.onSettingsChanged(settings)
        persistWaterNext()
        publish()
    }

    fun setWaterQuiet(startMinutes: Int, endMinutes: Int) {
        settings = settings.copy(
            waterQuietStartMinutes = startMinutes,
            waterQuietEndMinutes = endMinutes,
        ).normalized()
        settingsStore.save(settings)
        water.onSettingsChanged(settings)
        persistWaterNext()
        publish()
    }

    fun acknowledgeWater() {
        val today = LocalDate.now().toString()
        settings = settings.copy(
            waterCount = settings.waterCount + 1,
            waterCountDate = today,
        )
        water.acknowledge(settings)
        settings = settings.copy(waterNextAtMs = water.nextAtMs)
        settingsStore.save(settings)
        publish()
    }

    /** 立即触发一次喝水提醒，不改动当前提醒计划；点击宠物打卡后按正常流程重新计时。 */
    fun triggerWaterReminderNow() {
        submitReminder(ReminderKind.WATER_REMINDER, "喝水提醒", "补充一点水分")
    }

    fun setNightDimEnabled(enabled: Boolean) {
        settings = settings.copy(nightDimEnabled = enabled)
        settingsStore.save(settings)
        publish()
    }

    fun setKeepScreenOnDuringFocus(enabled: Boolean) {
        settings = settings.copy(keepScreenOnDuringFocus = enabled)
        settingsStore.save(settings)
        publish()
    }

    fun setSharedBackdropEnabled(enabled: Boolean) {
        updateSettings { it.copy(sharedBackdropEnabled = enabled) }
    }

    fun setMusicClockEnabled(enabled: Boolean) {
        updateSettings { it.copy(musicClockEnabled = enabled) }
    }

    fun setReminderSoundEnabled(enabled: Boolean) {
        updateSettings { it.copy(reminderSoundEnabled = enabled) }
    }

    fun setReminderVibrationEnabled(enabled: Boolean) {
        updateSettings { it.copy(reminderVibrationEnabled = enabled) }
    }

    fun setSystemNotificationEnabled(enabled: Boolean) {
        updateSettings { it.copy(systemNotificationEnabled = enabled) }
    }

    fun setBurnInGuardEnabled(enabled: Boolean) {
        updateSettings { it.copy(burnInGuardEnabled = enabled) }
    }

    fun setBrightnessLevel(level: Int) {
        updateSettings { it.copy(brightnessLevel = level) }
    }

    fun setScreenTimeoutMinutes(minutes: Int) {
        updateSettings { it.copy(screenTimeoutMinutes = minutes) }
    }

    fun setFontScaleLevel(level: Int) {
        updateSettings { it.copy(fontScaleLevel = level) }
    }

    private fun updateSettings(transform: (ToolSettings) -> ToolSettings) {
        settings = transform(settings).normalized()
        settingsStore.save(settings)
        publish()
    }

    fun refreshWeatherByLocation() {
        if (_weather.value.loading) {
            return
        }

        if (!locationProvider.hasPermission()) {
            _weather.value = _weather.value.copy(
                loading = false,
                needsLocationPermission = true,
                error = "需要定位权限",
            )
            return
        }

        val cached = _weather.value.snapshot
        _weather.value = WeatherUiState(
            snapshot = cached,
            loading = true,
            needsLocationPermission = false,
        )
        lastWeatherAttemptMs = System.currentTimeMillis()
        viewModelScope.launch {
            val location = locationProvider.currentLocation()
            if (location == null) {
                _weather.value = WeatherUiState(
                    snapshot = _weather.value.snapshot,
                    loading = false,
                    error = "无法获取平板定位",
                )
                return@launch
            }

            val result = weatherRepository.refreshByLocation(location.latitude, location.longitude)
            result.fold(
                onSuccess = { snapshot ->
                    _weather.value = WeatherUiState(snapshot = snapshot)
                },
                onFailure = { error ->
                    _weather.value = WeatherUiState(
                        snapshot = _weather.value.snapshot,
                        loading = false,
                        error = error.message ?: "天气更新失败",
                    )
                },
            )
        }
    }

    fun onLocationPermissionDenied() {
        _weather.value = _weather.value.copy(
            loading = false,
            needsLocationPermission = true,
            error = "定位权限被拒绝",
        )
    }

    private fun startTicker() {
        viewModelScope.launch {
            while (isActive) {
                val waitMs = nextTickDelayMs()
                withTimeoutOrNull(waitMs) { tickerWake.first() }
                tick()
            }
        }
    }

    private fun nextTickDelayMs(): Long {
        val now = System.currentTimeMillis()
        return when {
            stopwatch.snapshot().running -> 200L
            pomodoro.snapshot().running || countdown.snapshot().running -> 1_000L
            else -> (60_000L - now % 60_000L).coerceIn(1_000L, 60_000L)
        }
    }

    private fun wakeTicker() {
        tickerWake.tryEmit(Unit)
    }

    private fun tick() {
        val monotonicNow = SystemClock.elapsedRealtime()
        val wallNow = System.currentTimeMillis()
        rollDailyIfNeeded()
        pomodoro.tick(monotonicNow)?.let(::handlePomodoroEvent)
        if (countdown.tick(monotonicNow)) {
            submitReminder(
                ReminderKind.COUNTDOWN_COMPLETED,
                "倒计时 · 时间到",
                "",
            )
        }

        if (water.tick(settings, wallNow)) {
            submitReminder(
                ReminderKind.WATER_REMINDER,
                "喝水提醒",
                "补充一点水分",
            )
            persistWaterNext()
        }

        if (locationProvider.hasPermission() &&
            !_weather.value.loading &&
            wallNow - lastWeatherAttemptMs >= WEATHER_REFRESH_MS
        ) {
            refreshWeatherByLocation()
        }

        publish()
    }

    private fun handlePomodoroEvent(event: PomodoroEvent) {
        val snapshot = pomodoro.snapshot()
        settings = settings.copy(
            pomodoroCount = snapshot.completedCount,
            pomodoroCountDate = LocalDate.now().toString(),
        )
        settingsStore.save(settings)

        when (event) {
            PomodoroEvent.FOCUS_FINISHED -> submitReminder(
                ReminderKind.POMODORO_FOCUS_COMPLETED,
                "番茄钟 · 专注完成",
                "休息 ${settings.pomodoroBreakMinutes} 分钟",
            )

            PomodoroEvent.BREAK_FINISHED -> submitReminder(
                ReminderKind.POMODORO_BREAK_COMPLETED,
                "番茄钟 · 休息结束",
                "开始下一个番茄",
            )
        }
    }

    private fun submitReminder(kind: ReminderKind, title: String, detail: String) {
        reminders.submit(
            ReminderItem(
                id = "$kind-${System.currentTimeMillis()}",
                kind = kind,
                title = title,
                detail = detail,
                receivedAtMs = System.currentTimeMillis(),
            ),
        )
    }

    private fun rollDailyIfNeeded(force: Boolean = false) {
        val now = System.currentTimeMillis()
        if (!force && now - lastDateCheckMs < DATE_CHECK_MS) {
            return
        }

        lastDateCheckMs = now
        val today = LocalDate.now().toString()
        var changed = false
        if (settings.waterCountDate != today) {
            settings = settings.copy(waterCountDate = today, waterCount = 0)
            changed = true
        }

        if (settings.pomodoroCountDate != today) {
            settings = settings.copy(pomodoroCountDate = today, pomodoroCount = 0)
            pomodoro.setCompletedCount(0)
            changed = true
        }

        if (changed) {
            settingsStore.save(settings)
            publish()
        }
    }

    private fun applySettingsToEngines() {
        pomodoro.configure(settings.pomodoroFocusMinutes, settings.pomodoroBreakMinutes)
        pomodoro.setCompletedCount(settings.pomodoroCount)
        countdown.setDuration(settings.countdownMinutes)
    }

    private fun persistWaterNext() {
        settings = settings.copy(waterNextAtMs = water.nextAtMs)
        settingsStore.save(settings)
    }

    private fun publish() {
        _tools.value = createState()
        updateKeepAlive()
    }

    /** 有计时运行或喝水提醒开启时用前台服务保活，息屏后仍能按期提醒。 */
    private fun updateKeepAlive() {
        val active = settings.waterEnabled ||
            pomodoro.snapshot().running ||
            countdown.snapshot().running
        if (active == keepAliveActive) {
            return
        }
        keepAliveActive = active
        ReminderKeepAliveService.update(getApplication<Application>(), active)
    }

    private fun createState(): ToolsUiState = ToolsUiState(
        settings = settings,
        pomodoro = pomodoro.snapshot(),
        countdown = countdown.snapshot(),
        stopwatch = stopwatch.snapshot(),
        wallNowMs = System.currentTimeMillis(),
        waterNextAtMs = water.nextAtMs,
    )

    private companion object {
        const val DATE_CHECK_MS = 60_000L
        const val WEATHER_REFRESH_MS = 30 * 60_000L
    }
}
