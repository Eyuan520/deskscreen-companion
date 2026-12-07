package com.deskscreen.companion.music

import com.deskscreen.companion.protocol.MediaCoverMessage
import java.util.Base64

data class AssembledCover(
    val coverId: String,
    val mimeType: String,
    val width: Int,
    val height: Int,
    val bytes: ByteArray,
)

sealed interface CoverAssemblyResult {
    data object Pending : CoverAssemblyResult

    data class Complete(val cover: AssembledCover) : CoverAssemblyResult

    data class Invalid(val reason: Reason) : CoverAssemblyResult {
        enum class Reason {
            INVALID_COVER_ID,
            INVALID_MIME_TYPE,
            INVALID_DIMENSIONS,
            INVALID_CHUNK_COUNT,
            INVALID_CHUNK_INDEX,
            INVALID_TOTAL_BYTES,
            INVALID_BASE64,
            CHUNK_TOO_LARGE,
            METADATA_MISMATCH,
            CHUNK_CONFLICT,
            SIZE_MISMATCH,
        }
    }
}

class CoverChunkAssembler {
    private data class PendingCover(
        val mimeType: String,
        val width: Int,
        val height: Int,
        val totalBytes: Int,
        val chunkCount: Int,
        val chunks: MutableMap<Int, ByteArray> = mutableMapOf(),
        var receivedBytes: Int = 0,
    )

    private val pending = linkedMapOf<String, PendingCover>()

    fun add(message: MediaCoverMessage): CoverAssemblyResult {
        val coverIdError = if (message.coverId.matches(COVER_ID_PATTERN)) null else {
            CoverAssemblyResult.Invalid.Reason.INVALID_COVER_ID
        }
        if (coverIdError != null) return invalid(coverIdError)

        val mimeType = message.mimeType.substringBefore(';').trim().lowercase()
        if (!mimeType.startsWith("image/") || mimeType.length <= "image/".length) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_MIME_TYPE)
        }
        if (!validDimensions(message.width, message.height)) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_DIMENSIONS)
        }
        if (message.chunkCount !in 1..MAX_CHUNK_COUNT) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_CHUNK_COUNT)
        }
        if (message.chunkIndex !in 0 until message.chunkCount) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_CHUNK_INDEX)
        }
        if (message.totalBytes < 0 || message.totalBytes > MAX_COVER_BYTES) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_TOTAL_BYTES)
        }
        if (message.chunkCount > 1 && message.totalBytes == 0) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_TOTAL_BYTES)
        }

        val chunk = try {
            Base64.getDecoder().decode(message.dataBase64)
        } catch (_: IllegalArgumentException) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_BASE64)
        }
        if (chunk.isEmpty()) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.INVALID_BASE64)
        }
        if (chunk.size > MAX_CHUNK_BYTES) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.CHUNK_TOO_LARGE)
        }

        val existing = pending[message.coverId]
        val totalBytes = if (message.totalBytes > 0) message.totalBytes else chunk.size
        if (existing != null && (
                existing.mimeType != mimeType ||
                    existing.width != message.width ||
                    existing.height != message.height ||
                    existing.totalBytes != totalBytes ||
                    existing.chunkCount != message.chunkCount
                )
        ) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.METADATA_MISMATCH)
        }

        val assembly = existing ?: PendingCover(
            mimeType = mimeType,
            width = message.width,
            height = message.height,
            totalBytes = totalBytes,
            chunkCount = message.chunkCount,
        ).also { pending[message.coverId] = it }

        val duplicate = assembly.chunks[message.chunkIndex]
        if (duplicate != null) {
            return if (duplicate.contentEquals(chunk)) {
                CoverAssemblyResult.Pending
            } else {
                invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.CHUNK_CONFLICT)
            }
        }
        if (assembly.receivedBytes + chunk.size > assembly.totalBytes) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.SIZE_MISMATCH)
        }

        assembly.chunks[message.chunkIndex] = chunk
        assembly.receivedBytes += chunk.size
        if (assembly.chunks.size < assembly.chunkCount) {
            cleanupPending()
            return CoverAssemblyResult.Pending
        }
        if (assembly.receivedBytes != assembly.totalBytes) {
            return invalidFor(message.coverId, CoverAssemblyResult.Invalid.Reason.SIZE_MISMATCH)
        }

        val bytes = ByteArray(assembly.totalBytes)
        var offset = 0
        for (index in 0 until assembly.chunkCount) {
            val part = assembly.chunks.getValue(index)
            part.copyInto(bytes, destinationOffset = offset)
            offset += part.size
        }
        pending.remove(message.coverId)
        return CoverAssemblyResult.Complete(
            AssembledCover(
                coverId = message.coverId,
                mimeType = assembly.mimeType,
                width = assembly.width,
                height = assembly.height,
                bytes = bytes,
            ),
        )
    }

    fun remove(coverId: String) {
        pending.remove(coverId)
    }

    fun clear() {
        pending.clear()
    }

    private fun invalid(reason: CoverAssemblyResult.Invalid.Reason): CoverAssemblyResult.Invalid =
        CoverAssemblyResult.Invalid(reason)

    private fun invalidFor(
        coverId: String,
        reason: CoverAssemblyResult.Invalid.Reason,
    ): CoverAssemblyResult.Invalid {
        pending.remove(coverId)
        return invalid(reason)
    }

    private fun cleanupPending() {
        while (pending.size > MAX_PENDING_COVERS) {
            pending.remove(pending.keys.first())
        }
    }

    private fun validDimensions(width: Int, height: Int): Boolean =
        (width == 0 && height == 0) || (width in 1..MAX_COVER_DIMENSION && height in 1..MAX_COVER_DIMENSION)

    private companion object {
        val COVER_ID_PATTERN = Regex("[A-Za-z0-9_-]{1,128}")
        const val MAX_CHUNK_BYTES = 40 * 1024
        const val MAX_COVER_BYTES = 512 * 1024
        const val MAX_COVER_DIMENSION = 1024
        const val MAX_CHUNK_COUNT = 128
        const val MAX_PENDING_COVERS = 16
    }
}
