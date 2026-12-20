package io.github.limsym.hyplayer.playback

import android.content.Context
import androidx.annotation.MainThread
import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.Session
import io.github.limsym.hyplayer.data.Song
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow

data class PlayingQueue(
    val plan: QueuePlan? = null,
    val index: Int = 0,
    val quality: String? = null,
    val problem: NeteaseError.Kind? = null,
    val code: Int? = null,
    val notice: String? = null,
    val retrying: Boolean = false,
) {
    val current: QueueTrack? get() = plan?.let { if (index in it.order.indices) it.track(index) else null }
}

internal interface QueueCommands {
    fun choose(selection: QueueSelection, start: Boolean = true): Boolean
    fun hydrate(token: String, songs: Map<String, Song>)
    fun hydrateLocal(token: String, entries: Map<String, QueueTrack>)
    fun restore(session: Session, localOnly: Boolean)
    fun mode(mode: PlayMode)
    fun go(index: Int)
    fun edit(index: Int, expectedCurrent: Int, expectedToken: String, remove: Boolean): Boolean
    fun clear()
}

/**
 * In-process only. Passing a large ordered selection through an Intent or a single Binder transaction
 * would lose long playlists. The service is the only writer and detaches on destruction. MediaController
 * is still the transport for playback, seek, pause, previous/next and all external media controls.
 */
object Playback {
    private val queue = MutableStateFlow(PlayingQueue())
    val state = queue.asStateFlow()
    private var commands: QueueCommands? = null

    @MainThread internal fun connect(target: QueueCommands) { commands = target }
    @MainThread internal fun disconnect(target: QueueCommands) {
        if (target === commands) {
            commands = null
            queue.value = PlayingQueue()
        }
    }

    @MainThread internal fun publish(value: PlayingQueue) { queue.value = value }
    @MainThread fun choose(selection: QueueSelection): Boolean = commands?.choose(selection) == true
    @MainThread fun hydrate(sourceToken: String, songs: Map<String, Song>) { commands?.hydrate(sourceToken, songs) }
    @MainThread fun hydrateLocal(sourceToken: String, entries: Map<String, QueueTrack>) {
        commands?.hydrateLocal(sourceToken, entries)
    }
    @MainThread fun removeSavedOnlineQueue(context: Context) = purgeOnlineJournal(context.applicationContext)
    @MainThread fun restore(session: Session, localOnly: Boolean = false) { commands?.restore(session, localOnly) }
    @MainThread fun setMode(mode: PlayMode) { commands?.mode(mode) }
    @MainThread fun go(index: Int, expectedToken: String) {
        if (state.value.plan?.token == expectedToken) commands?.go(index)
    }
    @MainThread fun moveNext(index: Int, expectedCurrent: Int, expectedToken: String): Boolean =
        commands?.edit(index, expectedCurrent, expectedToken, remove = false) == true

    @MainThread fun remove(index: Int, expectedCurrent: Int, expectedToken: String): Boolean =
        commands?.edit(index, expectedCurrent, expectedToken, remove = true) == true

    @MainThread fun clear(expectedToken: String? = null) {
        if (expectedToken == null || state.value.plan?.token == expectedToken) commands?.clear()
    }
}
