package io.github.limsym.hyplayer.data

import android.content.Context
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.withContext

/** A refresh replaces the source token. Detail/tag updates keep the token and never change the ID order. */
data class LibrarySnapshot(
    val playlist: Playlist,
    val ids: List<String>,
    val songs: Map<String, Song> = emptyMap(),
    val tags: Map<String, SongTags> = emptyMap(),
    val token: String = UUID.randomUUID().toString(),
    val cached: Boolean = false,
    val missing: Set<String> = emptySet(),
) {
    val completeIndex get() = ids.size >= playlist.count
    val uniqueIds by lazy { ids.distinct() }
    val readyCount get() = songs.size
    fun withPage(page: DetailProgress): LibrarySnapshot {
        val records = page.songs.associateBy(Song::id)
        return copy(songs = songs + records, missing = (missing + page.unavailable) - records.keys)
    }

    fun songOrPlaceholder(id: String) = songs[id] ?: Song(id, "歌曲 $id", "")
}

class MusicLibrary private constructor(context: Context) {
    private val provider = NeteaseProvider.get(context)
    private val publicTags = PublicTags()
    private val dao = LibraryDatabase.get(context).library()

    companion object {
        @Volatile private var instance: MusicLibrary? = null
        fun get(context: Context) = instance ?: synchronized(this) {
            instance ?: MusicLibrary(context.applicationContext).also { instance = it }
        }
    }

    private fun check(scope: Session) {
        provider.checkSession(scope.generation)
        if (scope != provider.session() || (scope.account != null && scope.account.uid == null)) {
            throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        }
    }

    private suspend fun <T> scoped(scope: Session, block: () -> T): T = withContext(Dispatchers.IO) {
        check(scope)
        currentCoroutineContext().ensureActive()
        val result = block()
        check(scope)
        result
    }

    suspend fun cachedDirectory(scope: Session) = scoped(scope) {
        dao.directory(scope.owner).map(DirectoryEntity::model)
    }

    suspend fun directory(scope: Session): Directory = withContext(Dispatchers.IO) {
        check(scope)
        val context = currentCoroutineContext()
        val result = LibraryLoader.directory { offset, limit ->
            context.ensureActive()
            provider.playlists(offset, limit, scope)
        }
        context.ensureActive()
        check(scope)
        if (result.complete) {
            dao.replaceDirectory(scope.owner, result.lists.mapIndexed { i, item -> DirectoryEntity.of(scope.owner, i, item) })
        }
        result
    }

    suspend fun opened(scope: Session) = scoped(scope) {
        dao.opened(scope.owner).mapNotNull { runCatching { it.model().playlist }.getOrNull() }
    }

    suspend fun cached(scope: Session, id: String): LibrarySnapshot? = scoped(scope) {
        val index = dao.index(scope.owner, id) ?: return@scoped null
        val parsed = runCatching { index.model() }.getOrNull() ?: return@scoped null
        snapshot(scope, parsed, true)
    }

    suspend fun open(scope: Session, id: String): LibrarySnapshot = withContext(Dispatchers.IO) {
        check(scope)
        val index = provider.playlist(id, scope.generation)
        currentCoroutineContext().ensureActive()
        check(scope)
        if (index.complete) dao.putIndex(IndexEntity.of(scope.owner, index))
        if (index.known.isNotEmpty()) dao.putSongs(index.known.map { SongEntity.of(scope.owner, it) })
        val snapshot = snapshot(scope, index, false)
        check(scope)
        snapshot
    }

    private fun snapshot(scope: Session, index: PlaylistIndex, cached: Boolean): LibrarySnapshot {
        val ids = index.ids.distinct()
        // SQLite on older phones can have a 999-parameter limit.
        val songs = ids.chunked(800).flatMap { dao.songs(scope.owner, it) }.associate { it.id to it.model() }
        return LibrarySnapshot(index.playlist, index.ids, songs + index.known.associateBy(Song::id), loadTags(ids),
            cached = cached)
    }

    private fun loadTags(ids: List<String>) = ids.chunked(800).flatMap(dao::tags).mapNotNull {
        runCatching { it.id to it.model() }.getOrNull()
    }.toMap()

    suspend fun single(scope: Session, id: String, fallback: Song? = null): LibrarySnapshot = scoped(scope) {
        require(validId(id))
        val found = dao.songs(scope.owner, listOf(id)).firstOrNull()?.model() ?: fallback?.takeIf { it.id == id }
        LibrarySnapshot(Playlist(id, "当前歌曲", 1, null), listOf(id),
            if (found != null) mapOf(id to found) else emptyMap(), loadTags(listOf(id)))
    }

