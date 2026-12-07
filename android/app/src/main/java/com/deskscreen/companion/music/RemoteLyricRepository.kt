package com.deskscreen.companion.music

import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

data class RemoteLyrics(
    val fileName: String,
    val lines: List<LrcLine>,
)

/**
 * Downloads synchronized LRC lyrics from the URL published by the PC companion.
 * Local LRC matching remains the fallback when the download fails or yields no timed lines.
 */
class RemoteLyricRepository {
    private val parser = LrcParser()
    private val cache = object : LinkedHashMap<String, RemoteLyrics>(MAX_CACHE_ENTRIES, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, RemoteLyrics>?): Boolean =
            size > MAX_CACHE_ENTRIES
    }

    suspend fun load(url: String): RemoteLyrics? = withContext(Dispatchers.IO) {
        if (!MediaUrls.isSupported(url)) return@withContext null
        synchronized(cache) { cache[url] }?.let { return@withContext it }

        val bytes = download(url) ?: return@withContext null
        val lines = parser.parse(bytes)
        if (lines.isEmpty()) return@withContext null

        val result = RemoteLyrics(MediaUrls.fileName(url), lines)
        synchronized(cache) { cache[url] = result }
        result
    }

    private fun download(url: String): ByteArray? = runCatching {
        val connection = (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = CONNECT_TIMEOUT_MS
            readTimeout = READ_TIMEOUT_MS
            instanceFollowRedirects = true
            requestMethod = "GET"
            setRequestProperty("Accept", "text/plain, application/octet-stream")
        }
        try {
            if (connection.responseCode !in 200..299) return@runCatching null
            if (connection.contentLengthLong > MAX_LYRIC_BYTES) return@runCatching null
            connection.inputStream.use { readLimited(it) }
        } finally {
            connection.disconnect()
        }
    }.getOrNull()

    private fun readLimited(input: InputStream): ByteArray? {
        val output = ByteArrayOutputStream()
        val buffer = ByteArray(8 * 1024)
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            if (output.size() + read > MAX_LYRIC_BYTES) return null
            output.write(buffer, 0, read)
        }
        return output.toByteArray().takeIf { it.isNotEmpty() }
    }

    private companion object {
        const val MAX_CACHE_ENTRIES = 16
        const val MAX_LYRIC_BYTES = 512 * 1024
        const val CONNECT_TIMEOUT_MS = 3_000
        const val READ_TIMEOUT_MS = 6_000
    }
}
