package io.github.limsym.hyplayer.playback

import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.Song
import io.github.limsym.hyplayer.data.validId
import java.util.UUID
import kotlin.random.Random

enum class SourceKind { PLAYLIST, ATLAS, SEARCH, RECENT, DIRECT, LOCAL }
enum class PlayMode { ORDERED, REPEAT_ALL, REPEAT_ONE, SHUFFLE }

data class QueueSource(val kind: SourceKind, val label: String, val token: String) {
    init { require(label.length in 1..512 && token.length in 1..200) }
}

data class QueueTrack(
    val id: String, val title: String, val artist: String = "", val album: String = "",
    val cover: String? = null, val durationMs: Long = 0,
) {
    val local get() = id.startsWith("content://")
    val mediaId get() = if (local) id else "ncm-song-$id"

    init {
        require(validId(id) || (local && id.length in 11..8192 && id.none { it.isISOControl() }))
        require(title.isNotBlank() && title.length <= 1024 && artist.length <= 2048 && album.length <= 1024)
        require(durationMs >= 0)
    }

    fun song(): Song? = if (local) null else Song(id, title, artist, album, cover, durationMs)
    override fun toString() = if (local) "QueueTrack(document)" else "QueueTrack(online)"

    companion object {
        fun from(song: Song) = with(song) {
            QueueTrack(id, title.take(1024), artist.take(2048), album.take(1024), cover, durationMs)
        }
    }
}

/**
 * Base slots give duplicate recordings and documents independent identities. order is the actual
 * player timeline. Reordering/shuffling never changes the set of songs accepted from the atlas.
 */
@ConsistentCopyVisibility
data class QueuePlan internal constructor(
    val source: QueueSource,
    val tracks: List<QueueTrack>,
    val order: List<Int>,
    val mode: PlayMode,
    val owner: String,
    val generation: Long,
    val token: String = UUID.randomUUID().toString(),
) {
    init {
        require(tracks.size in 1..30_000 && order.size == tracks.size)
        val used = BooleanArray(order.size)
        order.forEach { slot -> require(slot in used.indices && !used[slot]); used[slot] = true }
        require(tracks.all { it.local == (source.kind == SourceKind.LOCAL) })
        require(if (source.kind == SourceKind.LOCAL) owner == LOCAL_OWNER else owner == "guest" || validId(owner))
    }

    val local get() = source.kind == SourceKind.LOCAL
    val size get() = order.size
    fun track(index: Int) = tracks[order[index]]

    /** Results are indices into the actual (possibly shuffled) timeline; searching never builds another queue. */
    fun matchingIndices(input: String): List<Int> {
        val query = input.trim()
        if (query.isEmpty()) return order.indices.toList()
        return order.indices.filter { index ->
            val item = track(index)
            item.title.contains(query, true) || item.artist.contains(query, true) || item.album.contains(query, true) ||
                (!item.local && item.id == query)
        }
    }

    fun selectMode(next: PlayMode, index: Int, random: Random = Random.Default): QueueSelection {
        val current = order[index]
        val sequence = when {
            next == PlayMode.SHUFFLE -> listOf(current) + tracks.indices.filterNot { it == current }.shuffled(random)
            mode == PlayMode.SHUFFLE -> tracks.indices.toList()
            else -> order
        }
        return QueueSelection(copy(order = sequence, mode = next, token = UUID.randomUUID().toString()),
            sequence.indexOf(current))
    }

    /** Move a single occurrence, even when the same recording appears twice. No audio is selected. */
    internal fun moveAfterCurrent(current: Int, from: Int): QueueChange? {
        if (current !in order.indices || from !in order.indices || current == from || from == current + 1) return null
        val selected = current - if (from < current) 1 else 0
        val target = selected + 1
        val rearranged = order.toMutableList()
        rearranged.add(target, rearranged.removeAt(from))
        val nextToken = UUID.randomUUID().toString()
        // A manual move in ordered mode becomes part of that order when leaving shuffle later.
        // Moves within a random session affect only that session's actual timeline.
        val updated = if (mode == PlayMode.SHUFFLE) copy(order = rearranged, token = nextToken)
        else copy(tracks = rearranged.map(tracks::get), order = tracks.indices.toList(), token = nextToken)
        return QueueChange(updated, selected, moveTo = target)
    }

    /** Deleting the sole entry is handled by the separate, confirmed clear command. */
    internal fun removeAt(current: Int, from: Int): QueueChange? {
        if (size == 1 || current !in order.indices || from !in order.indices) return null
        val removed = order[from]
        val remaining = tracks.toMutableList().apply { removeAt(removed) }
        val sequence = order.filterNot { it == removed }.map { if (it > removed) it - 1 else it }
        val ended = current == from && current == order.lastIndex
        val stop = ended && mode == PlayMode.ORDERED
        val selected = when {
            stop -> sequence.lastIndex
            ended -> 0
            from < current -> current - 1
            else -> current
        }
        val updated = copy(tracks = remaining, order = sequence, token = UUID.randomUUID().toString())
        return QueueChange(updated, selected, stop = stop)
    }

    fun withLocalMetadata(values: Map<String, QueueTrack>): QueuePlan {
        if (!local || values.isEmpty()) return this
        var changed = false
        val enriched = tracks.map { track ->
            val candidate = values[track.id]
            if (candidate == null || candidate.id != track.id || candidate == track) track else {
                changed = true
                candidate
            }
        }
        return if (changed) copy(tracks = enriched) else this
    }

    fun withSongs(values: Map<String, Song>): QueuePlan {
        if (local || values.isEmpty()) return this
        var changed = false
        val next = tracks.map { item ->
            val song = values[item.id]?.takeIf { it.id == item.id }
            if (song == null) item else QueueTrack.from(song).also { if (it != item) changed = true }
        }
        // Keep the selection token: metadata hydration has no authority to modify membership or order.
        return if (changed) copy(tracks = next) else this
    }

    companion object {
        const val LOCAL_OWNER = "local"

        fun create(
            source: QueueSource, tracks: List<QueueTrack>, index: Int, owner: String, generation: Long,
            mode: PlayMode = PlayMode.ORDERED,
        ): QueueSelection {
            require(index in tracks.indices)
            val original = QueuePlan(source, tracks.toList(), tracks.indices.toList(), PlayMode.ORDERED,
                if (source.kind == SourceKind.LOCAL) LOCAL_OWNER else owner, generation)
            return original.selectMode(mode, index)
        }
    }
}

