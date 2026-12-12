package io.github.limsym.hyplayer

import android.content.ComponentName
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.OpenableColumns
import android.system.Os
import android.system.OsConstants
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import androidx.webkit.WebViewCompat
import com.google.common.util.concurrent.ListenableFuture
import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.NeteaseProvider
import io.github.limsym.hyplayer.playback.PlaybackService
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@UnstableApi
class MainActivity : ComponentActivity() {
    private var controller by mutableStateOf<MediaController?>(null)
    private var controllerFuture: ListenableFuture<MediaController>? = null
    private var playback by mutableStateOf(PlaybackUi())
    private var pendingLocalItems: List<MediaItem>? = null

    override fun onCreate(savedInstanceState: android.os.Bundle?) {
        super.onCreate(savedInstanceState)
        setContent { MaterialTheme { Prototype() } }
    }

    override fun onStart() {
        super.onStart()
        val token = SessionToken(this, ComponentName(this, PlaybackService::class.java))
        val future = MediaController.Builder(this, token).buildAsync()
        controllerFuture = future
        future.addListener({
            if (controllerFuture === future) {
                try {
                    val connected = future.get()
                    connected.addListener(listener)
                    controller = connected
                    refresh(connected)
                    pendingLocalItems?.let { items ->
                        pendingLocalItems = null
                        start(connected, items)
                    }
                } catch (_: Exception) {
                    playback = PlaybackUi(status = "无法连接播放服务")
                }
            }
        }, ContextCompat.getMainExecutor(this))
    }

    override fun onStop() {
        controller?.removeListener(listener)
        controller = null
        controllerFuture?.let(MediaController::releaseFuture)
        controllerFuture = null
        super.onStop()
    }

    private val listener = object : Player.Listener {
        override fun onEvents(player: Player, events: Player.Events) = refresh(player)
    }

    private fun refresh(player: Player) {
        playback = PlaybackUi(
            title = player.mediaMetadata.title?.toString().orEmpty(),
            playing = player.isPlaying || (player.playWhenReady && player.playbackState == Player.STATE_BUFFERING),
            canSeek = player.isCurrentMediaItemSeekable,
            size = player.mediaItemCount,
            status = player.playerError?.let(::playbackError) ?: when (player.playbackState) {
                Player.STATE_BUFFERING -> "缓冲中"
                Player.STATE_ENDED -> "播放结束"
                else -> if (player.isPlaying) "播放中" else "已暂停"
            },
        )
    }

    @Composable
    private fun Prototype() {
        val scope = rememberCoroutineScope()
        var phone by remember { mutableStateOf("") }
        var country by remember { mutableStateOf("86") }
        var password by remember { mutableStateOf("") }
        var ids by remember { mutableStateOf("") }
        var nickname by remember { mutableStateOf<String?>(null) }
        var notice by remember { mutableStateOf("") }
        var busy by remember { mutableStateOf(true) }
        val device = remember { deviceSummary() }
        val local = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { files ->
            if (files.isNotEmpty()) {
                scope.launch {
                    try {
                        val items = withContext(Dispatchers.IO) { files.map(::localItem) }
                        // The picker can deliver its result before the controller reconnects.
                        controller?.let { start(it, items) } ?: run { pendingLocalItems = items }
                    } catch (error: Exception) {
                        if (error is CancellationException) throw error
                        notice = "无法读取选择的文件"
                    }
                }
            }
        }

        LaunchedEffect(Unit) {
            try {
                nickname = withContext(Dispatchers.IO) { NeteaseProvider.get(this@MainActivity).account() }
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                notice = message(error)
            } finally {
                busy = false
            }
        }

        Scaffold { insets ->
            Column(Modifier.fillMaxSize().padding(insets).verticalScroll(rememberScrollState()).padding(24.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text("HyPlayer P0", style = MaterialTheme.typography.headlineMedium)
                Text(playback.title.ifBlank { "尚未选择曲目" }, style = MaterialTheme.typography.titleLarge)
                if (playback.size > 0) Text("${playback.status} · ${playback.size} 首")
                Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                    TextButton(onClick = { controller?.seekToPreviousMediaItem() }, enabled = playback.size > 0) { Text("上一首") }
                    Button(onClick = {
                        controller?.let { player ->
                            if (player.isPlaying || (player.playWhenReady && player.playbackState == Player.STATE_BUFFERING)) player.pause()
                            else {
                                if (player.playbackState == Player.STATE_ENDED) player.seekToDefaultPosition()
                                if (player.playerError != null) player.prepare()
                                player.play()
                            }
                        }
                    }, enabled = controller != null && playback.size > 0) { Text(if (playback.playing) "暂停" else "播放") }
                    TextButton(onClick = { controller?.seekToNextMediaItem() }, enabled = playback.size > 0) { Text("下一首") }
                    TextButton(onClick = { controller?.let { it.seekTo(it.currentPosition + 10_000) } }, enabled = playback.canSeek) { Text("+10 秒") }
                }
                Button(onClick = { local.launch(arrayOf("audio/*")) }, enabled = controller != null && !busy) { Text("选择本地音频") }
                Text("网易云账户", style = MaterialTheme.typography.titleMedium)
                if (nickname == null) {
                    OutlinedTextField(country, { country = it.filter(Char::isDigit).take(4) }, label = { Text("国家区号") }, singleLine = true)
                    OutlinedTextField(phone, { phone = it.filter(Char::isDigit).take(20) }, label = { Text("手机号") }, singleLine = true)
                    OutlinedTextField(password, { password = it }, label = { Text("网易云密码") }, singleLine = true,
                        visualTransformation = PasswordVisualTransformation())
                    Button(enabled = !busy && phone.length >= 5 && country.isNotBlank() && password.isNotBlank(), onClick = {
                        val input = password
                        val number = phone
                        val region = country
                        password = ""
                        busy = true
                        notice = "正在登录"
                        scope.launch {
                            try {
                                nickname = withContext(Dispatchers.IO) { NeteaseProvider.get(this@MainActivity).login(number, region, input) }
                                notice = "登录成功"
                            } catch (error: Exception) {
                                if (error is CancellationException) throw error
                                notice = message(error)
                            } finally { busy = false }
                        }
                    }) { Text("登录") }
                } else {
                    Text(nickname.orEmpty())
                    TextButton(enabled = !busy, onClick = {
                        busy = true
                        // Stop an account-bound queue before clearing the session.
                        controller?.let { player ->
                            if (player.currentMediaItem?.mediaId?.startsWith("ncm-song-") == true) player.clearMediaItems()
                        }
                        scope.launch {
                            try {
                                withContext(Dispatchers.IO) { NeteaseProvider.get(this@MainActivity).logout() }
                                nickname = null
                                notice = "已退出"
                            } catch (error: Exception) {
                                if (error is CancellationException) throw error
                                notice = message(error)
                            } finally { busy = false }
                        }
                    }) { Text("退出登录") }
                }
                OutlinedTextField(ids, { ids = it.take(700) }, Modifier.fillMaxWidth(),
                    label = { Text("歌曲 ID，逗号或空格分隔") }, singleLine = true)
                Button(enabled = !busy && controller != null && ids.isNotBlank(), onClick = {
                    val selected = ids.trim().split(Regex("[,，\\s]+")).filter(String::isNotBlank).distinct()
                    busy = true
                    notice = "正在读取歌曲信息"
                    scope.launch {
                        try {
                            val items = withContext(Dispatchers.IO) {
                                NeteaseProvider.get(this@MainActivity).songs(selected).map { song ->
                                    MediaItem.Builder().setMediaId("ncm-song-${song.id}")
                                        .setMediaMetadata(MediaMetadata.Builder().setTitle(song.title).setArtist(song.artist).build()).build()
                                }
                            }
                            notice = ""
                            controller?.let { start(it, items) } ?: run { notice = "播放服务暂时不可用，请重试" }
                        } catch (error: Exception) {
                            if (error is CancellationException) throw error
                            notice = message(error)
                        } finally { busy = false }
                    }
                }) { Text("播放在线队列") }
                if (notice.isNotBlank()) Text(notice)
                Text("设备信息", style = MaterialTheme.typography.titleMedium)
                Text(device)
            }
        }
    }

