package com.deskscreen.companion.protocol

import kotlinx.serialization.SerializationException
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.CodingErrorAction
import java.nio.charset.StandardCharsets

object ProtocolParser {
    val json: Json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        explicitNulls = false
    }

    fun parse(line: String): IncomingMessage {
        if (line.toByteArray(StandardCharsets.UTF_8).size > MAX_FRAME_BYTES) {
            throw ProtocolParseException(ProtocolParseException.Reason.LINE_TOO_LONG)
        }

        val element = try {
            json.parseToJsonElement(line)
        } catch (error: SerializationException) {
            throw ProtocolParseException(ProtocolParseException.Reason.INVALID_JSON, error)
        }
        val objectElement = element as? JsonObject
            ?: throw ProtocolParseException(ProtocolParseException.Reason.INVALID_MESSAGE)
        val typeElement = objectElement["type"] as? JsonPrimitive
        if (typeElement == null || !typeElement.isString) {
            throw ProtocolParseException(ProtocolParseException.Reason.INVALID_MESSAGE)
        }

        return try {
            when (val type = typeElement.content) {
                "welcome" -> json.decodeFromString<WelcomeMessage>(line)
                "heartbeat" -> json.decodeFromString<HeartbeatMessage>(line)
                "snapshot" -> json.decodeFromString<SnapshotMessage>(line)
                "event" -> json.decodeFromString<EventMessage>(line)
                "error" -> json.decodeFromString<ServerErrorMessage>(line)
                "goodbye" -> json.decodeFromString<GoodbyeMessage>(line)
                "media.cover" -> json.decodeFromString<MediaCoverMessage>(line)
                else -> UnknownMessage(type)
            }
        } catch (error: SerializationException) {
            throw ProtocolParseException(ProtocolParseException.Reason.INVALID_MESSAGE, error)
        }
    }

    fun encode(message: ClientMessage): String = when (message) {
        is HelloMessage -> json.encodeToString(message)
        is ClientHeartbeatMessage -> json.encodeToString(message)
        is ClientErrorMessage -> json.encodeToString(message)
        is MediaCommandMessage -> json.encodeToString(message)
        is CoverRequestMessage -> json.encodeToString(message)
    } + "\n"
}

class ProtocolParseException(
    val reason: Reason,
    cause: Throwable? = null,
) : Exception("Protocol parse failed: $reason", cause) {
    enum class Reason {
        LINE_TOO_LONG,
        INVALID_JSON,
        INVALID_MESSAGE,
    }
}

class ProtocolLineReader(
    private val input: InputStream,
    private val maxBytes: Int = MAX_FRAME_BYTES,
) {
    fun readLine(): String? {
        val line = ByteArrayOutputStream()
        while (true) {
            val value = input.read()
            if (value == -1) {
                return if (line.size() == 0) null else decode(line.toByteArray())
            }
            if (value == '\n'.code) {
                val bytes = line.toByteArray()
                val frame = if (bytes.isNotEmpty() && bytes.last() == '\r'.code.toByte()) {
                    bytes.copyOf(bytes.size - 1)
                } else {
                    bytes
                }
                return decode(frame)
            }
            line.write(value)
            if (line.size() > maxBytes) {
                throw LineReadException("Protocol frame exceeds $maxBytes bytes")
            }
        }
    }

    private fun decode(bytes: ByteArray): String = try {
        StandardCharsets.UTF_8.newDecoder()
            .onMalformedInput(CodingErrorAction.REPORT)
            .onUnmappableCharacter(CodingErrorAction.REPORT)
            .decode(ByteBuffer.wrap(bytes))
            .toString()
    } catch (error: CharacterCodingException) {
        throw LineReadException("Protocol frame is not valid UTF-8", error)
    }
}

class LineReadException(
    message: String,
    cause: Throwable? = null,
) : IOException(message, cause)
