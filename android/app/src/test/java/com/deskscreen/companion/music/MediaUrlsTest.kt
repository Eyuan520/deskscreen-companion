package com.deskscreen.companion.music

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class MediaUrlsTest {
    @Test
    fun acceptsHttpAndHttpsUrlsWithHosts() {
        assertTrue(MediaUrls.isSupported("http://127.0.0.1:17861/media/cover/abc"))
        assertTrue(MediaUrls.isSupported("https://cdn.example.com/cover.jpg"))
    }

    @Test
    fun rejectsBlankRelativeFileAndMalformedUrls() {
        assertFalse(MediaUrls.isSupported(null))
        assertFalse(MediaUrls.isSupported(""))
        assertFalse(MediaUrls.isSupported("/media/cover/abc"))
        assertFalse(MediaUrls.isSupported("file:///sdcard/cover.jpg"))
        assertFalse(MediaUrls.isSupported("ftp://example.com/cover.jpg"))
        assertFalse(MediaUrls.isSupported("http://"))
        assertFalse(MediaUrls.isSupported("not a url"))
    }

    @Test
    fun extractsTheLastPathSegmentAsFileName() {
        assertEquals("def.lrc", MediaUrls.fileName("http://127.0.0.1:17861/media/lyrics/def.lrc"))
        assertEquals("在线歌词", MediaUrls.fileName("http://127.0.0.1:17861/media/lyrics/"))
    }
}