internal data class QueueChange(
    val plan: QueuePlan,
    val index: Int,
    val moveTo: Int? = null,
    val stop: Boolean = false,
)

data class QueueSelection(val plan: QueuePlan, val index: Int, val positionMs: Long = 0, val unavailable: Int = 0) {
    init { require(index in plan.order.indices && positionMs >= 0) }
    val current get() = plan.track(index)

    /** SAF grants may disappear individually. Keep readable slots and the exact surviving shuffle order. */
    internal fun grantedOnly(allowed: (String) -> Boolean): QueueSelection {
        if (!plan.local) return this
        val remapped = IntArray(plan.size) { -1 }
        val remaining = ArrayList<QueueTrack>()
        plan.tracks.forEachIndexed { slot, item ->
            if (allowed(item.id)) {
                remapped[slot] = remaining.size
                remaining.add(item)
            }
        }
        if (remaining.size == plan.size) return this
        if (remaining.isEmpty()) throw SecurityException("Document access expired")
        val timeline = plan.order.indices.filter { remapped[plan.order[it]] >= 0 }
        val selected = timeline.firstOrNull { it >= index } ?: timeline.first()
        val reduced = plan.copy(tracks = remaining, order = timeline.map { remapped[plan.order[it]] },
            token = UUID.randomUUID().toString())
        return QueueSelection(reduced, timeline.indexOf(selected), if (index == selected) positionMs else 0,
            plan.size - remaining.size)
    }
}

internal fun restoredPosition(positionMs: Long, durationMs: Long): Long {
    if (positionMs <= 0) return 0
    if (durationMs > 0 && durationMs - positionMs <= 5_000) return 0
    return positionMs
}

fun seekTarget(positionMs: Long, deltaMs: Long, durationMs: Long): Long {
    val delta = deltaMs.coerceIn(-86_400_000, 86_400_000)
    val next = if (delta > 0 && positionMs > Long.MAX_VALUE - delta) Long.MAX_VALUE else positionMs.coerceAtLeast(0) + delta
    return if (durationMs <= 0) next.coerceAtLeast(0) else next.coerceIn(0, durationMs - 1)
}

/** Skip only a proven single-track restriction after natural progression, never an ambiguous 404. */
internal class SkipGuard(private val limit: Int = 4) {
    private val failed = mutableSetOf<Int>()
    private var automatic = false

    fun reset(auto: Boolean = false) {
        automatic = auto
        failed.clear()
    }

    fun next(index: Int, size: Int, mode: PlayMode, reason: NeteaseError.Kind?): Int? {
        if (!automatic || reason != NeteaseError.Kind.TRIAL || mode == PlayMode.REPEAT_ONE ||
            index !in 0 until size || !failed.add(index) || failed.size > limit) return null
        val next = if (index + 1 < size) index + 1 else if (mode == PlayMode.ORDERED) return null else 0
        return next.takeUnless(failed::contains)
    }
}
