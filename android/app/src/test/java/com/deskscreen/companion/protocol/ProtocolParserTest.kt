package com.deskscreen.companion.protocol

import java.io.ByteArrayInputStream
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.decodeFromJsonElement
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class ProtocolParserTest {
    @Test
    fun parsesWelcomeAndIgnoresUnknownFields() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "welcome",
              "protocolVersion": 1,
              "sessionId": "session-1",
              "serverTime": "2026-12-01T08:00:00Z",
              "capabilities": ["snapshot.v1", "heartbeat.v1", "event.v1", "simulation.v1"],
              "futureField": {"ignored": true},
              "snapshot": {
                "snapshotId": "1",
                "createdAt": "2026-12-01T08:00:00Z",
                "connection": "ready",
                "media": {
                  "state": "stopped",
                  "title": "",
                  "artist": "",
                  "album": "",
                  "positionSeconds": 0,
                  "durationSeconds": 0,
                  "sourceId": "simulation",
                  "updatedAt": "2026-12-01T08:00:00Z"
                },
                "agentTasks": []
              }
            }
            """.trimIndent(),
        ) as WelcomeMessage

        assertEquals(1, message.protocolVersion)
        assertEquals("session-1", message.sessionId)
        assertEquals("1", message.snapshot.snapshotId)
        assertEquals(MediaPlaybackState.STOPPED, message.snapshot.media.state)
        assertEquals(null, message.snapshot.media.coverId)
        assertEquals(null, message.snapshot.media.coverUrl)
        assertEquals(null, message.snapshot.media.lyricUrl)
        assertEquals(1.0, message.snapshot.media.playbackRate, 0.0)
        assertEquals(null, message.snapshot.media.controls)
        assertEquals(null, HandshakeValidator.rejection(message))
    }

    @Test
    fun parsesAgentTasksInWelcomeSnapshot() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "welcome",
              "protocolVersion": 1,
              "sessionId": "session-1",
              "serverTime": "2026-12-01T08:00:00Z",
              "capabilities": ["snapshot.v1", "heartbeat.v1", "event.v1", "agent.v1"],
              "snapshot": {
                "snapshotId": "2",
                "createdAt": "2026-12-01T08:00:00Z",
                "media": {"state": "stopped"},
                "agentTasks": [
                  {
                    "id": "trae:10:100:1",
                    "title": "",
                    "status": "running",
                    "appId": "trae",
                    "appName": "Trae",
                    "confidence": "dedicated",
                    "startedAt": "2026-12-01T08:00:00Z",
                    "futureField": "ignored"
                  },
                  {
                    "id": "dsh:11:101:1",
                    "title": "",
                    "status": "running",
                    "appId": "dsh",
                    "appName": "Dsh",
                    "confidence": "inferred",
                    "startedAt": "2026-12-01T08:00:01Z"
                  }
                ]
              }
            }
            """.trimIndent(),
        ) as WelcomeMessage

        assertEquals(2, message.snapshot.agentTasks.size)
        val trae = message.snapshot.agentTasks.first()
        assertEquals("Trae", trae.appName)
        assertTrue(trae.isDedicated)
        assertTrue(trae.isRunning)
        val dsh = message.snapshot.agentTasks.last()
        assertEquals("inferred", dsh.confidence)
        assertEquals("2026-12-01T08:00:01Z", dsh.startedAt)
    }

    @Test
    fun parsesAgentTaskChangedEvent() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "event",
              "seq": 9,
              "eventType": "agent.task.changed",
              "occurredAt": "2026-12-01T08:00:05Z",
              "payload": {
                "change": "finished",
                "task": {
                  "id": "trae:10:100:1",
                  "title": "",
                  "status": "completed",
                  "appId": "trae",
                  "appName": "Trae",
                  "confidence": "dedicated"
                }
              }
            }
            """.trimIndent(),
        ) as EventMessage

        val payload = ProtocolParser.json.decodeFromJsonElement<AgentTaskChangePayload>(message.payload)
        assertEquals("finished", payload.change)
        assertEquals("completed", payload.task.status)
        assertTrue(payload.task.isDedicated)
    }

    @Test
    fun parsesMediaEventPayload() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "event",
              "seq": 1,
              "eventType": "media.changed",
              "occurredAt": "2026-12-01T08:00:02Z",
              "payload": {
                "media": {
                  "state": "playing",
                  "title": "模拟歌曲",
                  "positionSeconds": 12,
                  "durationSeconds": 180
                }
              }
            }
            """.trimIndent(),
        ) as EventMessage

        val media = ProtocolParser.json.decodeFromJsonElement<MediaState>(message.payload["media"]!!)
        assertEquals(1L, message.seq)
        assertEquals("media.changed", message.eventType)
        assertEquals(MediaPlaybackState.PLAYING, media.state)
        assertEquals("模拟歌曲", media.title)
        assertEquals(12.0, media.positionSeconds, 0.0)
    }

    @Test
    fun parsesStageTwoMediaFieldsAndIgnoresUnknownNestedFields() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "event",
              "seq": 2,
              "eventType": "media.changed",
              "occurredAt": "2026-12-01T08:00:03Z",
              "payload": {
                "media": {
                  "state": "playing",
                  "title": "歌曲",
                  "coverId": "abc123",
                  "playbackRate": 1.25,
                  "controls": {
                    "play": true,
                    "pause": false,
                    "stop": true,
                    "next": true,
                    "previous": false,
                    "futureControl": true
                  },
                  "futureMediaField": "ignored"
                }
              }
            }
            """.trimIndent(),
        ) as EventMessage

        val media = ProtocolParser.json.decodeFromJsonElement<MediaState>(message.payload["media"]!!)
        assertEquals("abc123", media.coverId)
        assertEquals(1.25, media.playbackRate, 0.0)
        assertEquals(MediaControls(true, false, true, true, false), media.controls)
    }

    @Test
    fun parsesNetworkCoverAndLyricUrls() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "event",
              "seq": 4,
              "eventType": "media.changed",
              "occurredAt": "2026-12-01T08:00:05Z",
              "payload": {
                "media": {
                  "state": "playing",
                  "title": "歌曲",
                  "coverUrl": "http://127.0.0.1:17861/media/cover/abc",
                  "lyricUrl": "http://127.0.0.1:17861/media/lyrics/def.lrc"
                }
              }
            }
            """.trimIndent(),
        ) as EventMessage

        val media = ProtocolParser.json.decodeFromJsonElement<MediaState>(message.payload["media"]!!)

        assertEquals("http://127.0.0.1:17861/media/cover/abc", media.coverUrl)
        assertEquals("http://127.0.0.1:17861/media/lyrics/def.lrc", media.lyricUrl)
    }

    @Test
    fun parsesMediaCoverAndIgnoresUnknownFields() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "media.cover",
              "coverId": "abc123",
              "mimeType": "image/jpeg",
              "dataBase64": "AAECAw==",
              "futureField": {"ignored": true}
            }
            """.trimIndent(),
        ) as MediaCoverMessage

        assertEquals("abc123", message.coverId)
        assertEquals("image/jpeg", message.mimeType)
        assertEquals("AAECAw==", message.dataBase64)
        assertEquals(0, message.width)
        assertEquals(0, message.height)
        assertEquals(0, message.totalBytes)
        assertEquals(0, message.chunkIndex)
        assertEquals(1, message.chunkCount)
    }

    @Test
    fun parsesChunkedMediaCoverMetadata() {
        val message = ProtocolParser.parse(
            """
            {
              "type": "media.cover",
              "coverId": "abc123",
              "mimeType": "image/png",
              "dataBase64": "AAECAw==",
              "width": 1024,
              "height": 768,
              "totalBytes": 483920,
              "chunkIndex": 3,
              "chunkCount": 12
            }
            """.trimIndent(),
        ) as MediaCoverMessage

        assertEquals(1024, message.width)
        assertEquals(768, message.height)
        assertEquals(483920, message.totalBytes)
        assertEquals(3, message.chunkIndex)
        assertEquals(12, message.chunkCount)
    }

    @Test
    fun encodesMediaCommandAndCoverRequest() {
        val command = ProtocolParser.encode(
            MediaCommandMessage(requestId = "request-1", action = "pause"),
        )
        val cover = ProtocolParser.encode(CoverRequestMessage(coverId = "abc123"))
        val commandObject = Json.parseToJsonElement(command.trim()).jsonObject
        val coverObject = Json.parseToJsonElement(cover.trim()).jsonObject

        assertTrue(command.endsWith("\n"))
        assertEquals("media.command", commandObject["type"]?.jsonPrimitive?.content)
        assertEquals("request-1", commandObject["requestId"]?.jsonPrimitive?.content)
        assertEquals("pause", commandObject["action"]?.jsonPrimitive?.content)
        assertTrue(cover.endsWith("\n"))
        assertEquals("cover.request", coverObject["type"]?.jsonPrimitive?.content)
        assertEquals("abc123", coverObject["coverId"]?.jsonPrimitive?.content)
    }

    @Test
    fun parsesMediaCommandResultPayload() {
        val event = ProtocolParser.parse(
            """
            {
              "type": "event",
              "seq": 3,
              "eventType": "media.command.result",
              "occurredAt": "2026-12-01T08:00:04Z",
              "payload": {
                "requestId": "request-1",
                "action": "pause",
                "ok": false,
                "errorCode": "MEDIA_SOURCE_ERROR",
                "futureField": true
              }
            }
            """.trimIndent(),
        ) as EventMessage

        val result = ProtocolParser.json.decodeFromJsonElement<MediaCommandResult>(event.payload)
        assertEquals("request-1", result.requestId)
        assertEquals("pause", result.action)
        assertEquals(false, result.ok)
        assertEquals("MEDIA_SOURCE_ERROR", result.errorCode)
    }

    @Test
    fun unknownTopLevelTypeIsReturnedForDiagnostics() {
        val message = ProtocolParser.parse("""{"type":"future.message","value":1}""")

        assertTrue(message is UnknownMessage)
        assertEquals("future.message", (message as UnknownMessage).type)
    }

    @Test
    fun malformedJsonIsRejected() {
        val error = assertThrows(ProtocolParseException::class.java) {
            ProtocolParser.parse("""{"type":""")
        }

        assertEquals(ProtocolParseException.Reason.INVALID_JSON, error.reason)
    }

    @Test
    fun missingTypeIsRejected() {
        val error = assertThrows(ProtocolParseException::class.java) {
            ProtocolParser.parse("""{"protocolVersion":1}""")
        }

        assertEquals(ProtocolParseException.Reason.INVALID_MESSAGE, error.reason)
    }

    @Test
    fun oversizedLineIsRejected() {
        val error = assertThrows(ProtocolParseException::class.java) {
            ProtocolParser.parse("x".repeat(MAX_FRAME_BYTES + 1))
        }

        assertEquals(ProtocolParseException.Reason.LINE_TOO_LONG, error.reason)
    }

    @Test
    fun helloEncodingContainsRequiredFieldsAndNewline() {
        val encoded = ProtocolParser.encode(
            HelloMessage(
                deviceId = "xiaomi-pad-6-pro",
                appVersion = "0.1.0",
            ),
        )
        val objectValue = Json.parseToJsonElement(encoded.trim()).jsonObject

        assertTrue(encoded.endsWith("\n"))
        assertEquals("hello", objectValue["type"].toString().trim('"'))
        assertEquals("1", objectValue["protocolVersion"].toString())
        assertEquals("android", objectValue["client"].toString().trim('"'))
        assertEquals("xiaomi-pad-6-pro", objectValue["deviceId"].toString().trim('"'))
        val capabilities = Json.parseToJsonElement(encoded).jsonObject["capabilities"]!!.toString()
        assertTrue(capabilities.contains("media.v1"))
        assertTrue(capabilities.contains("agent.v1"))
    }

    @Test
    fun heartbeatEncodingContainsUtcTimestampAndNewline() {
        val encoded = ProtocolParser.encode(
            ClientHeartbeatMessage(timestamp = "2026-12-01T08:00:00Z"),
        )
        val objectValue = Json.parseToJsonElement(encoded.trim()).jsonObject

        assertTrue(encoded.endsWith("\n"))
        assertEquals("heartbeat", objectValue["type"].toString().trim('"'))
        assertEquals("2026-12-01T08:00:00Z", objectValue["timestamp"].toString().trim('"'))
    }

    @Test
    fun versionMismatchIsRejected() {
        val welcome = ProtocolParser.parse(
            """
            {
              "type": "welcome",
              "protocolVersion": 2,
              "sessionId": "session-1",
              "serverTime": "2026-12-01T08:00:00Z",
              "capabilities": ["snapshot.v1", "heartbeat.v1", "event.v1"],
              "snapshot": {
                "snapshotId": "1",
                "createdAt": "2026-12-01T08:00:00Z",
                "media": {"state": "stopped"}
              }
            }
            """.trimIndent(),
        ) as WelcomeMessage

        assertEquals("PROTOCOL_VERSION_MISMATCH", HandshakeValidator.rejection(welcome)?.code)
    }

    @Test
    fun missingRequiredCapabilityIsRejected() {
        val welcome = ProtocolParser.parse(
            """
            {
              "type": "welcome",
              "protocolVersion": 1,
              "sessionId": "session-1",
              "serverTime": "2026-12-01T08:00:00Z",
              "capabilities": ["snapshot.v1", "heartbeat.v1"],
              "snapshot": {
                "snapshotId": "1",
                "createdAt": "2026-12-01T08:00:00Z",
                "media": {"state": "stopped"}
              }
            }
            """.trimIndent(),
        ) as WelcomeMessage

        assertEquals("CAPABILITY_MISMATCH", HandshakeValidator.rejection(welcome)?.code)
    }

    @Test
    fun lineReaderSupportsCrLfAndMultipleFrames() {
        val reader = ProtocolLineReader(
            ByteArrayInputStream("first\r\nsecond\n".toByteArray(Charsets.UTF_8)),
        )

        assertEquals("first", reader.readLine())
        assertEquals("second", reader.readLine())
        assertEquals(null, reader.readLine())
    }

    @Test
    fun lineReaderRejectsOversizedFrame() {
        val reader = ProtocolLineReader(
            ByteArrayInputStream("x".repeat(9).toByteArray(Charsets.UTF_8)),
            maxBytes = 8,
        )

        assertThrows(LineReadException::class.java) {
            reader.readLine()
        }
    }
}
