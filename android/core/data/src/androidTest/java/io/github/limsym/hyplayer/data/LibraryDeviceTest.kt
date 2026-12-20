package io.github.limsym.hyplayer.data

import android.os.SystemClock
import android.util.Log
import androidx.room.Room
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.flow.produceIn
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.*
import org.junit.Test

/** Uses only the library's standalone test package. It never opens the user's app database. */
class LibraryDeviceTest {
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext.also {
        require(it.packageName.endsWith(".test"))
    }

    @Test fun equalNamesDifferentOwnersAndMetadataClearing() {
        val database = Room.inMemoryDatabaseBuilder(context, LibraryDatabase::class.java).build()
        try {
            val dao = database.library()
            val id = "9007199254740993"
            for (owner in listOf("9", "10")) {
                val list = Playlist("22", "同名", 2, owner)
                dao.replaceDirectory(owner, listOf(DirectoryEntity.of(owner, 0, list)))
                dao.putIndex(IndexEntity.of(owner, PlaylistIndex(list, listOf(owner, id), emptyList())))
                dao.putSongs(listOf(SongEntity.of(owner, Song(id, "标题 $owner", "群星"))))
                dao.putLyrics(LyricsEntity(owner, id, "词 $owner", "", false, 1))
                dao.putRecent(RecentEntity(owner, id, "歌 $owner", "群星", "", null, 1000, 5))
            }
            dao.putTags(listOf(TagEntity.of(id, SongTags(listOf("器乐"), checkedAt = 2))))
            assertEquals("9", dao.directory("9").single().creatorId)
            assertEquals(listOf("10", id), dao.index("10", "22")!!.model().ids)
            assertEquals("标题 9", dao.songs("9", listOf(id)).single().title)
            assertEquals(TagStatus.READY, dao.tags(listOf(id)).single().model().status)
            dao.clearMetadata("9")
            assertNull(dao.index("9", "22"))
            assertNull(dao.lyrics("9", id))
            assertTrue(dao.tags(listOf(id)).isEmpty())
            assertEquals("词 10", dao.lyrics("10", id)!!.original)
            assertEquals("标题 10", dao.songs("10", listOf(id)).single().title)
            assertEquals("歌 9", dao.recent("9").single().title)
            for (i in 1..218) dao.putRecent(RecentEntity("9", i.toString(), "$i", "", "", null, 0, 100L+i))
            dao.pruneRecent("9")
            assertEquals((218 downTo 19).map(Int::toString), dao.recent("9").map { it.id })
            dao.clearRecent("9")
            assertTrue(dao.recent("9").isEmpty())
            assertEquals("歌 10", dao.recent("10").single().title)
        } finally {
            database.close()
        }
    }

    @Test fun liveRecentListMovesExistingSongsWithoutDuplicatesAndClears() = runBlocking {
        withTimeout(8_000) {
            val library = MusicLibrary.get(context)
            val guest = NeteaseProvider.get(context).session()
            library.clearRecent(guest)
            val history = library.recent(guest).produceIn(this)
            suspend fun next() = history.receive().map { it.id }
            try {
                assertTrue(next().isEmpty())
                library.rememberPlayed(guest, Song("1", "第一首", "甲"))
                assertEquals(listOf("1"), next())
                library.rememberPlayed(guest, Song("2", "第二首", "乙"))
                assertEquals(listOf("2","1"), next())
                library.rememberPlayed(guest, Song("1", "第一首", "甲"))
                assertEquals(listOf("1","2"), next())
                library.clearRecent(guest)
                assertTrue(next().isEmpty())
            } finally { history.cancel() }
        }
    }

    @Test fun cachedSnapshotsUseBoundedSqlPagesAndKeepOrder() = runBlocking {
        val session = NeteaseProvider.get(context).session()
        assertEquals("guest", session.owner)
        val library = MusicLibrary.get(context)
        val dao = LibraryDatabase.get(context).library()
        try {
            for (size in listOf(1000, 5000)) {
                val ids = List(size) { (9_007_199_254_740_993L + it).toString() }
                val playlist = Playlist(size.toString(), "样本 $size", size, null)
                dao.putIndex(IndexEntity.of("guest", PlaylistIndex(playlist, ids, emptyList())))
                dao.putSongs(ids.asReversed().map { SongEntity.of("guest", Song(it, "曲目 $it", "群星", "测试", durationMs = 180000)) })
                val tags = SongTags(listOf("流行", "摇滚"), listOf("平静"), checkedAt = System.currentTimeMillis())
                dao.putTags(ids.map { TagEntity.of(it, tags) })
                val timings = List(20) {
                    val start = SystemClock.elapsedRealtime()
                    val snapshot = checkNotNull(library.cached(session, playlist.id))
                    val elapsed = SystemClock.elapsedRealtime() - start
                    assertEquals(ids, snapshot.ids)
                    assertEquals(size, snapshot.tags.size)
                    assertEquals(size, snapshot.readyCount)
                    assertEquals(ids, snapshot.ids.map { snapshot.songOrPlaceholder(it).id })
                    assertEquals(TagStatus.READY, snapshot.tags[ids.last()]?.status)
                    elapsed
                }.sorted()
                Log.i("HyDeviceTest", "RoomCache n=$size samples=20 medianMs=${timings[9]} p95Ms=${timings[18]} maxMs=${timings.last()}")
            }
        } finally {
            dao.clearMetadata(session.owner)
        }
    }
}
