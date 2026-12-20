package io.github.limsym.hyplayer

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.DialogWindowProvider
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.LocalDensity
import androidx.core.view.WindowCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.currentStateAsState
import io.github.limsym.hyplayer.atlas.AtlasEvents
import io.github.limsym.hyplayer.atlas.AtlasPane
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import io.github.limsym.hyplayer.data.LibrarySnapshot
import io.github.limsym.hyplayer.data.TagStatus
import io.github.limsym.hyplayer.playback.PlayingQueue

@Composable
fun AtlasScreen(model: PlayerModel, playback: PlayingQueue, compact: Boolean, openPlaylist: () -> Unit) {
    val current = model.active
    Column(Modifier.fillMaxSize()) {
        val hasIndex = current != null && current.ids.isNotEmpty()
        if (!compact || !hasIndex) TitleBar("音乐地图") {
            if (current != null) Action(Mark.List, "查看完整歌单") { model.navigate(Screen.DETAIL) }
            Action(Mark.Link, "选择歌单", onClick = openPlaylist)
        }
        SourceStatus(model, current)
        when {
            current != null && hasIndex -> {
                val checked = current.tags.count { it.value.checkedAt > 0 }
                val failures = current.tags.count { it.value.status == TagStatus.FAILED }
                val total = current.uniqueIds.size
                val now = System.currentTimeMillis()
                val canFetch = current.uniqueIds.any { current.tags[it]?.shouldFetch(now, true) != false }
                val summary = when {
                    failures > 0 -> "已查 $checked / $total 首 · $failures 首失败"
                    checked == 0 && !model.loadingTags -> "点「补全标签」获取曲风和气质"
                    else -> "标签已查 $checked / $total 首"
                }
                val typing = WindowInsets.ime.getBottom(LocalDensity.current) > 0
                Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(start = 20.dp, end = 12.dp),
                    verticalAlignment = Alignment.CenterVertically) {
                    if (compact) {
                        Text(current.playlist.name, fontSize = 17.sp, fontWeight = FontWeight.Bold, maxLines = 1,
                            overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                        if (!typing) Subtle(summary, Modifier.widthIn(max = 204.dp).padding(horizontal = 6.dp), lines = 1)
                    } else Column(Modifier.weight(1f)) {
                        Text(current.playlist.name, fontSize = 15.sp, fontWeight = FontWeight.Medium, maxLines = 1,
                            overflow = TextOverflow.Ellipsis)
                        Subtle(summary, lines = 2)
                    }
                    if (model.loadingTags || canFetch) {
                        TextButton(onClick = model::toggleTags, enabled = !model.loadingIndex) {
                            Text(if (model.loadingTags) "暂停查询" else if (failures > 0) "重试标签" else "补全标签")
                        }
                    } else if (!compact) Symbol(Mark.Check, 21.dp, tones.primary, "标签查询完成")
                    if (compact) {
                        Action(Mark.List, "查看完整歌单") { model.navigate(Screen.DETAIL) }
                        Action(Mark.Link, "选择歌单", onClick = openPlaylist)
                    }
                }
                if (model.loadingTags) LinearProgressIndicator(
                    progress = { checked.toFloat() / total.coerceAtLeast(1) }, modifier = Modifier.fillMaxWidth())
                key(current.playlist.id) {
                    AtlasSurface(model, current, playback, editor = false)
                }
            }
            current != null -> NoticeRow("歌单暂无歌曲", "换一个", openPlaylist)
            model.loadingIndex -> Loading("正在读取歌单")
            else -> Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState())) {
                if (model.opened.isNotEmpty()) {
                    SectionTitle("最近打开", "其它歌单", openPlaylist)
                    model.opened.take(5).forEach { PlaylistRow(it, model, map = true) }
                } else {
                    Column(Modifier.fillMaxWidth().padding(horizontal = 36.dp, vertical = 22.dp),
                        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        Mosaic(Modifier.size(112.dp))
                        Text("从一张歌单开始", fontWeight = FontWeight.SemiBold, fontSize = 21.sp)
                        Subtle("组合筛选曲风、气质和来源。选曲后只播放筛选出的歌曲。")
                        Button(onClick = openPlaylist) { Text("打开歌单") }
                    }
                }
                SectionTitle("网易云榜单")
                ChartGrid { model.openPlaylist(it, map = true) }
            }
        }
    }
}

