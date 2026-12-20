package io.github.limsym.hyplayer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class InputIdsTest {
    @Test fun acceptsNetEaseDesktopAndSharedLinksWithoutOpeningThem() {
        for (input in listOf(" 3778678 ", "https://music.163.com/playlist?id=3778678",
            "https://music.163.com/#/playlist?id=3778678&userid=43",
            "分享歌单《测试》：https://y.music.163.com/m/playlist?id=3778678&uct=test（来自网易云音乐）",
            "https://music.163.com/playlist/detail?foo=5&id=3778678",
            "(https://music.163.com/#/playlist/detail?id=3778678)")) {
            assertEquals(input, listOf("3778678"), enteredIds(input, false))
        }
    }

    @Test fun rejectsAmbiguousForeignAndIncompleteLinks() {
        for (input in listOf("001", "-5", "https://music.163.com.evil.example/playlist?id=1",
            "https://music.163.com/song?id=1", "https://music.163.com/playlist?id=1&id=2",
            "https://music.163.com/playlist?id=3.14", "https://music.163.com/playlist?userid=42",
            "https://music.163.com/playlist?name=id=12", "https://163cn.tv/test")) {
            assertTrue(input, enteredIds(input, false).isEmpty())
        }
    }

    @Test fun explicitSongOrderAndStringPrecisionSurvive() {
        assertEquals(listOf("5","9007199254740993","5"), enteredIds("5，9007199254740993、5", true))
        assertTrue(enteredIds("5 0002", true).isEmpty())
        assertTrue(enteredIds((1..31).joinToString(","), true).isEmpty())
    }
}
