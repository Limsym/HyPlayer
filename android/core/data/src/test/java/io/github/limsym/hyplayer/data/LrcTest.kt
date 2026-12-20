package io.github.limsym.hyplayer.data

import org.junit.Assert.*
import org.junit.Test

class LrcTest {
    @Test fun preservesShortPhrasesEqualTimestampsAndSeekInEitherDirection() {
        val original = """
            {"time":0,"c":[{"tx":"author"}]}
            [00:01.000]A
            [00:01.04]B
            [00:01.04]Harmony
            [00:01.04]B
            [00:03.1][01:00]C
        """.trimIndent()
        val translation = "[00:01.040]乙\n[00:03.150]丙"
        val lyrics = Lrc.parse(LyricsText(original, translation))
        assertEquals(listOf(1000L, 1040L, 3100L, 60000L), lyrics.lines.map(LyricLine::atMs))
        assertEquals("B\nHarmony", lyrics.lines[1].text)
        assertEquals(listOf(null, "乙", "丙", null), lyrics.lines.map { it.translation })
        assertEquals(-1, lyrics.activeIndex(999))
        assertEquals(0, lyrics.activeIndex(1000))
        assertEquals(3, lyrics.activeIndex(80000))
        assertEquals(1, lyrics.activeIndex(1060))
    }

    @Test fun plainInstrumentalEmptyAndOffsetAreDistinct() {
        assertTrue(Lrc.parse(LyricsText("[00:00.000]纯音乐，请欣赏")).instrumental)
        assertTrue(Lrc.parse(LyricsText("", instrumental = true)).instrumental)
        assertFalse(Lrc.parse(LyricsText("")).instrumental)
        assertEquals("One\nTwo", Lrc.parse(LyricsText("[ar:Artist]\nOne\nTwo")).plain)
        assertEquals(950L, Lrc.parse(LyricsText("[offset:+50]\n[00:01]Word")).lines.single().atMs)
    }
}
