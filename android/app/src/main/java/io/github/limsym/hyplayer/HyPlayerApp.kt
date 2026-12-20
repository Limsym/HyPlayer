package io.github.limsym.hyplayer

import android.view.Window
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.layout.layout
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.limsym.hyplayer.playback.Playback
import io.github.limsym.hyplayer.playback.PlayingQueue
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.collectLatest

private enum class Open { PLAYLIST, MAP, SONGS }

@Composable
fun HyPlayerApp(model: PlayerModel, transport: Transport, window: Window, reconnect: () -> Unit) {
    val prefs by model.preferences.collectAsStateWithLifecycle()
    val playback by Playback.state.collectAsStateWithLifecycle()
    val snackbar = remember { SnackbarHostState() }
    var dialog by rememberSaveable { mutableStateOf<Open?>(null) }
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { files ->
        model.playDocuments(files)
    }
    val pickAudio = {
        try { picker.launch(arrayOf("audio/*")) }
        catch (_: android.content.ActivityNotFoundException) { model.notice("设备上没有可用的文件选择器") }
    }
    val libraryState = key(model.session.generation) { rememberSaveableStateHolder() }
    val detailState = key(model.session.generation, model.active?.playlist?.id) { rememberSaveableStateHolder() }
    LaunchedEffect(model) { model.messages.collectLatest { snackbar.showSnackbar(it) } }
    LaunchedEffect(playback.notice) { playback.notice?.let { snackbar.showSnackbar(it) } }
    BackHandler(enabled = model.screen != Screen.LIBRARY || model.expanded || model.showQueue) { model.back() }

    PlayerTheme(prefs.appearance, window) {
        Surface(Modifier.fillMaxSize(), color = tones.background) {
            BoxWithConstraints(Modifier.fillMaxSize().safeDrawingPadding().imePadding(), contentAlignment = Alignment.TopCenter) {
                val width = Modifier.widthIn(max = 940.dp).fillMaxSize()
                var footer by remember { mutableIntStateOf(0) }
                val landscape = maxWidth >= 540.dp && maxHeight < 520.dp && maxWidth > maxHeight
                val railLabels = maxHeight >= 350.dp
                val keyboard = WindowInsets.ime.getBottom(LocalDensity.current) > 0
                val topLevel = model.screen in listOf(Screen.LIBRARY, Screen.MAP, Screen.PROFILE)
                Row(width) {
                    if (landscape && !keyboard && (topLevel || playback.current != null)) {
                        SideRail(model, playback, transport, topLevel, railLabels)
                    }
                    Column(Modifier.weight(1f).fillMaxHeight()) {
                        Box(Modifier.weight(1f).fillMaxWidth()) {
                            MapPage(model, playback, landscape || keyboard) { dialog = Open.MAP }
                            when (model.screen) {
                                Screen.LIBRARY -> libraryState.SaveableStateProvider("library") {
                                    LibraryScreen(model, playback, pickAudio, openPlaylist = { dialog = Open.PLAYLIST })
                                }
                                Screen.PROFILE -> ProfileScreen(model, prefs, pickAudio,
                                    enterIds = { dialog = Open.SONGS })
                                Screen.DETAIL -> detailState.SaveableStateProvider("playlist") { DetailScreen(model, playback) }
                                Screen.SEARCH -> SearchScreen(model, playback)
                                Screen.HISTORY -> HistoryScreen(model, playback)
                                Screen.MAP -> Unit
                            }
                        }
                        Column(Modifier.onSizeChanged { footer = it.height }) {
                            if (!landscape && !keyboard) {
                                if (playback.current != null) MiniPlayer(model, playback, transport)
                                if (topLevel) Navigation(model.screen, model::navigate)
                            }
                        }
                    }
                }
                if (model.expanded && playback.current != null) {
                    Surface(width, color = tones.background) { NowPlaying(model, playback, transport) }
                }
                if (transport.unavailable) {
                    Surface(Modifier.align(Alignment.TopCenter).widthIn(max = 600.dp), shadowElevation = 4.dp) {
                        NoticeRow("播放服务已断开", "重新连接", reconnect)
                    }
                }
                val inset = with(LocalDensity.current) { footer.toDp() }
                // A mode or network notice should never cover transport controls or a navigation tab.
                val messageArea = if (model.expanded && playback.current != null)
                    Modifier.align(Alignment.TopCenter).padding(top = 54.dp)
                else Modifier.align(Alignment.BottomCenter).padding(bottom = inset)
                SnackbarHost(snackbar, messageArea.widthIn(max = 620.dp))
            }
        }
        if (model.showQueue && playback.plan != null) QueueSheet(model, playback)
        model.editing?.let { EditorDialog(model, it) }
        ClassificationDialogs(model.documents)
        dialog?.let { kind ->
            OpenDialog(kind, close = { dialog = null }) { ids ->
                if (kind == Open.SONGS) model.playIds(ids) else model.openPlaylist(ids.single(), map = kind == Open.MAP)
                dialog = null
            }
        }
    }
}

