package io.github.limsym.hyplayer.data

import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ExecutionException
import java.util.concurrent.FutureTask
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import org.json.JSONArray
import org.json.JSONObject

/** Canonical IDs stay strings across JSON, Media3 and the WebView, including IDs above 2^53. */
fun validId(id: String): Boolean =
    id.length in 1..19 && id.all { it in '0'..'9' } && id.toLongOrNull()?.let { it > 0 && it.toString() == id } == true

data class Song(
    val id: String, val title: String, val artist: String, val album: String = "",
    val cover: String? = null, val durationMs: Long = 0,
) {
    init { require(validId(id)) }
    val mediaId get() = "ncm-song-$id"
}

data class Account(val nickname: String, val uid: String?)
data class Session(val generation: Long, val account: Account?) {
    val owner: String get() = account?.uid ?: "guest"
}

data class SongBatch(val ordered: List<Song?>, val missing: List<String>) {
    val found: List<Song> get() = ordered.filterNotNull()
}

data class Playlist(
    val id: String, val name: String, val count: Int, val creatorId: String?, val cover: String? = null,
    val specialType: Int = 0, val updatedAt: Long = 0,
) {
    init { require(validId(id)) }
    fun ownedBy(uid: String) = creatorId == uid
}

data class DirectoryPage(val playlists: List<Playlist>, val received: Int, val more: Boolean)
data class PlaylistIndex(val playlist: Playlist, val ids: List<String>, val known: List<Song>) {
    val complete: Boolean get() = ids.size >= playlist.count
}

data class Stream(val url: String, val quality: String?, val validUntilMs: Long) {
    override fun toString() = "Stream(quality=$quality)"
}

internal fun JSONObject.text(key: String): String = if (isNull(key)) "" else optString(key).trim()
internal fun JSONObject.identifier(key: String = "id"): String? = text(key).takeIf(::validId)
internal fun JSONArray.objects(): List<JSONObject> = (0 until length()).mapNotNull(::optJSONObject)

internal fun coverUrl(raw: String): String? {
    val url = raw.toHttpUrlOrNull() ?: return null
    if (url.username.isNotEmpty() || url.password.isNotEmpty() || !url.host.endsWith(".music.126.net")) return null
    return url.newBuilder().scheme("https").port(443).build().toString()
}

internal fun parseSong(json: JSONObject): Song? {
    val id = json.identifier() ?: return null
    val name = json.text("name").ifBlank { return null }
    val artists = json.optJSONArray("ar") ?: json.optJSONArray("artists")
    val album = json.optJSONObject("al") ?: json.optJSONObject("album")
    return Song(id, name, artists?.objects()?.map { it.text("name") }?.filter(String::isNotBlank)
        ?.joinToString(" / ").orEmpty(), album?.text("name").orEmpty(),
        album?.let { coverUrl(it.text("picUrl")) }, json.optLong("dt", json.optLong("duration")).coerceAtLeast(0))
}

internal fun parsePlaylist(json: JSONObject): Playlist {
    val id = json.identifier() ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
    return Playlist(id, json.text("name").ifBlank { "歌单 $id" }, json.optInt("trackCount").coerceAtLeast(0),
        json.identifier("userId") ?: json.optJSONObject("creator")?.identifier("userId"),
        coverUrl(json.text("coverImgUrl")), json.optInt("specialType"),
        json.optLong("trackUpdateTime", json.optLong("updateTime")))
}

/** Join only requests that are actually in progress. No retained responses, exceptions or URLs. */
internal class InFlight<K : Any, V> {
    private val pending = ConcurrentHashMap<K, FutureTask<V>>()

    fun join(key: K, block: () -> V): V {
        val created = FutureTask(block)
        val existing = pending.putIfAbsent(key, created)
        val task = existing ?: created
        try {
            if (existing == null) created.run()
            return task.get()
        } catch (e: InterruptedException) {
            Thread.currentThread().interrupt()
            throw IOException("Request interrupted")
        } catch (e: ExecutionException) {
            throw e.cause ?: e
        } finally {
            if (existing == null) pending.remove(key, created)
        }
    }
}