    private fun localItem(uri: Uri): MediaItem {
        // Keep access available to the playback service after the activity leaves the foreground.
        try { contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        catch (_: SecurityException) { /* A provider may grant only temporary access. */ }
        val name = contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)
            ?.use { if (it.moveToFirst()) it.getString(0) else null } ?: "本地音频"
        return MediaItem.Builder().setMediaId(uri.toString())
            .setMediaMetadata(MediaMetadata.Builder().setTitle(name).build()).build()
    }

    private fun start(player: MediaController, items: List<MediaItem>) {
        player.setMediaItems(items)
        player.prepare()
        player.play()
    }

    private fun deviceSummary(): String {
        val webView = WebViewCompat.getCurrentWebViewPackage(this)?.versionName ?: "未检测到"
        val page = runCatching { Os.sysconf(OsConstants._SC_PAGESIZE).toString() }.getOrDefault("未知")
        val width = resources.configuration.screenWidthDp
        return "${Build.MODEL} · Android ${Build.VERSION.RELEASE} · API ${Build.VERSION.SDK_INT}\n" +
            "构建 ${Build.DISPLAY}\nWebView $webView\n${Build.SUPPORTED_ABIS.joinToString()} · 页大小 $page B · 宽 $width dp"
    }
}

private data class PlaybackUi(val title: String = "", val playing: Boolean = false,
    val canSeek: Boolean = false, val size: Int = 0, val status: String = "")

private fun playbackError(error: PlaybackException): String {
    val providerError = generateSequence<Throwable>(error) { it.cause }.filterIsInstance<NeteaseError>().firstOrNull()
    return if (providerError == null) "播放失败（${error.errorCodeName}）" else message(providerError)
}

private fun message(error: Exception): String {
    val detail = (error as? NeteaseError)?.code?.let { "（$it）" }.orEmpty()
    return when ((error as? NeteaseError)?.kind) {
        NeteaseError.Kind.NETWORK -> "网络连接失败，请重试"
        NeteaseError.Kind.ACCOUNT -> "登录失败或会话已失效，请重新登录$detail"
        NeteaseError.Kind.NOT_AVAILABLE -> "当前歌曲不可用$detail"
        NeteaseError.Kind.TRIAL -> "当前歌曲仅提供试听"
        NeteaseError.Kind.INSECURE_SOURCE -> "平台未提供安全音源"
        NeteaseError.Kind.STORAGE -> "无法保存会话，请重试"
        NeteaseError.Kind.HTTP, NeteaseError.Kind.API -> "网易云请求失败$detail"
        NeteaseError.Kind.PROTOCOL -> "网易云响应格式无法识别"
        null -> if (error is IllegalArgumentException) "请输入 1–30 个有效的数字歌曲 ID" else "操作失败，请重试"
    }
}