    suspend fun hydrate(scope: Session, snapshot: LibrarySnapshot, consume: (DetailProgress) -> Unit) {
        LibraryLoader.fill(snapshot.ids, snapshot.songs.keys, fetch = { ids ->
            withContext(Dispatchers.IO) {
                check(scope)
                val page = provider.details(ids, scope.generation)
                currentCoroutineContext().ensureActive()
                check(scope)
                if (page.found.isNotEmpty()) dao.putSongs(page.found.map { SongEntity.of(scope.owner, it) })
                page
            }
        }) { progress ->
            currentCoroutineContext().ensureActive()
            check(scope)
            consume(progress)
        }
    }

    /** Called explicitly by the map or for one editor. Limit parallelism and stop on sustained failure. */
    suspend fun enrich(
        scope: Session,
        snapshot: LibrarySnapshot,
        retryFailures: Boolean,
        consume: (Map<String, SongTags>) -> Unit,
    ) {
        val now = System.currentTimeMillis()
        val ids = snapshot.uniqueIds.filter { snapshot.tags[it]?.shouldFetch(now, retryFailures) != false }
        var failures = 0
        for (batch in ids.chunked(3)) {
            check(scope)
            val updates = coroutineScope {
                batch.map { id ->
                    async(Dispatchers.IO) {
                        val old = snapshot.tags[id] ?: SongTags()
                        val result = try {
                            publicTags.fetch(id)
                        } catch (cancelled: CancellationException) {
                            throw cancelled
                        } catch (_: NeteaseError) {
                            old.copy(failedAt = System.currentTimeMillis())
                        }
                        id to result
                    }
                }.awaitAll().toMap()
            }
            check(scope)
            currentCoroutineContext().ensureActive()
            withContext(Dispatchers.IO) { dao.putTags(updates.map { TagEntity.of(it.key, it.value) }) }
            consume(updates)
            failures = if (updates.values.all { it.failedAt > 0 }) failures + 1 else 0
            if (failures >= 3) break
            delay(180)
        }
    }

    suspend fun lyrics(scope: Session, id: String, refresh: Boolean = false): Lyrics = scoped(scope) {
        val old = dao.lyrics(scope.owner, id)
        val now = System.currentTimeMillis()
        val previous = old?.let { LyricsText(it.original, it.translation, it.instrumental) }
        if (!refresh && old != null && previous != null && now - old.fetchedAt in 0 until 7 * 86_400_000L) {
            return@scoped Lrc.parse(previous)
        }
        val fresh = try {
            provider.lyrics(id, scope.generation)
        } catch (error: NeteaseError) {
            if (error.kind == NeteaseError.Kind.ACCOUNT || previous == null) throw error
            return@scoped Lrc.parse(previous)
        }
        check(scope)
        if (!fresh.instrumental && fresh.original.isBlank()) {
            return@scoped Lrc.parse(previous ?: fresh)
        }
        // The optional translation may be omitted on a refresh. Never attach it to a different original.
        val value = if (previous?.original == fresh.original && fresh.translation.isBlank()) {
            fresh.copy(translation = previous.translation)
        } else fresh
        dao.putLyrics(LyricsEntity(scope.owner, id, value.original, value.translation, value.instrumental, now))
        Lrc.parse(value)
    }

    suspend fun search(scope: Session, keyword: String, offset: Int = 0) = scoped(scope) {
        val page = provider.search(keyword, offset, expected = scope.generation)
        check(scope)
        if (page.songs.isNotEmpty()) dao.putSongs(page.songs.map { SongEntity.of(scope.owner, it) })
        page
    }

    suspend fun cachedSongs(scope: Session, ids: List<String>): Map<String, Song> = scoped(scope) {
        val wanted = ids.toHashSet()
        val byId = dao.recent(scope.owner).filter { it.id in wanted }.associate { it.id to it.model() }.toMutableMap()
        for (batch in wanted.chunked(800)) {
            check(scope)
            dao.songs(scope.owner, batch).forEach { byId[it.id] = it.model() }
        }
        byId
    }

    suspend fun inputSongs(scope: Session, ids: List<String>): SongBatch = scoped(scope) {
        val page = provider.details(ids, scope.generation)
        check(scope)
        if (page.found.isNotEmpty()) dao.putSongs(page.found.map { SongEntity.of(scope.owner, it) })
        page
    }

    fun recent(scope: Session) = dao.observeRecent(scope.owner).map { rows ->
        check(scope)
        rows.map(RecentEntity::model)
    }.distinctUntilChanged().flowOn(Dispatchers.IO)

    suspend fun rememberPlayed(scope: Session, song: Song) = scoped(scope) {
        dao.recordPlayed(RecentEntity(scope.owner, song.id, song.title, song.artist, song.album,
            song.cover, song.durationMs, System.currentTimeMillis()))
    }

    suspend fun clearRecent(scope: Session) = scoped(scope) { dao.clearRecent(scope.owner) }

    suspend fun clearMetadata(scope: Session) = scoped(scope) { dao.clearMetadata(scope.owner) }
}
