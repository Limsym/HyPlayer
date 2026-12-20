package io.github.limsym.hyplayer.atlas

import io.github.limsym.hyplayer.data.LibrarySnapshot
import io.github.limsym.hyplayer.data.TagStatus
import io.github.limsym.hyplayer.data.validId
import org.json.JSONArray
import org.json.JSONObject

data class AtlasSelection(val ids: List<String>, val index: Int, val token: String)

internal object AtlasProtocol {
    const val ORIGIN = "https://appassets.androidplatform.net"
    const val URL = "$ORIGIN/assets/music-atlas/index.html"
    const val NAME = "HyAtlasNative"
    const val VERSION = 1
    const val PREFIX = "ncm-song-"
    private const val MAX_SONGS = 30_000
    private val commands = setOf("ready", "play", "saveState", "pending", "preferences", "retryTags",
        "import", "export", "restoreBackup", "back", "viewport")

    fun trusted(origin: String, mainFrame: Boolean, page: String?) =
        mainFrame && (origin == ORIGIN || origin == "$ORIGIN/") && page == URL

    fun checkCommand(message: JSONObject): String {
        require((message.opt("v") as? Number)?.toDouble() == VERSION.toDouble())
        val type = message.requiredText("type")
        require(type in commands)
        if (type == "play" || type == "saveState") {
            val request = message.requiredText("requestId")
            require(request.length in 1..64 && request.all { it in '0'..'9' })
        }
        return type
    }

    fun message(type: String): JSONObject = JSONObject().put("v", VERSION).put("type", type)

    fun document(state: AtlasRevision, type: String = "configuration", request: String? = null): JSONObject =
        message(type).put("revision", state.revision).apply {
            if (request != null) put("requestId", request)
            if (type != "saved") put("state", state.value.json())
            state.notice?.let { put("notice", it) }
        }

    private fun rawId(id: String): String {
        require(id.startsWith(PREFIX))
        return id.substring(PREFIX.length).also { require(validId(it)) }
    }

    fun selection(message: JSONObject, current: LibrarySnapshot, editor: Boolean): AtlasSelection {
        require(!editor && checkCommand(message) == "play")
        require(message.requiredText("playlistId") == current.playlist.id)
        require(current.token.isNotBlank() && message.requiredText("snapshotId") == current.token)
        val choices = message.getJSONArray("ids")
        require(choices.length() in 1..minOf(MAX_SONGS, current.uniqueIds.size))
        val allowed = current.uniqueIds.toHashSet()
        val ids = List(choices.length()) { i ->
            val key = rawId(choices.get(i) as String)
            require(allowed.remove(key))
            key
        }
        val start = rawId(message.requiredText("startId"))
        val index = ids.indexOf(start)
        require(index >= 0)
        return AtlasSelection(ids, index, current.token)
    }

    // A payload contains only rendered metadata. A cover URL, stream URL, owner and session never enter the page.
    fun snapshot(current: LibrarySnapshot, previous: LibrarySnapshot?, editor: Boolean): JSONObject? {
        val full = previous == null || previous.token != current.token ||
            previous.playlist != current.playlist || previous.uniqueIds != current.uniqueIds
        require(current.uniqueIds.size <= MAX_SONGS)
        val tracks = JSONArray()
        for (id in current.uniqueIds) {
            val song = current.songs[id]
            val tags = current.tags[id]
            if (!full && previous?.songs?.get(id) == song && previous?.tags?.get(id) == tags) continue
            require(validId(id) && (song == null || song.id == id))
            val state = when (tags?.status) {
                TagStatus.FAILED -> "failed"
                TagStatus.READY, TagStatus.EMPTY -> "known"
                else -> "pending"
            }
            tracks.put(JSONObject().put("id", PREFIX + id)
                .put("title", song?.title?.take(512) ?: "歌曲 $id")
                .put("artist", song?.artist.orEmpty().take(512)).put("album", song?.album.orEmpty().take(512))
                .put("detailPending", song == null)
                .put("styles", JSONArray(tags?.styles.orEmpty().filter { it.isNotBlank() && it.length <= 150 }.take(50)))
                .put("emotions", JSONArray(tags?.moods.orEmpty().take(30)))
                .put("genreState", state).put("emotionState", state))
        }
        if (!full && tracks.length() == 0) return null
        return message(if (full) "playlist" else "genres")
            .put("playlistId", if (editor) "song:" + current.uniqueIds.single() else current.playlist.id)
            .put("snapshotId", current.token).put("editor", editor)
            .put("name", current.playlist.name.take(512)).put("tracks", tracks)
    }
}

/** Bounded ordered frames; unfinished transfers never leak into the next navigation. */
internal class AtlasFrames {
    private var buffer = StringBuilder()
    private var transfer = ""
    private var next = 0
    private var expected = 0
    fun reset() { buffer = StringBuilder(); transfer = ""; next = 0; expected = 0 }

    fun decode(input: String): JSONObject? {
        try {
            require(input.length <= CHUNK * 6 + 256)
            val message = parseObject(input)
            require((message.opt("v") as? Number)?.toDouble() == 1.0)
            if (message.opt("type") != "chunk") {
                reset()
                require(input.length <= CHUNK)
                return message
            }
            val id = message.requiredText("transfer")
            val index = message.get("index") as Int
            val total = message.get("total") as Int
            val data = message.requiredText("data")
            require(id.length in 1..64 && data.length in 1..CHUNK && total in 1..MAX_CHUNKS && index in 0 until total)
            if (index == 0) { reset(); transfer = id; expected = total }
            require(id == transfer && total == expected && index == next)
            require(buffer.length + data.length <= MAX_DOCUMENT_BYTES + 4096)
            buffer.append(data)
            next++
            if (next != expected) return null
            val raw = buffer.toString()
            reset()
            return parseObject(raw).also { require(it.opt("type") != "chunk" && (it.opt("v") as? Number)?.toDouble() == 1.0) }
        } catch (error: Exception) {
            reset()
            throw error
        }
    }

    companion object {
        const val CHUNK = 32_768
        private const val MAX_CHUNKS = 256
        fun encode(message: JSONObject, transfer: String): List<String> {
            val raw = message.toString()
            if (raw.length <= CHUNK) return listOf(raw)
            require(raw.length <= CHUNK * MAX_CHUNKS)
            val parts = mutableListOf<String>()
            var start = 0
            while (start < raw.length) {
                var end = minOf(start + CHUNK, raw.length)
                if (end < raw.length && raw[end-1].isHighSurrogate()) end--
                parts.add(raw.substring(start, end))
                start = end
            }
            require(parts.size <= MAX_CHUNKS)
            return parts.mapIndexed { i, part ->
                AtlasProtocol.message("chunk").put("transfer", transfer).put("index", i)
                    .put("total", parts.size).put("data", part).toString()
            }
        }
    }
}
