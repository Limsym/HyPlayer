package io.github.limsym.hyplayer.data

import java.io.IOException

data class Directory(val lists: List<Playlist>, val complete: Boolean)

data class DetailProgress(
    val songs: List<Song>, val unavailable: Set<String>, val processed: Int, val total: Int,
    val error: NeteaseError? = null,
)

/** Pagination and sparse hydration are independent of the UI and storage. IDs are always authoritative. */
internal object LibraryLoader {
    fun directory(limit: Int = 50, fetch: (offset: Int, limit: Int) -> DirectoryPage): Directory {
        val found = linkedMapOf<String, Playlist>()
        var offset = 0
        repeat(200) {
            val page = try { fetch(offset, limit) } catch (error: NeteaseError) {
                if (found.isEmpty() || error.kind == NeteaseError.Kind.ACCOUNT) throw error
                return Directory(found.values.toList(), false)
            }
            val before = found.size
            for (list in page.playlists) found.putIfAbsent(list.id, list)
            if (!page.more) return Directory(found.values.toList(), true)
            if (page.received <= 0 || found.size == before) return Directory(found.values.toList(), false)
            offset += page.received
        }
        return Directory(found.values.toList(), false)
    }

    suspend fun fill(
        ids: List<String>,
        available: Set<String>,
        batchSize: Int = 30,
        fetch: suspend (List<String>) -> SongBatch,
        consume: suspend (DetailProgress) -> Unit,
    ) {
        require(batchSize in 1..30)
        val pending = ids.distinct().filterNot(available::contains)
        var done = 0
        var consecutiveErrors = 0
        for (batch in pending.chunked(batchSize)) {
            var failure: NeteaseError? = null
            val page = try {
                fetch(batch).also { consecutiveErrors = 0 }
            } catch (error: IOException) {
                val reason = error as? NeteaseError ?: NeteaseError(NeteaseError.Kind.NETWORK)
                if (reason.kind == NeteaseError.Kind.ACCOUNT) throw reason
                failure = reason
                consecutiveErrors++
                SongBatch(List(batch.size) { null }, batch)
            }
            done += batch.size
            consume(DetailProgress(page.found, page.missing.toSet(), done, pending.size, failure))
            // Stop a backend outage quickly. Unrequested IDs stay pending and are included in the next retry.
            if (consecutiveErrors >= 3 || failure?.code == 429) return
        }
    }
}
