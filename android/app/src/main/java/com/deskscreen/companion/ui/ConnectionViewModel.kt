package com.deskscreen.companion.ui

import android.app.Application
import android.graphics.Bitmap
import android.os.Build
import android.os.SystemClock
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.deskscreen.companion.BuildConfig
import com.deskscreen.companion.CompanionApplication
import com.deskscreen.companion.connection.CompanionConnection
import com.deskscreen.companion.connection.ConnectionSettings
import com.deskscreen.companion.connection.ConnectionSettingsStore
import com.deskscreen.companion.connection.TabletStatus
import com.deskscreen.companion.music.CoverRepository
import com.deskscreen.companion.music.LrcLine
import com.deskscreen.companion.music.MediaPresentationState
import com.deskscreen.companion.music.MediaUrls
import com.deskscreen.companion.music.RemoteLyricRepository
import com.deskscreen.companion.protocol.AgentTaskChangePayload
import com.deskscreen.companion.protocol.MediaCommandResult
import com.deskscreen.companion.protocol.MediaCoverMessage
import com.deskscreen.companion.protocol.MediaState
import com.deskscreen.companion.reminder.ReminderItem
import com.deskscreen.companion.reminder.ReminderKind
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

data class MusicUiState(
    val media: MediaState? = null,
    val positionSeconds: Double = 0.0,
    val durationSeconds: Double = 0.0,
    val cover: Bitmap? = null,
    val lyrics: List<LrcLine> = emptyList(),
    val lyricError: String? = null,
    val commandError: String? = null,
)

class ConnectionViewModel(application: Application) : AndroidViewModel(application) {
    private val settingsStore = ConnectionSettingsStore(application)

    val connection = CompanionConnection(
        scope = viewModelScope,
        settingsStore = settingsStore,
        deviceId = "${Build.MANUFACTURER}-${Build.MODEL}",
        appVersion = BuildConfig.VERSION_NAME,
    )
    val state = connection.state

    private val presentation = MediaPresentationState(
        monotonicTimeMs = { SystemClock.elapsedRealtime() },
    )
    private val coverRepository = CoverRepository(application)
    private val remoteLyricRepository = RemoteLyricRepository()
    private val pendingCommands = mutableMapOf<String, String>()
    private val _musicState = MutableStateFlow(MusicUiState())
    val musicState: StateFlow<MusicUiState> = _musicState.asStateFlow()

    private val reminders = (application as CompanionApplication).reminders

    private var lastStatus: TabletStatus? = null
    private var lastSessionId: String? = null
    private var lastMedia: MediaState? = null
    private var currentTrackKey: String? = null
    private var coverJob: Job? = null
    private var lyricsJob: Job? = null

    init {
        viewModelScope.launch {
            connection.state.collect { connectionState ->
                val sessionChanged = connectionState.sessionId != lastSessionId
                if (sessionChanged) {
                    presentation.reset()
                    pendingCommands.clear()
                    reminders.dismissKinds(setOf(ReminderKind.AGENT_COMPLETED, ReminderKind.AGENT_FAILED))
                    viewModelScope.launch { coverRepository.clear() }
                }
                presentation.setServerClockOffsetMillis(connectionState.serverClockOffsetMs)
                val live = connectionState.status.isLiveMusic()
                val media = connectionState.snapshot?.media
                val enteredLive = live && lastStatus?.isLiveMusic() != true
                if (!live) {
                    if (lastStatus?.isLiveMusic() == true || sessionChanged) {
                        clearMusicState()
                    }
                } else if (media != null && (media != lastMedia || sessionChanged || enteredLive)) {
                    handleMedia(media)
                }
                lastStatus = connectionState.status
                lastSessionId = connectionState.sessionId
            }
        }
        viewModelScope.launch {
            connection.covers.collect(::handleCover)
        }
        viewModelScope.launch {
            connection.commandResults.collect(::handleCommandResult)
        }
        viewModelScope.launch {
            connection.agentChanges.collect(::handleAgentChange)
        }
        viewModelScope.launch {
            while (true) {
                delay(PROGRESS_REFRESH_MS)
                refreshProgressNow()
            }
        }
    }

    fun start() {
        connection.start()
    }

    fun onForeground() {
        connection.reconnectNow()
        refreshProgressNow()
    }

    private fun refreshProgressNow() {
        val status = connection.state.value.status
        if (status != TabletStatus.PLAYING && status != TabletStatus.PAUSED) return
        val timeline = presentation.current()
        _musicState.update {
            it.copy(
                positionSeconds = timeline.positionSeconds,
                durationSeconds = timeline.durationSeconds,
            )
        }
    }

    fun applySettings(host: String, portText: String): Boolean {
        val normalizedHost = host.trim()
        val port = portText.toIntOrNull()
        if (!ConnectionSettings.isLoopbackHost(normalizedHost) || port == null || port !in 1..65535) {
            return false
        }
        connection.applySettings(
            settingsStore.settings.value.copy(
                host = normalizedHost,
                port = port,
            ),
        )
        return true
    }

    fun setAutoConnect(enabled: Boolean) {
        connection.applySettings(settingsStore.settings.value.copy(autoConnect = enabled))
    }

    fun setGuideCompleted(completed: Boolean) {
        connection.applySettings(settingsStore.settings.value.copy(guideCompleted = completed))
    }

    fun sendMediaCommand(action: String) {
        _musicState.update { it.copy(commandError = null) }
        val requestId = connection.sendMediaCommand(action)
        if (requestId == null) {
            _musicState.update { it.copy(commandError = "连接不可用，命令未发送") }
        } else {
            pendingCommands[requestId] = action
        }
    }

