package io.github.limsym.hyplayer.playback

import android.app.PendingIntent
import android.content.Intent
import android.net.Uri
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.datasource.ResolvingDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.upstream.DefaultLoadErrorHandlingPolicy
import androidx.media3.exoplayer.upstream.LoadErrorHandlingPolicy.LoadErrorInfo
import androidx.media3.session.MediaSession
import androidx.media3.session.MediaSessionService
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.NeteaseProvider

@UnstableApi
class PlaybackService : MediaSessionService() {
    private var session: MediaSession? = null

    override fun onCreate() {
        super.onCreate()
        val mediaHttp = DefaultHttpDataSource.Factory()
            .setConnectTimeoutMs(8_000)
            .setReadTimeoutMs(12_000)
            .setAllowCrossProtocolRedirects(false)
        val sources = ResolvingDataSource.Factory(DefaultDataSource.Factory(this, mediaHttp)) { spec ->
            if (spec.uri.scheme == "hyplayer" && spec.uri.host == "netease") {
                val id = spec.uri.lastPathSegment ?: throw NeteaseError(NeteaseError.Kind.NOT_AVAILABLE)
                val url = NeteaseProvider.get(this).resolve(id)
                spec.withUri(Uri.parse(url))
            } else {
                spec
            }
        }
        val factory = DefaultMediaSourceFactory(sources)
            .setLoadErrorHandlingPolicy(object : DefaultLoadErrorHandlingPolicy(1) {
                override fun getRetryDelayMsFor(loadErrorInfo: LoadErrorInfo): Long {
                    val error = loadErrorInfo.exception as? NeteaseError
                    if (error != null && error.kind != NeteaseError.Kind.NETWORK) return C.TIME_UNSET
                    if (loadErrorInfo.errorCount > 1) return C.TIME_UNSET
                    return super.getRetryDelayMsFor(loadErrorInfo)
                }
            })
        val player = ExoPlayer.Builder(this).setMediaSourceFactory(factory).build().apply {
            setAudioAttributes(AudioAttributes.DEFAULT, true)
            setHandleAudioBecomingNoisy(true)
            setWakeMode(C.WAKE_MODE_NETWORK)
        }
        val builder = MediaSession.Builder(this, player).setCallback(object : MediaSession.Callback {
            override fun onConnect(session: MediaSession, controller: MediaSession.ControllerInfo): MediaSession.ConnectionResult {
                if (controller.packageName == packageName) return super.onConnect(session, controller)
                if (!controller.isTrusted) return MediaSession.ConnectionResult.reject()
                val available = MediaSession.ConnectionResult.DEFAULT_PLAYER_COMMANDS.buildUpon()
                    .remove(Player.COMMAND_CHANGE_MEDIA_ITEMS)
                    .remove(Player.COMMAND_SET_MEDIA_ITEM)
                    .build()
                return MediaSession.ConnectionResult.AcceptedResultBuilder(session)
                    .setAvailablePlayerCommands(available).build()
            }

            override fun onAddMediaItems(session: MediaSession, controller: MediaSession.ControllerInfo,
                mediaItems: List<MediaItem>): ListenableFuture<List<MediaItem>> {
                if (controller.packageName != packageName) return Futures.immediateFailedFuture(SecurityException())
                // The session transport can omit localConfiguration. Resolve only the app's media IDs.
                val resolved = mediaItems.map { item ->
                    val id = item.mediaId
                    val uri = if (id.startsWith("ncm-song-")) {
                        val songId = id.removePrefix("ncm-song-")
                        if (songId.toLongOrNull()?.let { it > 0 && it.toString() == songId } != true) {
                            return Futures.immediateFailedFuture(IllegalArgumentException("Invalid song ID"))
                        }
                        Uri.parse("hyplayer://netease/$songId")
                    } else {
                        Uri.parse(id).takeIf { it.scheme == "content" }
                            ?: return Futures.immediateFailedFuture(IllegalArgumentException("Invalid document URI"))
                    }
                    item.buildUpon().setUri(uri).build()
                }
                return Futures.immediateFuture(resolved)
            }
        })
        packageManager.getLaunchIntentForPackage(packageName)?.let { launch ->
            launch.addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP)
            builder.setSessionActivity(PendingIntent.getActivity(this, 0, launch, PendingIntent.FLAG_IMMUTABLE))
        }
        session = builder.build()
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaSession? = session

    override fun onDestroy() {
        session?.let {
            it.player.release()
            it.release()
        }
        session = null
        super.onDestroy()
    }
}
