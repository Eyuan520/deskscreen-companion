package com.deskscreen.companion.music

import java.nio.charset.Charset
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class LrcParserTest {
    private val parser = LrcParser()

    @Test
    fun parsesMultipleTimestampsAndSortsLines() {
        val lines = parser.parse(
            """
            [00:20.00][00:05.50]重复句
            [00:10.25]第一句
            [00:20.00]结尾
            """.trimIndent(),
        )

        assertEquals(4, lines.size)
        assertEquals(5.5, lines[0].timeSeconds, 0.0001)
        assertEquals("重复句", lines[0].text)
        assertEquals(10.25, lines[1].timeSeconds, 0.0001)
        assertEquals(20.0, lines[2].timeSeconds, 0.0001)
        assertEquals(20.0, lines[3].timeSeconds, 0.0001)
    }

    @Test
    fun appliesPositiveAndNegativeOffsetAndStripsUtf8Bom() {
        val positive = parser.parse("\uFEFF[offset:+500]\n[00:01.000]一\n[00:02.000]二")
        val negative = parser.parse("[offset:-500]\n[00:01.000]一\n[00:02.000]二")

        assertEquals(0.5, positive[0].timeSeconds, 0.0001)
        assertEquals(1.5, positive[1].timeSeconds, 0.0001)
        assertEquals(1.5, negative[0].timeSeconds, 0.0001)
        assertEquals(2.5, negative[1].timeSeconds, 0.0001)
    }

    @Test
    fun ignoresMetadataAndMalformedLines() {
        val lines = parser.parse(
            """
            [ti:歌曲]
            [ar:歌手]
            [offset:not-a-number]
            [00:aa]坏时间
            [00:99.00]坏秒数
            没有时间戳
            [00:01.00]有效
            """.trimIndent(),
        )

        assertEquals(1, lines.size)
        assertEquals("有效", lines.single().text)
    }

    @Test
    fun fallsBackToGb18030WhenUtf8DecodingFails() {
        val bytes = "[00:01.00]晴天\n[00:02.00]再见".toByteArray(Charset.forName("GB18030"))

        val lines = parser.parse(bytes)

        assertEquals(2, lines.size)
        assertEquals("晴天", lines[0].text)
        assertEquals("再见", lines[1].text)
    }

    @Test
    fun findsActiveLyricFromInterpolatedPosition() {
        val lines = parser.parse("[00:01.000]一\n[00:02.500]二\n[00:04.000]三")

        assertEquals(-1, activeLyricIndex(lines, 0.5))
        assertEquals(0, activeLyricIndex(lines, 1.0))
        assertEquals(0, activeLyricIndex(lines, 2.499))
        assertEquals(1, activeLyricIndex(lines, 2.5))
        assertEquals(2, activeLyricIndex(lines, 99.0))
        assertEquals(-1, activeLyricIndex(emptyList(), 1.0))
        assertEquals(-1, activeLyricIndex(lines, Double.NaN))
    }

    @Test
    fun supportsHourTimestampsAndClampsNegativeShiftedTimesToZero() {
        val lines = parser.parse("[offset:+1500]\n[01:02:03.5]晚\n[00:00.250]早")

        assertEquals(0.0, lines[0].timeSeconds, 0.0001)
        assertEquals(3722.0, lines[1].timeSeconds, 0.0001)
        assertTrue(lines.all { it.timeSeconds >= 0.0 })
    }
}
