package com.deskscreen.companion.music

import java.net.URI

/**
 * Guards the network URLs sent by the PC companion. Only HTTP(S) links with a host are accepted,
 * which keeps malformed or local-file URLs from reaching the HTTP client.
 */
object MediaUrls {
    fun isSupported(url: String?): Boolean {
        if (url.isNullOrBlank()) return false
        return runCatching {
            val uri = URI(url)
            val scheme = uri.scheme?.lowercase()
            (scheme == "http" || scheme == "https") && !uri.host.isNullOrBlank()
        }.getOrDefault(false)
    }

    fun fileName(url: String): String = runCatching {
        URI(url).path?.substringAfterLast('/')?.takeIf { it.isNotBlank() }
    }.getOrNull() ?: "在线歌词"
}
