package io.github.limsym.hyplayer

import android.content.ComponentName
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import androidx.media3.common.C
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import com.google.common.util.concurrent.ListenableFuture
import io.github.limsym.hyplayer.playback.PlaybackService
import io.github.limsym.hyplayer.playback.seekTarget
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

@UnstableApi
class MainActivity : ComponentActivity() {
    private val model by viewModels<PlayerModel>()
    private val transport = Transport()
    private var future: ListenableFuture<MediaController>? = null
    private var retry: Job? = null
    private var started = false
    private var attempts = 0

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent { HyPlayerApp(model, transport, window, ::reconnect) }
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.STARTED) {
                while (isActive) {
                    transport.tick()
                    delay(if (transport.playing && model.expanded) 200 else 800)
                }
            }
        }
    }

    override fun onStart() {
        super.onStart()
        started = true
        model.foreground(true)
        reconnect()
    }

    private fun reconnect() {
        if (!started || transport.connected) return
        retry?.cancel()
        transport.unavailable = false
        attempts = 0
        connect()
    }

    private fun connect() {
        if (!started || future != null) return
        val token = SessionToken(this, ComponentName(this, PlaybackService::class.java))
        lateinit var connection: ListenableFuture<MediaController>
        connection = MediaController.Builder(this, token)
            .setListener(object : MediaController.Listener {
                override fun onDisconnected(controller: MediaController) {
                    if (future === connection) lost(connection)
                }
            }).buildAsync()
        future = connection
        connection.addListener({
            if (future === connection && started) {
                val controller = runCatching { connection.get() }.getOrNull()
                if (controller != null && controller.isConnected) {
                    transport.attach(controller)
                    attempts = 0
                    model.onConnected(true)
                } else lost(connection)
            }
        }, ContextCompat.getMainExecutor(this))
    }

    private fun lost(connection: ListenableFuture<MediaController>) {
        if (!started || future !== connection) return
        future = null
        transport.detach()
        model.onConnected(false)
        MediaController.releaseFuture(connection)
        val backoff = longArrayOf(250, 1_000, 2_500, 5_000)
        if (attempts >= backoff.size) {
            transport.unavailable = true
            model.cancelPending()
            return
        }
        val wait = backoff[attempts++]
        retry?.cancel()
        retry = lifecycleScope.launch {
            delay(wait)
            connect()
        }
    }

    override fun onStop() {
        started = false
        retry?.cancel()
        retry = null
        model.onConnected(false)
        if (!isChangingConfigurations) model.foreground(false)
        transport.detach()
        val old = future
        future = null
        old?.let(MediaController::releaseFuture)
        super.onStop()
    }
}

class Transport : Player.Listener {
    private var controller: MediaController? = null
    var unavailable by mutableStateOf(false)
    var connected by mutableStateOf(false)
        private set
    var playing by mutableStateOf(false)
        private set
    var buffering by mutableStateOf(false)
        private set
    var position by mutableLongStateOf(0)
        private set
    var duration by mutableLongStateOf(0)
        private set
    var canSeek by mutableStateOf(false)
        private set
    var canNext by mutableStateOf(false)
        private set
    var canPrevious by mutableStateOf(false)
        private set
    var issue by mutableStateOf<String?>(null)
        private set

    fun attach(player: MediaController) {
        detach()
        controller = player
        connected = true
        player.addListener(this)
        refresh(player)
    }

    fun detach() {
        controller?.removeListener(this)
        controller = null
        connected = false
    }

    override fun onEvents(player: Player, events: Player.Events) {
        if (controller === player) refresh(player)
    }

    private fun refresh(player: Player) {
        buffering = player.playbackState == Player.STATE_BUFFERING
        playing = player.isPlaying || (player.playWhenReady && buffering)
        duration = player.duration.takeIf { it != C.TIME_UNSET && it > 0 } ?: 0L
        canSeek = player.isCurrentMediaItemSeekable && duration > 0
        canNext = player.hasNextMediaItem()
        canPrevious = player.hasPreviousMediaItem()
        issue = player.playerError?.let { error ->
            when (error.errorCode) {
                PlaybackException.ERROR_CODE_IO_FILE_NOT_FOUND,
                PlaybackException.ERROR_CODE_IO_NO_PERMISSION -> "文件已移动或授权失效，请重新选择"
                PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_FAILED,
                PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_TIMEOUT -> "网络连接失败，请重试"
                PlaybackException.ERROR_CODE_DECODING_FORMAT_UNSUPPORTED -> "当前设备不支持此音频格式"
                else -> "无法播放，轻触播放键重试"
            }
        }
        tick()
    }

    fun tick() { controller?.let { position = it.currentPosition.coerceAtLeast(0) } }

    fun toggle() {
        val player = controller ?: return
        if (playing) player.pause() else {
            if (player.playbackState == Player.STATE_ENDED) player.seekToDefaultPosition()
            if (player.playbackState == Player.STATE_IDLE || player.playerError != null) player.prepare()
            player.play()
        }
    }

    fun previous() {
        val player = controller ?: return
        if (player.hasPreviousMediaItem()) player.seekToPreviousMediaItem()
        else if (player.isCurrentMediaItemSeekable) player.seekTo(0)
        if (player.playWhenReady && player.playbackState == Player.STATE_IDLE) player.prepare()
    }

    fun next() {
        val player = controller ?: return
        if (!player.hasNextMediaItem()) return
        player.seekToNextMediaItem()
        if (player.playWhenReady && player.playbackState == Player.STATE_IDLE) player.prepare()
    }

    fun seek(value: Long, expectedId: String? = null) {
        val player = controller ?: return
        if (expectedId != null && player.currentMediaItem?.mediaId != expectedId) return
        if (canSeek) player.seekTo(seekTarget(value, 0, duration))
    }

    fun skip(delta: Long) {
        val player = controller ?: return
        if (canSeek) player.seekTo(seekTarget(player.currentPosition, delta, duration))
    }
}