// A quick trip to the library or the original playlist should not restart Chromium.
// A hidden page is neither placed nor interactive. Nothing is retained across an account,
// playlist or discard change. Release the renderer after a short, bounded return window.
@Composable
private fun MapPage(model: PlayerModel, playback: PlayingQueue, compact: Boolean, open: () -> Unit) {
    val shown = model.screen == Screen.MAP
    val playlist = model.active?.playlist?.id
    val mayReturn = model.screen == Screen.LIBRARY || model.screen == Screen.DETAIL
    key(model.session.generation, playlist, model.documents.mapReset) {
        var retained by remember { mutableStateOf(false) }
        LaunchedEffect(shown, mayReturn) {
            if (shown) retained = playlist != null
            else {
                if (retained && mayReturn) delay(20_000)
                retained = false
            }
        }
        if (shown || (retained && mayReturn)) {
            val visibility = if (shown) Modifier else Modifier.clearAndSetSemantics { }.layout { child, size ->
                val measured = child.measure(size)
                layout(measured.width, measured.height) { /* Pause layout and drawing until the tab returns. */ }
            }
            Box(Modifier.fillMaxSize().then(visibility)) { AtlasScreen(model, playback, compact, open) }
        }
    }
}

private val destinations = listOf(
    Triple(Screen.LIBRARY, "音乐库", Mark.Library), Triple(Screen.MAP, "音乐地图", Mark.Map),
    Triple(Screen.PROFILE, "我的", Mark.Person),
)

@Composable
private fun SideRail(model: PlayerModel, playback: PlayingQueue, transport: Transport, topLevel: Boolean, labels: Boolean) {
    val track = playback.current
    Column(Modifier.width(82.dp).fillMaxHeight().verticalScroll(rememberScrollState()).padding(vertical = 4.dp),
        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(5.dp)) {
        if (topLevel) for ((destination, title, icon) in destinations) {
            val active = destination == model.screen
            val tint = if (active) tones.primary else tones.onSurfaceVariant
            Column(Modifier.width(74.dp).heightIn(min = 48.dp).clip(RoundedCornerShape(18.dp))
                .background(if (active) tones.primaryContainer else tones.background)
                .semantics { selected = active }.clickable(role = Role.Tab) { if (!active) model.navigate(destination) }
                .padding(6.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
                Symbol(icon, 21.dp, tint, if (labels) null else title)
                if (labels) Text(title, color = tint, fontSize = 12.sp, lineHeight = 18.sp,
                    maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
        if (track != null) {
            if (topLevel) HorizontalDivider(Modifier.width(42.dp).padding(vertical = 5.dp))
            Artwork(track.title, track.cover, Modifier.size(49.dp).clip(RoundedCornerShape(14.dp))
                .clickable(onClickLabel = "展开播放器 · ${track.title}", role = Role.Button) { model.expanded = true })
            PlayButton(transport, compact = true)
            Action(Mark.Queue, "播放队列", size = 22.dp) { model.showQueue = true }
        }
    }
}

@Composable
private fun Navigation(screen: Screen, change: (Screen) -> Unit) {
    Row(Modifier.fillMaxWidth().background(tones.background).padding(horizontal = 15.dp, vertical = 3.dp),
        verticalAlignment = Alignment.CenterVertically) {
        for ((destination, text, icon) in destinations) {
            val active = destination == screen
            val color = if (active) tones.primary else tones.onSurfaceVariant
            Column(Modifier.weight(1f).clip(RoundedCornerShape(20.dp))
                .semantics { selected = active }.clickable(role = Role.Tab) { if (!active) change(destination) }
                .padding(vertical = 5.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                Box(Modifier.size(60.dp, 30.dp).then(if (active)
                    Modifier.background(tones.primaryContainer, RoundedCornerShape(16.dp)) else Modifier),
                    contentAlignment = Alignment.Center) { Symbol(icon, 21.dp, color) }
                Spacer(Modifier.height(2.dp))
                Text(text, fontSize = 12.sp, lineHeight = 16.sp, color = color,
                    fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal)
            }
        }
    }
}

@Composable
private fun OpenDialog(kind: Open, close: () -> Unit, choose: (List<String>) -> Unit) {
    var input by rememberSaveable { mutableStateOf("") }
    val songs = kind == Open.SONGS
    val ids = enteredIds(input, songs)
    AlertDialog(onDismissRequest = close, title = { Text(if (songs) "按歌曲 ID 播放" else "打开网易云歌单") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(input, { input = it.take(2048) }, singleLine = !songs, maxLines = if (songs) 4 else 1,
                    placeholder = { Text(if (songs) "用空格或逗号分隔歌曲 ID" else "歌单 ID 或完整链接", fontSize = 14.sp) },
                    shape = RoundedCornerShape(16.dp), isError = input.isNotBlank() && ids.isEmpty(),
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
                    keyboardActions = KeyboardActions(onDone = { if (ids.isNotEmpty()) choose(ids) }))
                Subtle(if (songs) "每次最多输入 30 首，按输入顺序播放。"
                    else "例如 3778678。短链接请先复制其中的歌单 ID。")
            }
        },
        confirmButton = {
            Button(enabled = ids.isNotEmpty(), onClick = { choose(ids) }) { Text(if (songs) "播放" else "打开") }
        },
        dismissButton = { TextButton(onClick = close) { Text("取消") } })
}

@Composable
internal fun Loading(label: String) {
    Row(Modifier.fillMaxWidth().padding(22.dp), verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        CircularProgressIndicator(Modifier.size(19.dp), strokeWidth = 2.dp)
        Subtle(label)
    }
}

internal fun songIsCurrent(queue: PlayingQueue, id: String) = queue.current?.id == id
