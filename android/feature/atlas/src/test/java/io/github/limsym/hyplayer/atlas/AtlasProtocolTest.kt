package io.github.limsym.hyplayer.atlas

import io.github.limsym.hyplayer.data.*
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class AtlasProtocolTest {
    private val huge = "9007199254740993"
    private val ids = listOf("11", huge, "22", "33", "22")
    private val source = LibrarySnapshot(Playlist("8", "Sample", 5, "999", "https://invalid.invalid/no-cover"), ids,
        mapOf("11" to Song("11", "Example", "Artist", cover = "https://invalid.invalid/no-cover")),
        mapOf("11" to SongTags(styles = listOf("摇滚"), checkedAt = 2), "22" to SongTags(checkedAt = 1),
            "33" to SongTags(checkedAt = 1, failedAt = 2, styles = listOf("流行"))), token = "current")

    private fun request() = AtlasProtocol.message("play").put("requestId", "17")
        .put("playlistId", "8").put("snapshotId", "current")
        .put("ids", JSONArray(listOf("ncm-song-$huge", "ncm-song-33"))).put("startId", "ncm-song-33")

    @Test fun endpointFrameVersionAndCommandAreRequired() {
        val page = AtlasProtocol.URL
        val host = AtlasProtocol.ORIGIN
        assertTrue(AtlasProtocol.trusted(host, true, page))
        assertFalse(AtlasProtocol.trusted(host, false, page))
        assertFalse(AtlasProtocol.trusted("$host.example.org", true, page))
        assertFalse(AtlasProtocol.trusted(host.replace("https:", "http:"), true, page))
        assertFalse(AtlasProtocol.trusted(host, true, "$page?source=other"))
        assertFalse(AtlasProtocol.trusted(host, true, null))
        for (invalid in listOf(request().put("v", 3), request().put("v", "1"), request().put("type", "openExternal"),
            request().put("requestId", ""), request().put("requestId", "1".repeat(65)))) {
            assertThrows(Exception::class.java) { AtlasProtocol.checkCommand(invalid) }
        }
    }

    @Test fun queueIsExactlyTheCheckedSubsetAndPinnedToTheSnapshot() {
        val selected = AtlasProtocol.selection(request(), source, false)
        assertEquals(listOf(huge, "33"), selected.ids)
        assertEquals(1, selected.index)
        assertEquals("current", selected.token)
        assertThrows(Exception::class.java) { AtlasProtocol.selection(request(), source, true) }
        for (bad in listOf(
            request().put("playlistId", "9"), request().put("snapshotId", "old"),
            request().put("startId", "ncm-song-11"),
            request().put("ids", JSONArray(listOf("ncm-song-33", "ncm-song-33"))),
            request().put("ids", JSONArray(listOf("ncm-song-33", "ncm-song-44"))),
            request().put("ids", JSONArray(listOf("ncm-song-33", "ncm-song-ncm-song-11"))),
            request().put("ids", JSONArray(listOf("ncm-song-33", 11))),
            request().put("ids", JSONArray()), request().put("startId", 33),
        )) assertThrows(Exception::class.java) { AtlasProtocol.selection(bad, source, false) }
    }

    @Test fun metadataDoesNotIncludeOwnerOrAnyCoverAndOnlyChangesAreSent() {
        val first = requireNotNull(AtlasProtocol.snapshot(source, null, false))
        assertFalse(first.toString().contains("invalid.invalid"))
        assertFalse(first.toString().contains("\"999\""))
        val tracks = first.getJSONArray("tracks")
        assertEquals(4, tracks.length())
        assertEquals("ncm-song-$huge", tracks.getJSONObject(1).getString("id"))
        assertTrue(tracks.getJSONObject(1).getBoolean("detailPending"))
        assertEquals(listOf("known", "pending", "known", "failed"),
            List(tracks.length()) { tracks.getJSONObject(it).getString("genreState") })
        assertEquals("流行", tracks.getJSONObject(3).getJSONArray("styles").getString(0))
        assertNull(AtlasProtocol.snapshot(source.copy(cached = true), source, false))
        val updated = source.copy(songs = source.songs + (huge to Song(huge, "Hydrated", "Artist")))
        val partial = requireNotNull(AtlasProtocol.snapshot(updated, source, false))
        assertEquals("genres", partial.getString("type"))
        val delta = partial.getJSONArray("tracks")
        assertEquals(1, delta.length())
        assertEquals("Hydrated", delta.getJSONObject(0).getString("title"))
        val next = requireNotNull(AtlasProtocol.snapshot(updated.copy(token = "new"), source, false))
        assertEquals("playlist", next.getString("type"))
        assertEquals(4, next.getJSONArray("tracks").length())
    }

    @Test fun fiveThousandTracksRetainOrderAcrossFramesAndSurrogatePairs() {
        val keys = List(5_000) { (it + 1).toString() }
        val snapshot = LibrarySnapshot(Playlist("5", "Fixture", keys.size, null), keys,
            keys.associateWith { Song(it, "🌊 海风 $it", "旋律") })
        val payload = requireNotNull(AtlasProtocol.snapshot(snapshot, null, false))
        val parts = AtlasFrames.encode(payload, "x")
        assertTrue(parts.size > 20)
        val reader = AtlasFrames()
        for (part in parts.dropLast(1)) {
            val text = JSONObject(part).getString("data")
            assertFalse(text.first().isLowSurrogate())
            assertFalse(text.last().isHighSurrogate())
            assertNull(reader.decode(part))
        }
        val loaded = requireNotNull(reader.decode(parts.last())).getJSONArray("tracks")
        assertEquals(keys.size, loaded.length())
        assertEquals("🌊 海风 5000", loaded.getJSONObject(4999).getString("title"))
    }

    @Test fun outOfOrderOrMixedFramesAreNeverApplied() {
        val reader = AtlasFrames()
        val parts = AtlasFrames.encode(request().put("padding", "x".repeat(80_000)), "A")
        assertEquals(3, parts.size)
        assertThrows(Exception::class.java) { reader.decode(parts[1]) }
        assertNull(reader.decode(parts[0]))
        assertThrows(Exception::class.java) { reader.decode(parts[2]) }
        assertNull(reader.decode(parts[0]))
        assertThrows(Exception::class.java) { reader.decode(JSONObject(parts[1]).put("transfer","B").toString()) }
        assertThrows(Exception::class.java) { reader.decode(JSONObject(parts[0]).put("total", 300).toString()) }
        assertEquals("play", reader.decode(request().toString())?.getString("type"))
    }
}
