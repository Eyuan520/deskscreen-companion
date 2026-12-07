package com.deskscreen.companion.music

import com.deskscreen.companion.protocol.MediaCoverMessage
import java.util.Base64
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class CoverChunkAssemblerTest {
    private val assembler = CoverChunkAssembler()

    @Test
    fun acceptsLegacySingleChunkWithDefaultMetadata() {
        val bytes = "cover".toByteArray()

        val result = assembler.add(message(bytes))

        assertTrue(result is CoverAssemblyResult.Complete)
        val cover = (result as CoverAssemblyResult.Complete).cover
        assertEquals("cover-1", cover.coverId)
        assertEquals("image/jpeg", cover.mimeType)
        assertEquals(0, cover.width)
        assertEquals(0, cover.height)
        assertArrayEquals(bytes, cover.bytes)
    }

    @Test
    fun reassemblesOutOfOrderChunksAndVerifiesTotalBytes() {
        val bytes = byteArrayOf(0, 1, 2, 3, 4, 5)

        val first = assembler.add(
            message(
                bytes = bytes.copyOfRange(3, 6),
                chunkIndex = 1,
                chunkCount = 2,
                totalBytes = bytes.size,
            ),
        )
        val second = assembler.add(
            message(
                bytes = bytes.copyOfRange(0, 3),
                chunkIndex = 0,
                chunkCount = 2,
                totalBytes = bytes.size,
            ),
        )

        assertEquals(CoverAssemblyResult.Pending, first)
        assertTrue(second is CoverAssemblyResult.Complete)
        assertArrayEquals(bytes, (second as CoverAssemblyResult.Complete).cover.bytes)
    }

    @Test
    fun keepsTransfersForDifferentCoverIdsIndependent() {
        assembler.add(message(byteArrayOf(1, 2), coverId = "cover-1", chunkCount = 2, totalBytes = 4))
        val other = assembler.add(
            message(byteArrayOf(5, 6), coverId = "cover-2", totalBytes = 2),
        )
        val first = assembler.add(
            message(byteArrayOf(3, 4), coverId = "cover-1", chunkIndex = 1, chunkCount = 2, totalBytes = 4),
        )

        assertTrue(other is CoverAssemblyResult.Complete)
        assertEquals("cover-2", (other as CoverAssemblyResult.Complete).cover.coverId)
        assertTrue(first is CoverAssemblyResult.Complete)
        assertArrayEquals(byteArrayOf(1, 2, 3, 4), (first as CoverAssemblyResult.Complete).cover.bytes)
    }

    @Test
    fun rejectsCompletedAssemblyWithWrongTotalBytes() {
        val first = assembler.add(
            message(byteArrayOf(1, 2), chunkIndex = 0, chunkCount = 2, totalBytes = 5),
        )
        val second = assembler.add(
            message(byteArrayOf(3, 4), chunkIndex = 1, chunkCount = 2, totalBytes = 5),
        )

        assertEquals(CoverAssemblyResult.Pending, first)
        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.SIZE_MISMATCH),
            second,
        )
    }

    @Test
    fun rejectsChunkLargerThanProtocolLimit() {
        val bytes = ByteArray(40 * 1024 + 1)

        val result = assembler.add(message(bytes, totalBytes = bytes.size))

        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.CHUNK_TOO_LARGE),
            result,
        )
    }

    @Test
    fun rejectsTotalSizeAboveProtocolLimit() {
        val result = assembler.add(message(byteArrayOf(1), totalBytes = 512 * 1024 + 1))

        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.INVALID_TOTAL_BYTES),
            result,
        )
    }

    @Test
    fun rejectsInvalidChunkCoordinates() {
        val invalidCount = assembler.add(message(byteArrayOf(1), chunkCount = 0))
        val invalidIndex = assembler.add(message(byteArrayOf(1), chunkIndex = 1, chunkCount = 1))

        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.INVALID_CHUNK_COUNT),
            invalidCount,
        )
        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.INVALID_CHUNK_INDEX),
            invalidIndex,
        )
    }

    @Test
    fun ignoresIdenticalDuplicateAndRejectsConflictingDuplicate() {
        assembler.add(message(byteArrayOf(1, 2), chunkCount = 2, totalBytes = 4))

        val duplicate = assembler.add(message(byteArrayOf(1, 2), chunkCount = 2, totalBytes = 4))
        val conflict = assembler.add(message(byteArrayOf(1, 3), chunkCount = 2, totalBytes = 4))

        assertEquals(CoverAssemblyResult.Pending, duplicate)
        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.CHUNK_CONFLICT),
            conflict,
        )
    }

    @Test
    fun rejectsMetadataChangesWithinSameCover() {
        assembler.add(message(byteArrayOf(1, 2), chunkCount = 2, totalBytes = 4))

        val result = assembler.add(
            message(byteArrayOf(3, 4), chunkIndex = 1, chunkCount = 2, totalBytes = 4, width = 64, height = 64),
        )

        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.METADATA_MISMATCH),
            result,
        )
    }

    @Test
    fun rejectsMalformedBase64AndInvalidDimensions() {
        val invalidBase64 = assembler.add(message(byteArrayOf(1), dataBase64 = "not-base64!"))
        val invalidDimensions = assembler.add(message(byteArrayOf(1), width = 32, height = 0))

        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.INVALID_BASE64),
            invalidBase64,
        )
        assertEquals(
            CoverAssemblyResult.Invalid(CoverAssemblyResult.Invalid.Reason.INVALID_DIMENSIONS),
            invalidDimensions,
        )
    }

    @Test
    fun removesIncompleteTransferDuringCleanup() {
        assembler.add(message(byteArrayOf(1, 2), chunkCount = 2, totalBytes = 4))

        assembler.remove("cover-1")
        val result = assembler.add(
            message(byteArrayOf(3, 4), chunkIndex = 1, chunkCount = 2, totalBytes = 4),
        )

        assertEquals(CoverAssemblyResult.Pending, result)
        assembler.clear()
    }

    @Test
    fun completedTransferIsRemovedFromPendingState() {
        assembler.add(message(byteArrayOf(1, 2), chunkCount = 2, totalBytes = 4))
        val complete = assembler.add(
            message(byteArrayOf(3, 4), chunkIndex = 1, chunkCount = 2, totalBytes = 4),
        )

        assertTrue(complete is CoverAssemblyResult.Complete)
        val duplicateTail = assembler.add(
            message(byteArrayOf(3, 4), chunkIndex = 1, chunkCount = 2, totalBytes = 4),
        )
        assertEquals(CoverAssemblyResult.Pending, duplicateTail)
    }

    private fun message(
        bytes: ByteArray,
        coverId: String = "cover-1",
        chunkIndex: Int = 0,
        chunkCount: Int = 1,
        totalBytes: Int = 0,
        width: Int = 0,
        height: Int = 0,
        dataBase64: String = Base64.getEncoder().encodeToString(bytes),
    ) = MediaCoverMessage(
        coverId = coverId,
        mimeType = "image/jpeg",
        dataBase64 = dataBase64,
        width = width,
        height = height,
        totalBytes = totalBytes,
        chunkIndex = chunkIndex,
        chunkCount = chunkCount,
    )
}
