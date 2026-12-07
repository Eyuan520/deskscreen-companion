package com.deskscreen.companion.music

import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.Charset
import java.nio.charset.CodingErrorAction

data class LrcLine(
    val timeSeconds: Double,
    val text: String,
)

fun activeLyricIndex(lines: List<LrcLine>, positionSeconds: Double): Int {
    if (lines.isEmpty() || !positionSeconds.isFinite()) return -1
    var low = 0
    var high = lines.lastIndex
    var active = -1
    while (low <= high) {
        val middle = (low + high) ushr 1
        if (lines[middle].timeSeconds <= positionSeconds) {
            active = middle
            low = middle + 1
        } else {
            high = middle - 1
        }
    }
    return active
}

class LrcParser {
    fun parse(bytes: ByteArray): List<LrcLine> = parse(decode(bytes))

    fun parse(text: String): List<LrcLine> {
        val lines = text.removePrefix("\uFEFF").lineSequence().toList()
        val rawEntries = mutableListOf<LrcLine>()
        var offsetMs = 0.0

        for (line in lines) {
            val trimmed = line.trim()
            if (trimmed.isEmpty()) continue

            val tag = TAG_PATTERN.matchEntire(trimmed)
            if (tag != null) {
                if (tag.groupValues[1].equals("offset", ignoreCase = true)) {
                    tag.groupValues[2].trim().toDoubleOrNull()?.let { offsetMs = it }
                }
                continue
            }

            var rest = trimmed
            var invalidTimestamp = false
            val timestamps = mutableListOf<Double>()
            while (true) {
                val match = TIMESTAMP_PATTERN.find(rest) ?: break
                if (rest.substring(0, match.range.first).isNotBlank()) break
                val timestamp = parseTimestamp(match)
                if (timestamp == null) {
                    invalidTimestamp = true
                    break
                }
                timestamps += timestamp
                rest = rest.substring(match.range.last + 1).trimStart()
            }
            if (invalidTimestamp || timestamps.isEmpty()) continue
            for (timestamp in timestamps) {
                rawEntries += LrcLine(timestamp, rest)
            }
        }

        return rawEntries
            .map { line ->
                LrcLine(
                    timeSeconds = (line.timeSeconds * 1000.0 - offsetMs).coerceAtLeast(0.0) / 1000.0,
                    text = line.text,
                )
            }
            .sortedBy { it.timeSeconds }
    }

    private fun parseTimestamp(match: MatchResult): Double? {
        val hours = match.groupValues[1].takeIf { it.isNotEmpty() }?.toIntOrNull() ?: 0
        val minutes = match.groupValues[2].toIntOrNull() ?: return null
        val seconds = match.groupValues[3].toIntOrNull() ?: return null
        if (minutes > 59 || seconds > 59) return null
        val fractionText = match.groupValues[4]
        val fraction = if (fractionText.isEmpty()) {
            0.0
        } else {
            fractionText.padEnd(3, '0').toInt() / 1000.0
        }
        return hours * 3600.0 + minutes * 60.0 + seconds + fraction
    }

    private fun decode(bytes: ByteArray): String {
        val utf8 = Charsets.UTF_8.newDecoder()
            .onMalformedInput(CodingErrorAction.REPORT)
            .onUnmappableCharacter(CodingErrorAction.REPORT)
        try {
            return utf8.decode(ByteBuffer.wrap(bytes)).toString()
        } catch (_: CharacterCodingException) {
            return Charset.forName("GB18030").newDecoder()
                .onMalformedInput(CodingErrorAction.REPLACE)
                .onUnmappableCharacter(CodingErrorAction.REPLACE)
                .decode(ByteBuffer.wrap(bytes))
                .toString()
        }
    }

    private companion object {
        val TIMESTAMP_PATTERN = Regex(
            "\\[(?:(\\d{1,3}):)?(\\d{1,3}):(\\d{2})(?:[.,](\\d{1,3}))?\\]",
        )
        val TAG_PATTERN = Regex("\\[([A-Za-z]+):(.*)]")
    }
}
