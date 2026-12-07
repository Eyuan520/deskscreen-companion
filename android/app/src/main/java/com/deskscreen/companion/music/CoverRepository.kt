package com.deskscreen.companion.music

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.deskscreen.companion.protocol.MediaCoverMessage
import java.io.File
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

class CoverRepository(context: Context) {
    private val appContext = context.applicationContext
    private val cacheDirectory = File(appContext.cacheDir, "covers")
    private val remoteCacheDirectory = File(appContext.cacheDir, "covers-remote")
    private val assembler = CoverChunkAssembler()
    private val mutex = Mutex()

    suspend fun save(message: MediaCoverMessage): Boolean = mutex.withLock {
        when (val result = assembler.add(message)) {
            is CoverAssemblyResult.Pending -> false
            is CoverAssemblyResult.Invalid -> false
            is CoverAssemblyResult.Complete -> withContext(Dispatchers.IO) {
                writeCover(result.cover)
            }
        }
    }

    suspend fun clear() {
        mutex.withLock {
            assembler.clear()
        }
    }

    suspend fun load(coverId: String): Bitmap? = withContext(Dispatchers.IO) {
        val file = cacheFile(coverId) ?: return@withContext null
        if (!file.isFile) return@withContext null
        runCatching { BitmapFactory.decodeFile(file.absolutePath) }.getOrNull()
    }

    suspend fun loadRemote(url: String): Bitmap? = withContext(Dispatchers.IO) {
        if (!MediaUrls.isSupported(url)) return@withContext null
        val cacheFile = remoteCacheFile(url)
        if (cacheFile.isFile && cacheFile.length() > 0) {
            decodeSampled(cacheFile)?.let { return@withContext it }
            cacheFile.delete()
        }

        val bytes = download(url) ?: return@withContext null
        if (bytes.isEmpty() || bytes.size > MAX_REMOTE_COVER_BYTES) return@withContext null
        runCatching {
            remoteCacheDirectory.mkdirs()
            val temporary = File.createTempFile("cover-", ".tmp", remoteCacheDirectory)
            try {
                temporary.writeBytes(bytes)
                if (!temporary.renameTo(cacheFile)) {
                    temporary.copyTo(cacheFile, overwrite = true)
                }
            } finally {
                temporary.delete()
            }
        }
        decodeSampled(cacheFile)
    }

    private fun download(url: String): ByteArray? = runCatching {
        val connection = (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = REMOTE_CONNECT_TIMEOUT_MS
            readTimeout = REMOTE_READ_TIMEOUT_MS
            instanceFollowRedirects = true
            requestMethod = "GET"
            setRequestProperty("Accept", "image/*")
        }
        try {
            if (connection.responseCode !in 200..299) return@runCatching null
            if (connection.contentLengthLong > MAX_REMOTE_COVER_BYTES) return@runCatching null
            connection.inputStream.use { readLimited(it) }
        } finally {
            connection.disconnect()
        }
    }.getOrNull()

    private fun readLimited(input: InputStream): ByteArray? {
        val output = java.io.ByteArrayOutputStream()
        val buffer = ByteArray(16 * 1024)
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            if (output.size() + read > MAX_REMOTE_COVER_BYTES) return null
            output.write(buffer, 0, read)
        }
        return output.toByteArray().takeIf { it.isNotEmpty() }
    }

    private fun decodeSampled(file: File): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.absolutePath, bounds)
        val options = BitmapFactory.Options().apply {
            inSampleSize = calculateSampleSize(bounds.outWidth, bounds.outHeight)
        }
        return runCatching { BitmapFactory.decodeFile(file.absolutePath, options) }.getOrNull()
    }

    private fun calculateSampleSize(width: Int, height: Int): Int {
        if (width <= 0 || height <= 0) return 1
        var sample = 1
        while (maxOf(width, height) / sample > MAX_REMOTE_COVER_DIMENSION) {
            sample *= 2
        }
        return sample
    }

    private fun remoteCacheFile(url: String): File {
        val digest = MessageDigest.getInstance("SHA-256").digest(url.toByteArray(Charsets.UTF_8))
        val name = digest.joinToString(separator = "") { "%02x".format(it) }
        return File(remoteCacheDirectory, "$name.img")
    }

    private fun writeCover(cover: AssembledCover): Boolean {
        val target = cacheFile(cover.coverId) ?: return false
        if (cover.bytes.isEmpty() || cover.bytes.size > MAX_COVER_BYTES) return false
        return runCatching {
            cacheDirectory.mkdirs()
            val temporary = File.createTempFile("cover-", ".tmp", cacheDirectory)
            try {
                temporary.writeBytes(cover.bytes)
                if (!temporary.renameTo(target)) {
                    temporary.copyTo(target, overwrite = true)
                }
            } finally {
                temporary.delete()
            }
        }.isSuccess
    }

    private fun cacheFile(coverId: String): File? {
        if (!coverId.matches(Regex("[A-Za-z0-9_-]{1,128}"))) return null
        return File(cacheDirectory, "$coverId.img")
    }

    private companion object {
        const val MAX_COVER_BYTES = 512 * 1024
        const val MAX_REMOTE_COVER_BYTES = 8 * 1024 * 1024
        const val MAX_REMOTE_COVER_DIMENSION = 2048
        const val REMOTE_CONNECT_TIMEOUT_MS = 3_000
        const val REMOTE_READ_TIMEOUT_MS = 8_000
    }
}
