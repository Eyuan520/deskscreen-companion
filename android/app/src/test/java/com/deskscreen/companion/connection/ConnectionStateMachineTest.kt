package com.deskscreen.companion.connection

import com.deskscreen.companion.protocol.AgentTask
import com.deskscreen.companion.protocol.AgentTaskChangePayload
import com.deskscreen.companion.protocol.EventMessage
import com.deskscreen.companion.protocol.MediaCommandResult
import com.deskscreen.companion.protocol.MediaPlaybackState
import com.deskscreen.companion.protocol.MediaState
import com.deskscreen.companion.protocol.ProtocolParser
import com.deskscreen.companion.protocol.REQUIRED_CAPABILITIES
import com.deskscreen.companion.protocol.StateSnapshot
import com.deskscreen.companion.protocol.WelcomeMessage
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.encodeToJsonElement
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ConnectionStateMachineTest {
    @Test
    fun initialFailureStaysDisconnected() {
        val machine = ConnectionStateMachine()

        machine.onConnecting()
        machine.onConnectionFailed()

        assertEquals(TabletStatus.DISCONNECTED, machine.status)
        assertFalse(machine.connectionActive)
        assertFalse(machine.hasHandshaken)
    }

    @Test
    fun successfulHandshakeWithStoppedMediaEntersStandby() {
        val machine = ConnectionStateMachine()

        machine.onWelcome(welcome(MediaPlaybackState.STOPPED))

        assertEquals(TabletStatus.STANDBY, machine.status)
        assertTrue(machine.connectionActive)
        assertTrue(machine.hasHandshaken)
        assertEquals("session-1", machine.sessionId)
    }

    @Test
    fun mediaEventsTransitionThroughPlayingPausedAndStopped() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.STOPPED))

        assertEquals(EventDisposition.APPLIED, machine.onEvent(mediaEvent(1, MediaPlaybackState.PLAYING)))
        assertEquals(TabletStatus.PLAYING, machine.status)

        assertEquals(EventDisposition.APPLIED, machine.onEvent(mediaEvent(2, MediaPlaybackState.PAUSED)))
        assertEquals(TabletStatus.PAUSED, machine.status)

        assertEquals(EventDisposition.APPLIED, machine.onEvent(mediaEvent(3, MediaPlaybackState.STOPPED)))
        assertEquals(TabletStatus.STANDBY, machine.status)
    }

    @Test
    fun connectedLossEntersDegradedState() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.PLAYING))

        machine.onConnectionLost()

        assertEquals(TabletStatus.DEGRADED, machine.status)
        assertFalse(machine.connectionActive)
        assertEquals(MediaPlaybackState.PLAYING, machine.snapshot?.media?.state)
    }

    @Test
    fun reconnectWelcomeSnapshotRestoresAuthoritativeState() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.PLAYING))
        machine.onConnectionLost()

        machine.onWelcome(welcome(MediaPlaybackState.PAUSED, sessionId = "session-2", snapshotId = "2"))

        assertEquals(TabletStatus.PAUSED, machine.status)
        assertTrue(machine.connectionActive)
        assertEquals("session-2", machine.sessionId)
        assertEquals("2", machine.snapshot?.snapshotId)
        assertEquals(0L, machine.lastSequence)
    }

    @Test
    fun staleEventAfterDisconnectIsIgnored() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.STOPPED))
        machine.onConnectionLost()

        val disposition = machine.onEvent(mediaEvent(1, MediaPlaybackState.PLAYING))

        assertEquals(EventDisposition.IGNORED_DISCONNECTED, disposition)
        assertEquals(TabletStatus.DEGRADED, machine.status)
        assertEquals(MediaPlaybackState.STOPPED, machine.snapshot?.media?.state)
        assertEquals(0L, machine.lastSequence)
    }

    @Test
    fun sequenceNumbersResetOnReconnectSoNewSessionSequenceIsAccepted() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.STOPPED))
        machine.onEvent(mediaEvent(5, MediaPlaybackState.PLAYING))
        machine.onConnectionLost()
        machine.onWelcome(welcome(MediaPlaybackState.PAUSED, sessionId = "session-2", snapshotId = "2"))

        val disposition = machine.onEvent(mediaEvent(1, MediaPlaybackState.PLAYING))

        assertEquals(EventDisposition.APPLIED, disposition)
        assertEquals(TabletStatus.PLAYING, machine.status)
    }

    @Test
    fun unknownEventIsIgnoredButSequenceAdvances() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.STOPPED))

        val disposition = machine.onEvent(
            EventMessage(
                seq = 1,
                eventType = "future.changed",
                occurredAt = "2026-12-01T08:00:02Z",
            ),
        )

        assertEquals(EventDisposition.IGNORED_UNKNOWN, disposition)
        assertEquals(TabletStatus.STANDBY, machine.status)
        assertEquals(1L, machine.lastSequence)
    }

    @Test
    fun pauseKeepsSnapshotMetadataAndEntersPausedState() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(
            welcome(MediaPlaybackState.PLAYING).copy(
                snapshot = snapshot(MediaPlaybackState.PLAYING).copy(
                    media = MediaState(
                        state = MediaPlaybackState.PLAYING,
                        title = "保留的歌曲",
                        artist = "歌手",
                        album = "专辑",
                        coverId = "cover-1",
                    ),
                ),
            ),
        )
        val paused = mediaEvent(1, MediaPlaybackState.PAUSED).let { event ->
            event.copy(
                payload = JsonObject(
                    mapOf(
                        "media" to ProtocolParser.json.encodeToJsonElement(
                            MediaState(
                                state = MediaPlaybackState.PAUSED,
                                title = "保留的歌曲",
                                artist = "歌手",
                                album = "专辑",
                                positionSeconds = 42.0,
                                coverId = "cover-1",
                            ),
                        ),
                    ),
                ),
            )
        }

        assertEquals(EventDisposition.APPLIED, machine.onEvent(paused))
        assertEquals(TabletStatus.PAUSED, machine.status)
        assertEquals("保留的歌曲", machine.snapshot?.media?.title)
        assertEquals("cover-1", machine.snapshot?.media?.coverId)
        assertEquals(42.0, machine.snapshot?.media?.positionSeconds ?: 0.0, 0.0)
    }

    @Test
    fun trackChangeReplacesMediaMetadataAndResetsPosition() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.PLAYING))
        val event = EventMessage(
            seq = 1,
            eventType = "media.changed",
            occurredAt = "2026-12-01T08:00:03Z",
            payload = JsonObject(
                mapOf(
                    "media" to ProtocolParser.json.encodeToJsonElement(
                        MediaState(
                            state = MediaPlaybackState.PLAYING,
                            title = "新歌曲",
                            artist = "新歌手",
                            positionSeconds = 0.0,
                            coverId = "cover-2",
                        ),
                    ),
                ),
            ),
        )

        assertEquals(EventDisposition.APPLIED, machine.onEvent(event))
        assertEquals(TabletStatus.PLAYING, machine.status)
        assertEquals("新歌曲", machine.snapshot?.media?.title)
        assertEquals("cover-2", machine.snapshot?.media?.coverId)
        assertEquals(0.0, machine.snapshot?.media?.positionSeconds ?: -1.0, 0.0)
    }

    @Test
    fun commandResultAdvancesSequenceWithoutChangingMediaState() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.PLAYING))
        val event = EventMessage(
            seq = 7,
            eventType = "media.command.result",
            occurredAt = "2026-12-01T08:00:03Z",
            payload = ProtocolParser.json.encodeToJsonElement(
                MediaCommandResult("request-1", "pause", true),
            ).jsonObject,
        )

        assertEquals(EventDisposition.APPLIED, machine.onEvent(event))
        assertEquals(7L, machine.lastSequence)
        assertEquals(TabletStatus.PLAYING, machine.status)
        assertEquals(MediaPlaybackState.PLAYING, machine.snapshot?.media?.state)
    }

    @Test
    fun staleCommandResultIsIgnored() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.PLAYING))
        machine.onEvent(mediaEvent(5, MediaPlaybackState.PAUSED))
        val stale = EventMessage(
            seq = 4,
            eventType = "media.command.result",
            occurredAt = "2026-12-01T08:00:03Z",
        )

        assertEquals(EventDisposition.IGNORED_STALE, machine.onEvent(stale))
        assertEquals(5L, machine.lastSequence)
        assertEquals(TabletStatus.PAUSED, machine.status)
    }

    @Test
    fun agentTaskEventsAddUpdateAndRemoveTasksWithoutChangingMainStatus() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.PAUSED))
        val task = AgentTask(
            id = "trae:10:100:1",
            appId = "trae",
            appName = "Trae",
            confidence = "dedicated",
            status = "running",
            startedAt = "2026-12-01T08:00:00Z",
        )

        assertEquals(EventDisposition.APPLIED, machine.onEvent(agentEvent(1, "started", task)))
        assertEquals(1, machine.snapshot?.agentTasks?.size)
        assertEquals(TabletStatus.PAUSED, machine.status)

        val updated = task.copy(status = "running", title = "")
        assertEquals(EventDisposition.APPLIED, machine.onEvent(agentEvent(2, "updated", updated)))
        assertEquals(1, machine.snapshot?.agentTasks?.size)
        assertEquals(2L, machine.lastSequence)

        assertEquals(
            EventDisposition.APPLIED,
            machine.onEvent(agentEvent(3, "finished", task.copy(status = "completed"))),
        )
        assertEquals(0, machine.snapshot?.agentTasks?.size)
        assertEquals(TabletStatus.PAUSED, machine.status)
    }

    @Test
    fun nonRunningAgentTaskEventRemovesTaskEvenWhenChangeIsNotFinished() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.STOPPED))
        val task = AgentTask(id = "dsh:1:2", appId = "dsh", appName = "Dsh", confidence = "inferred")
        machine.onEvent(agentEvent(1, "started", task))

        val failed = task.copy(status = "failed")
        machine.onEvent(agentEvent(2, "updated", failed))

        assertEquals(0, machine.snapshot?.agentTasks?.size)
    }

    @Test
    fun malformedAgentEventIsIgnoredButSequenceAdvances() {
        val machine = ConnectionStateMachine()
        machine.onWelcome(welcome(MediaPlaybackState.STOPPED))
        val event = EventMessage(
            seq = 4,
            eventType = "agent.task.changed",
            occurredAt = "2026-12-01T08:00:03Z",
            payload = JsonObject(mapOf("change" to kotlinx.serialization.json.JsonPrimitive("started"))),
        )

        assertEquals(EventDisposition.IGNORED_MALFORMED, machine.onEvent(event))
        assertEquals(4L, machine.lastSequence)
    }

    @Test
    fun snapshotReceivedWhileDisconnectedIsIgnored() {
        val machine = ConnectionStateMachine()
        machine.onConnectionLost()

        val applied = machine.onSnapshot(snapshot(MediaPlaybackState.PLAYING))

        assertFalse(applied)
        assertEquals(TabletStatus.DISCONNECTED, machine.status)
    }

    private fun welcome(
        state: MediaPlaybackState,
        sessionId: String = "session-1",
        snapshotId: String = "1",
    ) = WelcomeMessage(
        protocolVersion = 1,
        sessionId = sessionId,
        serverTime = "2026-12-01T08:00:00Z",
        capabilities = REQUIRED_CAPABILITIES.toList(),
        snapshot = snapshot(state, snapshotId),
    )

    private fun snapshot(state: MediaPlaybackState, snapshotId: String = "1") = StateSnapshot(
        snapshotId = snapshotId,
        createdAt = "2026-12-01T08:00:00Z",
        media = MediaState(state = state),
    )

    private fun agentEvent(seq: Long, change: String, task: AgentTask) = EventMessage(
        seq = seq,
        eventType = "agent.task.changed",
        occurredAt = "2026-12-01T08:00:03Z",
        payload = ProtocolParser.json.encodeToJsonElement(
            AgentTaskChangePayload(change = change, task = task),
        ).jsonObject,
    )

    private fun mediaEvent(seq: Long, state: MediaPlaybackState) = EventMessage(
        seq = seq,
        eventType = "media.changed",
        occurredAt = "2026-12-01T08:00:02Z",
        payload = JsonObject(
            mapOf("media" to ProtocolParser.json.encodeToJsonElement(MediaState(state = state))),
        ),
    )
}
