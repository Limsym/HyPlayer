package io.github.limsym.hyplayer.playback

import android.app.PendingIntent
import android.content.Intent
import androidx.core.net.toUri
import android.os.Handler
import android.os.Looper
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.datasource.HttpDataSource
import androidx.media3.datasource.ResolvingDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.upstream.DefaultLoadErrorHandlingPolicy
import androidx.media3.exoplayer.upstream.LoadErrorHandlingPolicy.LoadErrorInfo
import androidx.media3.session.MediaSession
import androidx.media3.session.MediaSessionService
import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.NeteaseProvider
import io.github.limsym.hyplayer.data.UserPreferences
import io.github.limsym.hyplayer.data.validId
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

@UnstableApi
internal class StreamLoadPolicy(
    private val recovery: StreamRetry,
    private val onRetry: (String) -> Unit,
) : DefaultLoadErrorHandlingPolicy(StreamRetry.MAX_RETRIES) {
    override fun getRetryDelayMsFor(loadErrorInfo: LoadErrorInfo): Long {
        val logical = loadErrorInfo.loadEventInfo.dataSpec.uri
        if (logical.scheme != "hyplayer" || logical.host != "netease") return C.TIME_UNSET
        val error = loadErrorInfo.exception
        val status = generateSequence<Throwable>(error) { it.cause }.take(12)
            .filterIsInstance<HttpDataSource.InvalidResponseCodeException>().firstOrNull()?.responseCode
        val key = logical.toString()
        val wait = recovery.delayMs(key, loadErrorInfo.errorCount, error, status) ?: return C.TIME_UNSET
        onRetry(key)
        return wait
    }
}

@UnstableApi
class PlaybackService : MediaSessionService() {
    private var session: MediaSession? = null
    private var engine: QueueEngine? = null
    private var subscription: AutoCloseable? = null
    private val main = Handler(Looper.getMainLooper())
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    @Volatile private var preferredQuality = "standard"

    override fun onCreate() {
        super.onCreate()
        val provider = NeteaseProvider.get(this)
        scope.launch { UserPreferences(this@PlaybackService).values.collect { preferredQuality = it.quality } }
        val mediaHttp = DefaultHttpDataSource.Factory()
            .setConnectTimeoutMs(8_000)
            .setReadTimeoutMs(12_000)
            .setAllowCrossProtocolRedirects(false)
        val sources = ResolvingDataSource.Factory(DefaultDataSource.Factory(this, mediaHttp)) { spec ->
            val uri = spec.uri
            when {
                uri.scheme == "hyplayer" && uri.host == "netease" -> {
                    val id = uri.lastPathSegment?.takeIf(::validId) ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
                    val generation = uri.getQueryParameter("g")?.toLongOrNull()
                        ?: throw NeteaseError(NeteaseError.Kind.ACCOUNT)
                    val stream = provider.stream(id, generation, preferredQuality)
                    val actualQuality = stream.quality
                    main.post { engine?.quality(id, generation, actualQuality) }
                    spec.withUri(stream.url.toUri())
                }
                uri.scheme == "content" -> spec
                else -> throw NeteaseError(NeteaseError.Kind.INSECURE_SOURCE)
            }
        }
        val recovery = StreamRetry()
        val factory = DefaultMediaSourceFactory(sources).setLoadErrorHandlingPolicy(
            StreamLoadPolicy(recovery) { key -> main.post { engine?.retrying(key) } })
        // Notification, Bluetooth and UI "previous" all select the previous item, even after 3 s.
        val player = ExoPlayer.Builder(this).setMediaSourceFactory(factory)
            .setMaxSeekToPreviousPositionMs(Long.MAX_VALUE)
            .build().apply {
            setAudioAttributes(AudioAttributes.DEFAULT, true)
            setHandleAudioBecomingNoisy(true)
            setWakeMode(C.WAKE_MODE_NETWORK)
        }
        val builder = MediaSession.Builder(this, player).setCallback(object : MediaSession.Callback {
            override fun onConnect(session: MediaSession, controller: MediaSession.ControllerInfo): MediaSession.ConnectionResult {
                if (controller.packageName != packageName && !controller.isTrusted) return MediaSession.ConnectionResult.reject()
                // No controller, including a notification or Bluetooth client, can inject a URI or replace a selection.
                val available = MediaSession.ConnectionResult.DEFAULT_PLAYER_COMMANDS.buildUpon()
                    .remove(Player.COMMAND_CHANGE_MEDIA_ITEMS)
                    .remove(Player.COMMAND_SET_MEDIA_ITEM)
                    .remove(Player.COMMAND_SET_SHUFFLE_MODE)
                    .remove(Player.COMMAND_SET_REPEAT_MODE)
                    .build()
                return MediaSession.ConnectionResult.AcceptedResultBuilder(session)
                    .setAvailablePlayerCommands(available).build()
            }
        })
        packageManager.getLaunchIntentForPackage(packageName)?.let { launch ->
            launch.addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP)
            builder.setSessionActivity(PendingIntent.getActivity(this, 0, launch, PendingIntent.FLAG_IMMUTABLE))
        }
        session = builder.build()
        engine = QueueEngine(applicationContext, player, provider, scope, recovery).also { Playback.connect(it) }
        // Logout must also clear the player while the Activity/MediaController is detached.
        subscription = provider.observe { changed -> main.post { engine?.sessionChanged(changed) } }
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaSession? = session

    override fun onDestroy() {
        subscription?.close()
        subscription = null
        engine?.close()
        engine = null
        scope.cancel()
        main.removeCallbacksAndMessages(null)
        session?.let {
            it.player.release()
            it.release()
        }
        session = null
        super.onDestroy()
    }
}