/** A native, read-only public-tag filter when the system WebView lacks a safe message channel. */
@Composable
internal fun BasicTagsView(model: PlayerModel, snapshot: LibrarySnapshot, playback: PlayingQueue) {
    var selected by remember(snapshot.token) { mutableStateOf<String?>(null) }
    val available = remember(snapshot.tags) {
        snapshot.tags.values.flatMap { it.styles + it.moods }.groupingBy { it }.eachCount().entries.sortedByDescending { it.value }
    }
    val matched = remember(snapshot.token, snapshot.tags, selected) {
        snapshot.uniqueIds.filter { id -> selected == null || snapshot.tags[id]?.let { selected in (it.styles + it.moods) } == true }
    }
    LazyColumn(Modifier.fillMaxSize()) {
        item {
            LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                item { FilterChip(selected == null, onClick = { selected = null }, label = { Text("全部") }) }
                items(available) { (name, count) ->
                    FilterChip(selected == name, onClick = { selected = if (selected == name) null else name },
                        label = { Text("$name · $count") })
                }
            }
        }
        item {
            SectionTitle("已选 ${matched.size} 首", "播放此组") { model.playSource(matched, 0, true, snapshot.token) }
        }
        itemsIndexed(matched, key = { _, id -> id }) { index, id ->
            SongRow(snapshot.songOrPlaceholder(id), songIsCurrent(playback, id), index + 1) {
                model.playSource(matched, index, true, snapshot.token)
            }
        }
    }
}

@Composable
fun EditorDialog(model: PlayerModel, snapshot: LibrarySnapshot) {
    Dialog(onDismissRequest = model::closeEditor, properties = DialogProperties(
        usePlatformDefaultWidth = false, decorFitsSystemWindows = false,
    )) {
        val host = LocalView.current
        val light = tones.background.luminance() >= .4f
        SideEffect {
            (host.parent as? DialogWindowProvider)?.window?.let { window ->
                val bars = WindowCompat.getInsetsController(window, host)
                bars.isAppearanceLightStatusBars = light
                bars.isAppearanceLightNavigationBars = light
            }
        }
        Surface(Modifier.fillMaxSize(), color = tones.background) {
            Box(Modifier.safeDrawingPadding().imePadding(), contentAlignment = Alignment.TopCenter) {
                Column(Modifier.widthIn(max = 680.dp).fillMaxSize()) {
                    TitleBar("曲目分类", model::closeEditor) {
                        TextButton(onClick = model::closeEditor) { Text("完成") }
                    }
                    key(snapshot.token) { AtlasSurface(model, snapshot, null, editor = true) }
                }
            }
        }
    }
}

@Composable
private fun AtlasSurface(model: PlayerModel, snapshot: LibrarySnapshot, playback: PlayingQueue?, editor: Boolean) {
    var failure by remember { mutableStateOf<String?>(null) }
    var loading by remember { mutableStateOf(true) }
    var pane by remember { mutableStateOf<AtlasPane?>(null) }
    val dark = tones.background.luminance() < .4f
    val docs = model.documents
    val fallback = failure
    val lifecycle by LocalLifecycleOwner.current.lifecycle.currentStateAsState()
    val active = lifecycle.isAtLeast(Lifecycle.State.STARTED) &&
        (editor || (model.screen == Screen.MAP && !(model.expanded && playback?.current != null) &&
            !model.showQueue && model.editing == null))
    val close: () -> Unit = if (editor) model::closeEditor else model::back
    if (!editor) BackHandler(enabled = active) {
        pane?.back() ?: model.back()
    }
    if (fallback != null) {
        NoticeRow(fallback, "重试") { failure = null; loading = true }
        if (playback != null) BasicTagsView(model, snapshot, playback)
        else {
            val id = snapshot.uniqueIds.single()
            val tags = snapshot.tags[id]
            Column(Modifier.fillMaxWidth().padding(22.dp).verticalScroll(rememberScrollState())) {
                Text(snapshot.songOrPlaceholder(id).title, fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
                Subtle((tags?.styles.orEmpty() + tags?.moods.orEmpty()).joinToString(" · ").ifBlank { "暂无公开标签" })
                Subtle("基础列表仅供查看。完整编辑需要系统 WebView 支持。")
            }
        }
        return
    }
    Box(Modifier.fillMaxSize()) {
        AndroidView(
            factory = { context ->
                AtlasPane(context, editor, AtlasEvents(
                    choose = { model.playSource(it.ids, it.index, true, it.token) },
                    retryTags = if (editor) model::retryEditorTags else model::toggleTags,
                    pending = { if (editor) docs.pendingEditor = it else docs.pendingMap = it },
                    transfer = docs::request,
                    back = close,
                    viewChanged = { docs.viewport = it },
                    unavailable = { message -> failure = message },
                    loaded = { loading = false },
                )).also { pane = it }
            },
            modifier = Modifier.fillMaxSize(),
            onRelease = { view ->
                view.dispose()
                if (view === pane) {
                    pane = null
                    if (editor) docs.pendingEditor = false else docs.pendingMap = false
                }
            },
            update = { view ->
                view.foreground(active)
                view.update(snapshot, playback?.current?.id, dark, docs.viewport.takeUnless { editor })
            },
        )
        if (loading) Box(Modifier.fillMaxSize().background(tones.background), contentAlignment = Alignment.Center) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                CircularProgressIndicator(Modifier.size(32.dp), strokeWidth = 3.dp)
                Spacer(Modifier.height(14.dp))
                Subtle(if (editor) "正在读取曲目分类" else "正在绘制音乐地图")
            }
        }
    }
}
