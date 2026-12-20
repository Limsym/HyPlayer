package io.github.limsym.hyplayer.playback

import android.content.Context
import androidx.core.net.toUri
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.HttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import io.github.limsym.hyplayer.data.MusicLibrary
import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.NeteaseProvider
import io.github.limsym.hyplayer.data.Session
import io.github.limsym.hyplayer.data.Song
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.yield

// A final cursor write must outlive the service. All journal reads and writes are serialized.
private val diskDispatcher = Dispatchers.IO.limitedParallelism(1)
private val journalWriter = CoroutineScope(SupervisorJob() + diskDispatcher)

internal fun purgeOnlineJournal(app: Context) {
    journalWriter.launch {
        runCatching { QueueJournal(app).clearOnline() }
    }
}

@UnstableApi
internal class QueueEngine(
    private val app: Context,
    private val player: ExoPlayer,
    private val provider: NeteaseProvider,
    private val scope: CoroutineScope,
    private val recovery: StreamRetry,
) : QueueCommands, Player.Listener {
    private val journal = QueueJournal(app)
    private var plan: QueuePlan? = null
    private var changing = false
    private var restoring: Long? = null
    private var changedAt = 0L
    private val skip = SkipGuard()
    private var skipping = false
    private var refreshed = false
    private var retrying = false
    private var lastPlayed: Triple<String, Int, String>? = null
    private var problem: NeteaseError? = null
    private var notice: String? = null
    private val qualities = linkedMapOf<String, String?>()

    init {
        player.addListener(this)
        scope.launch {
            while (isActive) {
                delay(5_000)
                if (player.isPlaying) checkpoint()
            }
        }
    }

    private fun publish() {
        if (changing) return
        val current = plan
        val index = player.currentMediaItemIndex
        val id = current?.takeIf { index in it.order.indices }?.track(index)?.id
        Playback.publish(PlayingQueue(current, index.coerceAtLeast(0), qualities[id], problem?.kind, problem?.code, notice, retrying))
    }

    fun retrying(key: String) {
        if (plan?.local != false || player.currentMediaItem?.localConfiguration?.uri?.toString() != key ||
            player.isPlaying || player.playerError != null) return
        retrying = true
        publish()
    }

    private fun stopRecovery() {
        recovery.reset()
        retrying = false
    }

    fun quality(id: String, generation: Long, quality: String?) {
        val active = plan ?: return
        if (active.local || active.generation != generation) return
        if (qualities.size >= 8) qualities.remove(qualities.keys.first())
        qualities[id] = quality
        publish()
    }

    private fun media(item: QueueTrack, generation: Long): MediaItem {
        val uri = if (item.local) item.id.toUri() else "hyplayer://netease/${item.id}?g=$generation".toUri()
        val metadata = MediaMetadata.Builder().setTitle(item.title)
            .setArtist(item.artist.ifBlank { null }).setAlbumTitle(item.album.ifBlank { null })
            .setMediaType(MediaMetadata.MEDIA_TYPE_MUSIC)
        item.cover?.let {
            val address = it.toUri()
            if (address.scheme == "https" && address.host?.endsWith(".music.126.net") == true) {
                metadata.setArtworkUri(address.buildUpon().appendQueryParameter("param", "320y320").build())
            }
        }
        return MediaItem.Builder().setMediaId(item.mediaId).setUri(uri).setMediaMetadata(metadata.build()).build()
    }

    override fun choose(selection: QueueSelection, start: Boolean): Boolean {
        val next = selection.plan
        val credentials = provider.session()
        if (!next.local && (next.generation != credentials.generation || next.owner != credentials.owner ||
                (credentials.account?.let { it.uid == null } == true))) return false
        val previous = plan
        val sameGeneration = next.local || next.generation == previous?.generation
        val preserve = sameGeneration && player.currentMediaItem?.mediaId == selection.current.mediaId &&
            player.playerError == null && player.playbackState != Player.STATE_ENDED && selection.positionMs == 0L
        if (preserve && previous?.source == next.source && previous.mode == next.mode &&
            player.currentMediaItemIndex in previous.order.indices &&
            previous.order[player.currentMediaItemIndex] == next.order[selection.index] &&
            previous.tracks.size == next.tracks.size &&
            previous.tracks.indices.all { previous.tracks[it].id == next.tracks[it].id }) {
            if (start) resume()
            return true
        }

        changedAt++
        skip.reset()
        problem = null
        notice = null
        refreshed = false
        if (!preserve) stopRecovery()
        if (!sameGeneration) qualities.clear()
        val selectedItem = media(selection.current, next.generation)
        changing = true
        try {
            plan = next
            player.repeatMode = when (next.mode) {
                PlayMode.ORDERED -> Player.REPEAT_MODE_OFF
                PlayMode.REPEAT_ONE -> Player.REPEAT_MODE_ONE
                PlayMode.SHUFFLE, PlayMode.REPEAT_ALL -> Player.REPEAT_MODE_ALL
            }
            // Retain the actual decoder and position of a common current track. No second play or seek.
            if (preserve) {
                val at = player.currentMediaItemIndex
                player.removeMediaItems(at + 1, player.mediaItemCount)
                player.removeMediaItems(0, at)
                player.replaceMediaItem(0, selectedItem)
            } else {
                player.pause()
                player.setMediaItem(selectedItem, selection.positionMs)
            }
            // Start loading the selected source on the player thread before constructing the remaining items.
            if (start) resume()
            if (selection.index > 0) {
                val before = List(selection.index) { media(next.track(it), next.generation) }
                player.addMediaItems(0, before)
            }
            if (selection.index + 1 < next.size) {
                val after = List(next.size - selection.index - 1) { media(next.track(selection.index + 1 + it), next.generation) }
                player.addMediaItems(after)
            }
        } finally {
            changing = false
        }
        publish()
        checkpoint()
        return true
    }

    private fun resume() {
        if (player.playbackState == Player.STATE_IDLE || player.playerError != null) player.prepare()
        player.play()
    }

    override fun hydrate(token: String, songs: Map<String, Song>) {
        val old = plan ?: return
        if (old.source.token != token || old.local || old.generation != provider.session().generation) return
        replaceMetadata(old, old.withSongs(songs))
    }

    override fun hydrateLocal(token: String, entries: Map<String, QueueTrack>) {
        val old = plan ?: return
        if (old.source.token != token || !old.local) return
        replaceMetadata(old, old.withLocalMetadata(entries))
    }

    private fun replaceMetadata(old: QueuePlan, updated: QueuePlan) {
        if (updated === old) return
        plan = updated
        val index = player.currentMediaItemIndex
        if (index in updated.order.indices && updated.track(index) != old.track(index)) updateMetadata(updated, index)
        publish()
    }

    private fun updateMetadata(current: QueuePlan, index: Int) {
        if (plan !== current || index !in current.order.indices || index >= player.mediaItemCount) return
        val existing = player.getMediaItemAt(index)
        val song = current.track(index)
        if (existing.mediaId != song.mediaId) return
        val replacement = media(song, current.generation)
        if (existing.mediaMetadata != replacement.mediaMetadata) player.replaceMediaItem(index, replacement)
    }

    override fun restore(session: Session, localOnly: Boolean) {
        if (plan != null || restoring == session.generation) return
        // A local-only probe never consumes the later verified attempt for this generation.
        if (!localOnly) restoring = session.generation
        val version = changedAt
        scope.launch {
            try {
                val saved = withContext(diskDispatcher) { journal.read(session, localOnly) }
                if (plan == null && changedAt == version && saved != null &&
                    (saved.plan.local || session == provider.session())) {
                    if (!choose(saved, start = false)) return@launch
                    if (saved.unavailable > 0) {
                        notice = "部分本地文件授权已失效，已恢复其余歌曲"
                        publish()
                    }
                    // Rehydrate covers from the account-scoped database, never from a persisted stream URL.
                    if (!saved.plan.local) {
                        val details = MusicLibrary.get(app).cachedSongs(session, saved.plan.tracks.map(QueueTrack::id))
                        if (session == provider.session()) hydrate(saved.plan.source.token, details)
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                if (plan == null && changedAt == version) {
                    notice = if (error is SecurityException) "上次的本地文件授权已失效，请重新选择" else "上次的队列无法恢复，请重新选曲"
                    publish()
                }
            }
        }
    }

    override fun mode(mode: PlayMode) {
        val current = plan ?: return
        if (mode == current.mode || player.currentMediaItemIndex !in current.order.indices) return
        val next = current.selectMode(mode, player.currentMediaItemIndex)
        choose(next, start = player.playWhenReady && player.playbackState != Player.STATE_ENDED)
    }

    override fun go(index: Int) {
        val current = plan ?: return
        if (index !in current.order.indices) return
        changedAt++
        skip.reset()
        problem = null
        notice = null
        refreshed = false
        if (index != player.currentMediaItemIndex || player.playbackState == Player.STATE_ENDED) {
            player.seekToDefaultPosition(index)
        }
        resume()
        publish()
    }

    override fun edit(index: Int, expectedCurrent: Int, expectedToken: String, remove: Boolean): Boolean {
        val old = plan ?: return false
        val at = player.currentMediaItemIndex
        if (changing || old.token != expectedToken || at != expectedCurrent || player.mediaItemCount != old.size) return false
        val change = (if (remove) old.removeAt(at, index) else old.moveAfterCurrent(at, index)) ?: return false
        val replacingCurrent = remove && at == index
        val ready = player.playWhenReady && player.playbackState != Player.STATE_ENDED && player.playerError == null
        changedAt++
        skip.reset()
        changing = true
        try {
            if (replacingCurrent) {
                stopRecovery()
                refreshed = false
                problem = null
                notice = null
                lastPlayed = null
                if (!ready || change.stop) player.pause()
            }
            // Keep ExoPlayer's current media source alive for all edits away from the current slot.
            if (change.moveTo != null) player.moveMediaItem(index, change.moveTo)
            else player.removeMediaItem(index)
            plan = change.plan
            if (replacingCurrent) {
                if (player.currentMediaItemIndex != change.index || player.playbackState == Player.STATE_ENDED ||
                    player.currentPosition != 0L) player.seekToDefaultPosition(change.index)
                if (ready && !change.stop && player.playbackState == Player.STATE_IDLE) player.prepare()
            } else if (lastPlayed != null) {
                val active = change.plan
                lastPlayed = Triple(active.source.token, active.order[change.index], active.track(change.index).id)
            }
            updateMetadata(change.plan, change.index)
        } finally { changing = false }
        publish()
        checkpoint()
        return true
    }

    override fun clear() {
        changedAt++
        skip.reset()
        plan = null
        stopRecovery()
        problem = null
        notice = null
        lastPlayed = null
        qualities.clear()
        player.stop()
        player.clearMediaItems()
        journalWriter.launch { journal.clear() }
        publish()
    }

    fun sessionChanged(state: Session) {
        if (state != provider.session()) return
        val current = plan
        if (current != null && !current.local && (current.generation != state.generation || current.owner != state.owner))
            clear()
        else if (current == null && state.account == null) purgeOnlineJournal(app)
    }

    private fun checkpoint() {
        val current = plan ?: return
        val index = player.currentMediaItemIndex
        if (changing || index !in current.order.indices) return
        val position = player.currentPosition
        val duration = player.duration.takeIf { it != C.TIME_UNSET } ?: current.track(index).durationMs
        journalWriter.launch {
            try {
                journal.save(current, index, position, duration)
            } catch (_: Exception) {
                scope.launch {
                    if (plan === current) {
                        notice = "无法保存播放进度，本次播放仍可继续"
                        publish()
                    }
                }
            }
        }
    }

    override fun onMediaItemTransition(mediaItem: MediaItem?, reason: Int) {
        if (changing) return
        val current = plan ?: return
        changedAt++
        stopRecovery()
        refreshed = false
        problem = null
        if (!skipping) {
            skip.reset(reason == Player.MEDIA_ITEM_TRANSITION_REASON_AUTO)
            notice = null
        }
        // Media3 batches onEvents at the end of this looper turn. Publish the new index now so
        // immediate actions and accessibility focus cannot refer to the previous occurrence.
        publish()
        val index = player.currentMediaItemIndex
        scope.launch { yield(); updateMetadata(current, index) }
    }

    override fun onPlayerError(error: PlaybackException) {
        val current = plan ?: return
        val index = player.currentMediaItemIndex
        if (index !in current.order.indices || current.track(index).mediaId != player.currentMediaItem?.mediaId) return
        stopRecovery()
        val causes = generateSequence<Throwable>(error) { it.cause }.take(12).toList()
        problem = causes.filterIsInstance<NeteaseError>().firstOrNull()
        val http = causes.filterIsInstance<HttpDataSource.InvalidResponseCodeException>().firstOrNull()
        val expiredUrl = !current.local && http?.responseCode == 410
        if (expiredUrl) {
            // Invalidate even a second failed refresh. An explicit Retry must not reuse the same dead URL.
            provider.discardStream(current.track(index).id, current.generation)
        }
        if (problem == null && !current.local) problem = when (val code = http?.responseCode) {
            410 -> NeteaseError(NeteaseError.Kind.EXPIRED, code)
            401, 403 -> NeteaseError(NeteaseError.Kind.FORBIDDEN, code)
            404 -> NeteaseError(NeteaseError.Kind.NOT_AVAILABLE, code)
            null -> null
            else -> NeteaseError(NeteaseError.Kind.HTTP, code)
        }
        val version = changedAt
        val autoNext = skip.next(index, current.size, current.mode, problem?.kind)
        val expired = expiredUrl && !refreshed
        notice = null
        if (!expired && autoNext == null) {
            publish()
            return
        }
        // Wait for ExoPlayer to finish reporting STATE_IDLE. Manual commands cancel this recovery.
        scope.launch {
            yield()
            if (changedAt != version || current !== plan || player.currentMediaItemIndex != index ||
                player.playerError !== error || !player.playWhenReady) return@launch
            if (expired) {
                refreshed = true
                problem = null
                notice = "播放地址已过期，正在刷新"
                player.prepare()
            } else if (autoNext != null) {
                notice = "已跳过仅提供试听的歌曲"
                skipping = true
                try {
                    player.seekToDefaultPosition(autoNext)
                    player.prepare()
                } finally { skipping = false }
            }
            publish()
        }
    }

    override fun onEvents(player: Player, events: Player.Events) {
        if (changing) return
        val current = plan ?: return
        val index = player.currentMediaItemIndex
        if (index !in current.order.indices) return
        if (player.isPlaying) {
            retrying = false
            if (!current.local) player.currentMediaItem?.localConfiguration?.uri?.let { recovery.played(it.toString()) }
            problem = null
            if (notice == "播放地址已过期，正在刷新") notice = null
            val key = Triple(current.source.token, current.order[index], current.track(index).id)
            if (lastPlayed != key) {
                lastPlayed = key
                val song = current.track(index).song()
                val user = provider.session()
                if (song != null && user.generation == current.generation) {
                    scope.launch {
                        try { MusicLibrary.get(app).rememberPlayed(user, song) }
                        catch (cancelled: CancellationException) { throw cancelled }
                        catch (_: Exception) { /* Listening history is optional. */ }
                    }
                }
            }
        }
        if (events.containsAny(Player.EVENT_MEDIA_ITEM_TRANSITION, Player.EVENT_PLAY_WHEN_READY_CHANGED,
                Player.EVENT_POSITION_DISCONTINUITY, Player.EVENT_PLAYBACK_STATE_CHANGED)) checkpoint()
        publish()
    }

    fun close() {
        checkpoint()
        stopRecovery()
        player.removeListener(this)
        Playback.disconnect(this)
    }
}
