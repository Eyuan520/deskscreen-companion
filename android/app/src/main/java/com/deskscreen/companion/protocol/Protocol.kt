package com.deskscreen.companion.protocol

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonObject

const val PROTOCOL_VERSION = 1
const val MAX_FRAME_BYTES = 64 * 1024

val REQUIRED_CAPABILITIES = setOf("snapshot.v1", "heartbeat.v1", "event.v1")
val CLIENT_CAPABILITIES = REQUIRED_CAPABILITIES + setOf("media.v1", "agent.v1")

sealed interface ClientMessage {
    val type: String
}

@Serializable
@SerialName("hello")
data class HelloMessage(
    override val type: String = "hello",
    val protocolVersion: Int = PROTOCOL_VERSION,
    val deviceId: String,
    val client: String = "android",
    val appVersion: String,
    val capabilities: List<String> = CLIENT_CAPABILITIES.toList(),
) : ClientMessage

@Serializable
@SerialName("media.command")
data class MediaCommandMessage(
    override val type: String = "media.command",
    val requestId: String,
    val action: String,
) : ClientMessage

@Serializable
@SerialName("cover.request")
data class CoverRequestMessage(
    override val type: String = "cover.request",
    val coverId: String,
) : ClientMessage

@Serializable
@SerialName("heartbeat")
data class ClientHeartbeatMessage(
    override val type: String = "heartbeat",
    val timestamp: String,
) : ClientMessage

@Serializable
@SerialName("error")
data class ClientErrorMessage(
    override val type: String = "error",
    val code: String,
    val message: String,
    val fatal: Boolean,
) : ClientMessage

sealed interface IncomingMessage {
    val type: String
}

@Serializable
@SerialName("welcome")
data class WelcomeMessage(
    override val type: String = "welcome",
    val protocolVersion: Int,
    val sessionId: String,
    val serverTime: String,
    val capabilities: List<String>,
    val snapshot: StateSnapshot,
) : IncomingMessage

@Serializable
@SerialName("heartbeat")
data class HeartbeatMessage(
    override val type: String = "heartbeat",
    val timestamp: String,
) : IncomingMessage

@Serializable
@SerialName("snapshot")
data class SnapshotMessage(
    override val type: String = "snapshot",
    val snapshot: StateSnapshot,
) : IncomingMessage

@Serializable
@SerialName("event")
data class EventMessage(
    override val type: String = "event",
    val seq: Long,
    val eventType: String,
    val occurredAt: String,
    val payload: JsonObject = JsonObject(emptyMap()),
) : IncomingMessage

@Serializable
@SerialName("error")
data class ServerErrorMessage(
    override val type: String = "error",
    val code: String,
    val message: String,
    val fatal: Boolean,
) : IncomingMessage

@Serializable
@SerialName("goodbye")
data class GoodbyeMessage(
    override val type: String = "goodbye",
    val reason: String,
) : IncomingMessage

@Serializable
@SerialName("media.cover")
data class MediaCoverMessage(
    override val type: String = "media.cover",
    val coverId: String,
    val mimeType: String,
    val dataBase64: String,
    val width: Int = 0,
    val height: Int = 0,
    val totalBytes: Int = 0,
    val chunkIndex: Int = 0,
    val chunkCount: Int = 1,
) : IncomingMessage

@Serializable
data class MediaCommandResult(
    val requestId: String,
    val action: String,
    val ok: Boolean,
    val errorCode: String? = null,
)

@Serializable
data class UnknownMessage(override val type: String) : IncomingMessage

@Serializable
data class StateSnapshot(
    val snapshotId: String,
    val createdAt: String,
    val connection: String = "ready",
    val media: MediaState,
    val agentTasks: List<AgentTask> = emptyList(),
)

@Serializable
data class AgentTask(
    val id: String,
    val title: String = "",
    val status: String = "running",
    val appId: String = "",
    val appName: String = "",
    val confidence: String = "dedicated",
    val startedAt: String? = null,
    val updatedAt: String? = null,
) {
    val isRunning: Boolean get() = status == "running"
    val isDedicated: Boolean get() = confidence == "dedicated"
}

@Serializable
data class AgentTaskChangePayload(
    val change: String,
    val task: AgentTask,
)

@Serializable
data class MediaState(
    val state: MediaPlaybackState,
    val title: String = "",
    val artist: String = "",
    val album: String = "",
    val positionSeconds: Double = 0.0,
    val durationSeconds: Double = 0.0,
    val sourceId: String = "",
    val updatedAt: String = "",
    val coverId: String? = null,
    val playbackRate: Double = 1.0,
    val controls: MediaControls? = null,
    val coverUrl: String? = null,
    val lyricUrl: String? = null,
)

@Serializable
data class MediaControls(
    val play: Boolean = false,
    val pause: Boolean = false,
    val stop: Boolean = false,
    val next: Boolean = false,
    val previous: Boolean = false,
)

@Serializable
enum class MediaPlaybackState {
    @SerialName("stopped")
    STOPPED,

    @SerialName("playing")
    PLAYING,

    @SerialName("paused")
    PAUSED,
}
