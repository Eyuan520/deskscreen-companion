package com.deskscreen.companion.connection

import com.deskscreen.companion.protocol.AgentTask
import com.deskscreen.companion.protocol.AgentTaskChangePayload
import com.deskscreen.companion.protocol.EventMessage
import com.deskscreen.companion.protocol.MediaPlaybackState
import com.deskscreen.companion.protocol.MediaState
import com.deskscreen.companion.protocol.ProtocolParser
import com.deskscreen.companion.protocol.StateSnapshot
import com.deskscreen.companion.protocol.WelcomeMessage
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.decodeFromJsonElement

enum class TabletStatus(val label: String) {
    DISCONNECTED("未连接"),
    STANDBY("已连接·待机"),
    PLAYING("已连接·音乐播放"),
    PAUSED("已连接·音乐暂停"),
    DEGRADED("断连降级"),
}

enum class EventDisposition {
    APPLIED,
    IGNORED_DISCONNECTED,
    IGNORED_STALE,
    IGNORED_UNKNOWN,
    IGNORED_MALFORMED,
}

class ConnectionStateMachine {
    var status: TabletStatus = TabletStatus.DISCONNECTED
        private set

    var connectionActive: Boolean = false
        private set

    var hasHandshaken: Boolean = false
        private set

    var sessionId: String? = null
        private set

    var snapshot: StateSnapshot? = null
        private set

    var lastSequence: Long = 0
        private set

    fun onConnecting() = Unit

    fun onConnectionFailed() {
        connectionActive = false
        status = if (hasHandshaken) TabletStatus.DEGRADED else TabletStatus.DISCONNECTED
    }

    fun onWelcome(welcome: WelcomeMessage) {
        hasHandshaken = true
        connectionActive = true
        sessionId = welcome.sessionId
        snapshot = welcome.snapshot
        lastSequence = 0
        status = welcome.snapshot.media.state.toTabletStatus()
    }

    fun onConnectionLost() {
        connectionActive = false
        status = if (hasHandshaken) TabletStatus.DEGRADED else TabletStatus.DISCONNECTED
    }

    fun onSnapshot(snapshot: StateSnapshot): Boolean {
        if (!connectionActive) return false
        this.snapshot = snapshot
        status = snapshot.media.state.toTabletStatus()
        return true
    }

    fun onEvent(event: EventMessage): EventDisposition {
        if (!connectionActive) return EventDisposition.IGNORED_DISCONNECTED
        if (event.seq <= lastSequence) return EventDisposition.IGNORED_STALE

        lastSequence = event.seq
        if (event.eventType == "media.command.result") return EventDisposition.APPLIED
        if (event.eventType == "agent.task.changed") {
            val payload = try {
                ProtocolParser.json.decodeFromJsonElement<AgentTaskChangePayload>(event.payload)
            } catch (_: SerializationException) {
                return EventDisposition.IGNORED_MALFORMED
            }
            val current = snapshot ?: return EventDisposition.IGNORED_MALFORMED
            snapshot = current.copy(agentTasks = applyAgentChange(current.agentTasks, payload))
            return EventDisposition.APPLIED
        }

        if (event.eventType != "media.changed") return EventDisposition.IGNORED_UNKNOWN

        val mediaElement = event.payload["media"]
            ?: return EventDisposition.IGNORED_MALFORMED
        val media = try {
            ProtocolParser.json.decodeFromJsonElement<MediaState>(mediaElement)
        } catch (_: SerializationException) {
            return EventDisposition.IGNORED_MALFORMED
        }
        val current = snapshot ?: return EventDisposition.IGNORED_MALFORMED
        snapshot = current.copy(media = media)
        status = media.state.toTabletStatus()
        return EventDisposition.APPLIED
    }

    private fun applyAgentChange(
        tasks: List<AgentTask>,
        payload: AgentTaskChangePayload,
    ): List<AgentTask> {
        val task = payload.task
        val remaining = tasks.filterNot { it.id == task.id }
        return if (payload.change == "finished" || !task.isRunning) {
            remaining
        } else {
            remaining + task
        }
    }

    private fun MediaPlaybackState.toTabletStatus(): TabletStatus = when (this) {
        MediaPlaybackState.STOPPED -> TabletStatus.STANDBY
        MediaPlaybackState.PLAYING -> TabletStatus.PLAYING
        MediaPlaybackState.PAUSED -> TabletStatus.PAUSED
    }
}
