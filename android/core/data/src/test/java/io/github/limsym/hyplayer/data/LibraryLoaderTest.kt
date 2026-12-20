package io.github.limsym.hyplayer.data

import java.util.concurrent.TimeUnit
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class LibraryLoaderTest {
    @get:Rule val server = MockWebServer()

    @Test fun keeps2239TracksWhenOneDetailIsMissingThenOnlyRetriesThatId() = runBlocking {
        val ids = (1..2240).map(Int::toString)
        val found = linkedMapOf<String, Song>()
        val requests = mutableListOf<List<String>>()
        val provider = NeteaseProvider(server.url("/"), object : SessionStore {
            override fun read() = emptyList<okhttp3.Cookie>()
            override fun write(cookies: List<okhttp3.Cookie>) = Unit
        })
        suspend fun fill(skip: String?) {
            LibraryLoader.fill(ids, found.keys, fetch = { batch ->
                requests += batch
                val songs = JSONArray()
                batch.reversed().filterNot { it == skip }.forEach { id ->
                    songs.put(JSONObject().put("id", id.toLong()).put("name", "Track $id"))
                }
                server.enqueue(MockResponse().setBody(JSONObject().put("code", 200).put("songs", songs).toString()))
                provider.details(batch)
            }) { progress -> progress.songs.forEach { found[it.id] = it } }
        }
        fill("46")
        assertEquals(75, requests.size)
        assertEquals(2239, found.size)
        val ordered = ids.map { found[it]?.id }
        assertEquals(listOf("45", null, "47"), ordered.subList(44, 47))
        fill(null)
        assertEquals(76, server.requestCount)
        assertEquals(listOf("46"), requests.last())
        assertEquals(ids, ids.map { found[it]?.id })
    }

    @Test fun failedPagesDoNotEraseOtherDetailsAndStopAfterThreeNetworkFailures() = runBlocking {
        val progress = mutableListOf<DetailProgress>()
        LibraryLoader.fill((1..100).map(Int::toString), setOf("1"), 2, fetch = { page ->
            if ("2" in page) SongBatch(listOf(null, Song("3", "B", "")), listOf("2"))
            else throw NeteaseError(NeteaseError.Kind.NETWORK)
        }) { progress.add(it) }
        assertEquals(4, progress.size)
        assertEquals(8, progress.last().processed)
        assertEquals(99, progress.last().total)
        assertEquals("3", progress.first().songs.single().id)
        assertEquals(setOf("2"), progress.first().unavailable)
        assertEquals(NeteaseError.Kind.NETWORK, progress.last().error?.kind)
    }

    @Test fun directoryDeduplicatesByIdAndStopsEmptyAndRepeatingPages() {
        fun page(more: Boolean, vararg ids: Int) = DirectoryPage(ids.map { Playlist("$it", "Name", 4, null) }, ids.size, more)
        val calls = mutableListOf<Int>()
        val result = LibraryLoader.directory(2) { offset, _ ->
            calls.add(offset)
            when (offset) {
                0 -> page(true, 3, 1)
                2 -> page(true, 1, 2)
                else -> page(true, 1, 2)
            }
        }
        assertEquals(listOf(0, 2, 4), calls)
        assertEquals(listOf("3", "1", "2"), result.lists.map { it.id })
        assertFalse(result.complete)
        assertFalse(LibraryLoader.directory { _, _ -> page(true) }.complete)
        assertTrue(LibraryLoader.directory { _, _ -> page(false) }.complete)
    }

    @Test fun publicTagsAreCookieFreeDeduplicatedAndRespectMoodAllowlist() {
        fun creative(kind: String, vararg values: String) = JSONObject().put("creativeType", kind)
            .put("resources", JSONArray(values.map { JSONObject().put("uiElement",
                JSONObject().put("mainTitle", JSONObject().put("title", it))) }))
        val block = JSONObject().put("code", "SONG_PLAY_ABOUT_SONG_BASIC")
            .put("creatives", JSONArray().put(creative("songTag", "独立摇滚", "独立摇滚", "流行"))
                .put(creative("songBizTag", "白名单之外", "甜蜜", "活力", "甜蜜")))
        val endpoint = PublicTags(server.url("/api/song/play/about/block/page"))
        val body = JSONObject().put("code", 200).put("data", JSONObject().put("blocks", JSONArray().put(block)))
        server.enqueue(MockResponse().setBody(body.toString()).addHeader("Set-Cookie", "ignored=value; Path=/"))
        val tags = endpoint.fetch("41")
        assertEquals(listOf("独立摇滚", "流行"), tags.styles)
        assertEquals(listOf("甜蜜", "活力"), tags.moods)
        assertEquals(TagStatus.READY, tags.status)
        val request = server.takeRequest()
        assertEquals("/api/song/play/about/block/page?songId=41", request.path)
        assertNull(request.getHeader("Cookie"))
        server.enqueue(MockResponse().setBody("""{"code":200,"data":{"blocks":[]}}"""))
        assertEquals(TagStatus.EMPTY, endpoint.fetch("42").status)
        assertNull(server.takeRequest().getHeader("Cookie"))
        server.enqueue(MockResponse().setBody("""{"code":200,"data":{}}"""))
        assertThrows(NeteaseError::class.java) { endpoint.fetch("43") }
    }

    @Test fun failedRefreshKeepsStaleTagsAndBacksOffUntilManualRetry() {
        val old = SongTags(listOf("流行"), listOf("放松"), 100)
        val now = TimeUnit.DAYS.toMillis(31)
        assertTrue(old.shouldFetch(now))
        val failed = old.copy(failedAt = now)
        assertEquals(old.styles, failed.styles)
        assertEquals(TagStatus.FAILED, failed.status)
        assertFalse(failed.shouldFetch(now + 1))
        assertTrue(failed.shouldFetch(now + 1, retryFailures = true))
        assertEquals(TagStatus.PENDING, SongTags().status)
        assertTrue(SongTags().shouldFetch(now))
    }
}