    private fun handleMedia(media: MediaState) {
        val timeline = presentation.update(media)
        val trackKey = media.trackKey()
        val previous = lastMedia
        val trackChanged = trackKey != currentTrackKey
        val coverIdChanged = media.coverId != previous?.coverId
        val coverSourceChanged = coverIdChanged || media.coverUrl != previous?.coverUrl
        val lyricUrlChanged = media.lyricUrl != previous?.lyricUrl
        lastMedia = media
        currentTrackKey = trackKey
        _musicState.update {
            it.copy(
                media = media,
                positionSeconds = timeline.positionSeconds,
                durationSeconds = timeline.durationSeconds,
                cover = if (trackChanged || coverIdChanged) null else it.cover,
                lyrics = if (trackChanged) emptyList() else it.lyrics,
            )
        }
        if (coverSourceChanged) refreshCover(media)
        if (trackChanged || lyricUrlChanged) refreshLyrics()
    }

    private fun handleCover(message: MediaCoverMessage) {
        viewModelScope.launch {
            if (coverRepository.save(message) && message.coverId == _musicState.value.media?.coverId) {
                _musicState.value.media?.let { refreshCover(it) }
            }
        }
    }

    private fun refreshCover(media: MediaState) {
        coverJob?.cancel()
        coverJob = null
        val coverUrl = media.coverUrl?.takeIf { MediaUrls.isSupported(it) }
        val coverId = media.coverId?.takeIf { it.isNotBlank() }
        if (coverUrl == null && coverId == null) return
        coverJob = viewModelScope.launch {
            var remoteApplied = false
            launch {
                val remote = coverUrl?.let { coverRepository.loadRemote(it) }
                if (remote != null && isCurrentCoverSource(media)) {
                    remoteApplied = true
                    _musicState.update { it.copy(cover = remote) }
                }
            }
            launch {
                val local = coverId?.let { coverRepository.load(it) }
                if (local != null && !remoteApplied && isCurrentCoverSource(media)) {
                    _musicState.update { it.copy(cover = local) }
                }
            }
        }
    }

    private fun isCurrentCoverSource(media: MediaState): Boolean {
        val current = _musicState.value.media
        return current?.coverUrl == media.coverUrl && current?.coverId == media.coverId
    }

    private fun refreshLyrics() {
        lyricsJob?.cancel()
        val media = _musicState.value.media ?: return
        val lyricUrl = media.lyricUrl
        lyricsJob = viewModelScope.launch {
            val remote = lyricUrl?.takeIf { MediaUrls.isSupported(it) }
                ?.let { remoteLyricRepository.load(it) }
            if (isCurrentLyricSource(media, lyricUrl)) {
                _musicState.update {
                    it.copy(
                        lyrics = remote?.lines.orEmpty(),
                        lyricError = if (remote == null && lyricUrl != null) {
                            "在线歌词加载失败"
                        } else {
                            null
                        },
                    )
                }
            }
        }
    }

    private fun isCurrentLyricSource(media: MediaState, lyricUrl: String?): Boolean {
        val current = _musicState.value.media
        return media.trackKey() == currentTrackKey &&
            current?.lyricUrl == lyricUrl
    }

    private fun handleAgentChange(payload: AgentTaskChangePayload) {
        if (payload.change != "finished") return
        val task = payload.task
        if (!task.isDedicated) return

        val completed = task.status == "completed"
        reminders.submit(
            ReminderItem(
                id = task.id,
                kind = if (completed) ReminderKind.AGENT_COMPLETED else ReminderKind.AGENT_FAILED,
                title = "${task.appName.ifBlank { "Agent" }} ${if (completed) "任务完成" else "任务失败"}",
                detail = task.title,
                receivedAtMs = System.currentTimeMillis(),
            ),
        )
    }

    private fun handleCommandResult(result: MediaCommandResult) {
        val action = pendingCommands.remove(result.requestId) ?: return
        if (result.ok) {
            _musicState.update { it.copy(commandError = null) }
        } else {
            _musicState.update {
                it.copy(commandError = commandErrorMessage(action, result.errorCode))
            }
        }
    }

    private fun clearMusicState() {
        presentation.reset()
        viewModelScope.launch { coverRepository.clear() }
        coverJob?.cancel()
        lyricsJob?.cancel()
        coverJob = null
        lyricsJob = null
        pendingCommands.clear()
        lastMedia = null
        currentTrackKey = null
        _musicState.value = MusicUiState()
    }

    private fun commandErrorMessage(action: String, errorCode: String?): String {
        val actionLabel = when (action) {
            "play" -> "播放"
            "pause" -> "暂停"
            "stop" -> "停止"
            "next" -> "下一首"
            "previous" -> "上一首"
            else -> action
        }
        val reason = when (errorCode) {
            "NO_ACTIVE_SOURCE" -> "没有可用的媒体会话"
            "UNSUPPORTED" -> "PC 或播放器不支持此操作"
            "MEDIA_SOURCE_ERROR" -> "播放器执行命令失败"
            "COVER_NOT_FOUND" -> "请求的资源不存在"
            else -> "请稍后重试"
        }
        return "${actionLabel}失败：$reason"
    }

    private fun MediaState.trackKey(): String = listOf(sourceId, title, artist)
        .joinToString("\u0000")

    private fun TabletStatus.isLiveMusic(): Boolean =
        this == TabletStatus.PLAYING || this == TabletStatus.PAUSED

    override fun onCleared() {
        connection.stop()
        super.onCleared()
    }

    private companion object {
        const val PROGRESS_REFRESH_MS = 250L
    }
}
