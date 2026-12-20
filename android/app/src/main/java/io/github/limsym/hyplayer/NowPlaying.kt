package io.github.limsym.hyplayer

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import io.github.limsym.hyplayer.data.Lyrics
import io.github.limsym.hyplayer.playback.*
import java.util.Locale

internal fun timeText(ms: Long): String {
    val seconds = ms.coerceAtLeast(0) / 1000
    return if (seconds >= 3600) String.format(Locale.ROOT, "%d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
    else String.format(Locale.ROOT, "%d:%02d", seconds / 60, seconds % 60)
}

private fun status(queue: PlayingQueue, transport: Transport): String? = when {
    queue.problem != null -> describe(queue.problem!!, queue.code)
    transport.issue != null -> transport.issue
    queue.retrying && transport.buffering && transport.playing -> "网络中断，正在重试"
    transport.buffering && transport.playing -> "正在缓冲"
    else -> null
}

@Composable
fun MiniPlayer(model: PlayerModel, queue: PlayingQueue, transport: Transport) {
    val track = queue.current ?: return
    val issue = status(queue, transport)
    Column(Modifier.padding(horizontal = 12.dp, vertical = 5.dp).fillMaxWidth()
        .clip(RoundedCornerShape(21.dp)).background(tones.surfaceContainerHigh)) {
        Row(Modifier.fillMaxWidth().padding(start = 9.dp, end = 3.dp, top = 7.dp, bottom = 7.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Row(Modifier.weight(1f).clip(RoundedCornerShape(14.dp)).clickable(onClickLabel = "展开播放器") {
                model.expanded = true
            }, verticalAlignment = Alignment.CenterVertically) {
                Artwork(track.title, track.cover, Modifier.size(45.dp), 12.dp)
                Spacer(Modifier.width(11.dp))
                Column(Modifier.weight(1f).padding(end = 4.dp)) {
                    Text(track.title, fontWeight = FontWeight.SemiBold, fontSize = 15.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(issue ?: track.artist.ifBlank { if (track.local) "本地音乐" else "网易云音乐" },
                        color = if (issue != null && !transport.buffering) tones.error else tones.onSurfaceVariant,
                        fontSize = 12.sp, lineHeight = 18.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
            PlayButton(transport, compact = true)
            Action(Mark.Next, "下一首", transport.canNext, size = 23.dp, onClick = transport::next)
            Action(Mark.Queue, "播放队列", size = 22.dp) { model.showQueue = true }
        }
        if (transport.duration > 0) {
            LinearProgressIndicator(progress = { (transport.position.toFloat() / transport.duration.coerceAtLeast(1)).coerceIn(0f, 1f) },
                modifier = Modifier.fillMaxWidth().height(2.dp), color = tones.primary, trackColor = Color.Transparent,
                drawStopIndicator = {})
        }
    }
}

@Composable
internal fun PlayButton(transport: Transport, compact: Boolean = false) {
    val mark = if (transport.playing) Mark.Pause else Mark.Play
    val label = if (transport.playing) "暂停" else "播放"
    val outer = if (compact) 48.dp else 72.dp
    Box(Modifier.size(outer).clip(CircleShape).clickable(enabled = transport.connected, onClick = transport::toggle),
        contentAlignment = Alignment.Center) {
        Box(Modifier.size(if (compact) 36.dp else 70.dp).background(tones.primary, CircleShape),
            contentAlignment = Alignment.Center) {
            Symbol(mark, if (compact) 19.dp else 34.dp, tones.onPrimary, label)
        }
    }
}

@Composable
private fun Cover(model: PlayerModel, track: QueueTrack, token: String, modifier: Modifier) {
    val embedded by produceState<ImageBitmap?>(null, track.id, token) {
        value = null
        if (track.local) value = model.documentCover(token, track)
    }
    Box(modifier.clip(RoundedCornerShape(26.dp))) {
        Artwork(track.title, track.cover, Modifier.fillMaxSize(), 26.dp, 800)
        embedded?.let { Image(it, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop) }
    }
}

@Composable
fun NowPlaying(model: PlayerModel, queue: PlayingQueue, transport: Transport) {
    val track = queue.current ?: return
    val plan = queue.plan ?: return
    var showLyrics by rememberSaveable { mutableStateOf(false) }
    val background = Brush.verticalGradient(listOf(tones.primaryContainer.copy(alpha = .52f), tones.surface))
    Column(Modifier.fillMaxSize().background(background)) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 9.dp).heightIn(min = 54.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Action(Mark.Down, "收起播放器") { model.expanded = false }
            Column(Modifier.weight(1f), horizontalAlignment = Alignment.CenterHorizontally) {
                Text(plan.source.label, fontSize = 14.sp, fontWeight = FontWeight.Medium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Subtle("${queue.index + 1} / ${plan.size}", lines = 1)
            }
            Action(if (showLyrics) Mark.Disc else Mark.Lyric, if (showLyrics) "显示封面" else "显示歌词",
                tint = if (showLyrics) tones.primary else tones.onSurface) { showLyrics = !showLyrics }
        }
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val landscape = maxWidth > maxHeight && maxWidth >= 540.dp
            val visual: @Composable (Modifier) -> Unit = { modifier ->
                Box(modifier, contentAlignment = Alignment.Center) {
                    if (showLyrics) LyricsPanel(model, track, transport)
                    else Cover(model, track, plan.source.token, Modifier.padding(12.dp).widthIn(max = 430.dp).aspectRatio(1f)
                        .clickable(onClickLabel = "显示歌词") { showLyrics = true })
                }
            }
            if (landscape) Row(Modifier.fillMaxSize().padding(horizontal = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                visual(Modifier.weight(.86f).fillMaxHeight())
                Box(Modifier.weight(1.15f).verticalScroll(rememberScrollState())) { Controls(model, queue, transport) }
            } else if (maxHeight < 505.dp) {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    visual(Modifier.height(220.dp).fillMaxWidth())
                    Controls(model, queue, transport)
                }
            } else Column(Modifier.fillMaxSize()) {
                visual(Modifier.weight(1f).fillMaxWidth().padding(horizontal = 19.dp))
                Controls(model, queue, transport)
            }
        }
    }
}

@Composable
private fun Controls(model: PlayerModel, queue: PlayingQueue, transport: Transport) {
    val track = queue.current ?: return
    val plan = queue.plan ?: return
    val issue = status(queue, transport)
    Column(Modifier.fillMaxWidth().padding(horizontal = 24.dp, vertical = 10.dp)) {
        Text(track.title, fontSize = 24.sp, lineHeight = 30.sp, fontWeight = FontWeight.Bold,
            maxLines = 2, overflow = TextOverflow.Ellipsis)
        Spacer(Modifier.height(4.dp))
        Text(track.artist.ifBlank { if (track.local) "本地音乐" else "网易云音乐" },
            fontSize = 15.sp, color = tones.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
        if (issue != null) Text(issue, Modifier.padding(top = 5.dp), color = if (transport.buffering) tones.primary else tones.error,
            fontSize = 13.sp, lineHeight = 18.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
        Progress(track, transport)
        val mode = when (plan.mode) {
            PlayMode.ORDERED -> Mark.Order to "顺序播放"
            PlayMode.REPEAT_ALL -> Mark.Repeat to "列表循环"
            PlayMode.REPEAT_ONE -> Mark.One to "单曲循环"
            PlayMode.SHUFFLE -> Mark.Shuffle to "随机播放"
        }
        Row(Modifier.fillMaxWidth().padding(vertical = 8.dp), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween) {
            Action(mode.first, mode.second, size = 22.dp) {
                val next = PlayMode.entries[(plan.mode.ordinal + 1) % PlayMode.entries.size]
                Playback.setMode(next)
                model.notice(listOf("顺序播放", "列表循环", "单曲循环", "随机播放")[next.ordinal])
            }
            Action(Mark.Previous, "上一首", transport.canPrevious || transport.canSeek, size = 34.dp, onClick = transport::previous)
            PlayButton(transport)
            Action(Mark.Next, "下一首", transport.canNext, size = 34.dp, onClick = transport::next)
            Action(Mark.Queue, "播放队列", size = 24.dp) { model.showQueue = true }
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            TextButton(enabled = transport.canSeek, onClick = { transport.skip(-10_000) }) { Text("−10 秒") }
            if (track.local) Subtle("本地文件")
            else TextButton(onClick = { model.editPlaying(track) }) {
                Symbol(Mark.Edit, 17.dp)
                Spacer(Modifier.width(6.dp))
                Text("分类")
            }
            TextButton(enabled = transport.canSeek, onClick = { transport.skip(10_000) }) { Text("+10 秒") }
        }
        queue.quality?.takeIf { !track.local }?.let {
            val name = qualityName(it)
            Subtle("实际音质 · $name", Modifier.align(Alignment.CenterHorizontally))
        }
    }
}

@Composable
private fun Progress(track: QueueTrack, transport: Transport) {
    var drag by remember(track.id) { mutableStateOf<Float?>(null) }
    val duration = transport.duration.takeIf { it > 0 } ?: track.durationMs
    val p = drag ?: (transport.position.toFloat() / duration.coerceAtLeast(1L)).coerceIn(0f, 1f)
    Slider(value = p, onValueChange = { drag = it }, modifier = Modifier.fillMaxWidth().semantics { contentDescription = "播放进度" },
        enabled = transport.canSeek, onValueChangeFinished = {
            // A tap may finish before recomposition. Use the final drag value, not the last rendered fraction.
            drag?.let { fraction -> transport.seek((fraction * duration).toLong(), track.mediaId) }
            drag = null
        })
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
        Subtle(timeText(if (drag == null) transport.position else (p * duration).toLong()))
        Subtle(if (duration > 0) timeText(duration) else "--:--")
    }
}

@Composable
private fun LyricsPanel(model: PlayerModel, track: QueueTrack, transport: Transport) {
    if (track.local) { Subtle("本地音频暂无在线歌词"); return }
    var retry by remember(track.id) { mutableIntStateOf(0) }
    var lyrics by remember(track.id) { mutableStateOf<Lyrics?>(null) }
    var failure by remember(track.id) { mutableStateOf<String?>(null) }
    LaunchedEffect(track.id, retry) {
        failure = null
        try { lyrics = model.lyrics(track.id, retry > 0) }
        catch (error: Exception) { rethrowCancellation(error); failure = describe(error) }
    }
    val data = lyrics
    when {
        failure != null -> NoticeRow(failure!!, "重试") { retry++ }
        data == null -> Loading("正在读取歌词")
        data.instrumental -> Subtle("纯音乐")
        data.plain.isNotBlank() -> Text(data.plain, Modifier.verticalScroll(rememberScrollState()).padding(18.dp), lineHeight = 32.sp)
        data.lines.isEmpty() -> Subtle("暂无歌词")
        else -> {
            val current by remember(data) { derivedStateOf { data.activeIndex(transport.position) } }
            val state = rememberLazyListState()
            BoxWithConstraints(Modifier.fillMaxSize()) {
                val gutter = maxHeight * .36f
                LaunchedEffect(current, track.id) {
                    if (current >= 0 && !state.isScrollInProgress) state.animateScrollToItem(current)
                }
                LazyColumn(state = state, modifier = Modifier.fillMaxSize(), contentPadding = PaddingValues(vertical = gutter)) {
                    itemsIndexed(data.lines, key = { _, line -> line.atMs }) { i, line ->
                        val active = current == i
                        Column(Modifier.fillMaxWidth().clickable(enabled = transport.canSeek) { transport.seek(line.atMs, track.mediaId) }
                            .padding(horizontal = 14.dp, vertical = 10.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                            Text(line.text, color = if (active) tones.primary else tones.onSurfaceVariant, fontSize = 19.sp,
                                fontWeight = if (active) FontWeight.Bold else FontWeight.Normal, textAlign = TextAlign.Center)
                            line.translation?.let { Text(it, fontSize = 14.sp, lineHeight = 20.sp,
                                color = if (active) tones.primary else tones.onSurfaceVariant, textAlign = TextAlign.Center) }
                        }
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun QueueSheet(model: PlayerModel, queue: PlayingQueue) {
    val plan = queue.plan ?: return
    val list = rememberLazyListState(initialFirstVisibleItemIndex = (queue.index - 2).coerceAtLeast(0))
    var input by rememberSaveable(plan.source.token) { mutableStateOf("") }
    var searching by rememberSaveable(plan.source.token) { mutableStateOf(false) }
    var confirm by rememberSaveable(plan.token) { mutableStateOf(false) }
    var locate by remember(plan.source.token) { mutableIntStateOf(0) }
    val results = remember(plan, input) { plan.matchingIndices(input) }
    val focus = remember { FocusRequester() }
    val currentIndex = queue.index.coerceIn(0, plan.size - 1)
    LaunchedEffect(plan.source.token, input, locate) {
        if (results.isNotEmpty()) list.scrollToItem(if (input.isNotBlank()) 0 else (currentIndex - 2).coerceAtLeast(0))
    }
    ModalBottomSheet(onDismissRequest = { model.showQueue = false }, sheetState = rememberModalBottomSheetState(true),
        containerColor = tones.surface) {
        val keyboard = LocalFocusManager.current
        fun locateCurrent() {
            keyboard.clearFocus()
            input = ""
            searching = false
            locate++
        }
        Column(Modifier.fillMaxWidth().fillMaxHeight(.78f).imePadding()) {
            Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("播放队列", fontWeight = FontWeight.Bold, fontSize = 21.sp, maxLines = 1,
                        overflow = TextOverflow.Ellipsis)
                    Subtle(plan.source.label, lines = 1)
                }
                Action(Mark.Search, "搜索队列", tint = if (searching) tones.primary else tones.onSurface) {
                    if (searching) locateCurrent() else searching = true
                }
                TextButton(onClick = { confirm = true }) { Text("清空") }
                Action(Mark.Close, "关闭队列") { model.showQueue = false }
            }
            if (searching) {
                LaunchedEffect(Unit) { focus.requestFocus() }
                OutlinedTextField(input, { input = it.take(128) }, Modifier.fillMaxWidth()
                    .padding(horizontal = 18.dp, vertical = 5.dp).focusRequester(focus), singleLine = true,
                    placeholder = { Text("搜歌名、歌手或专辑", maxLines = 1, overflow = TextOverflow.Ellipsis) },
                    shape = RoundedCornerShape(16.dp),
                    trailingIcon = { Action(Mark.Close, "关闭队列搜索") { locateCurrent() } })
            }
            Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                Subtle(if (input.isNotBlank()) "找到 ${results.size} / ${plan.size} 首"
                    else "第 ${currentIndex + 1} / ${plan.size} 首", Modifier.weight(1f), lines = 1)
                TextButton(onClick = { locateCurrent() }) {
                    Symbol(Mark.Equalizer, 16.dp)
                    Spacer(Modifier.width(5.dp))
                    Text("定位当前")
                }
            }
            LazyColumn(state = list, modifier = Modifier.weight(1f)) {
                if (results.isEmpty()) item { NoticeRow("队列中没有匹配的歌曲") }
                items(results, key = { index -> plan.order[index] }) { index ->
                    val item = plan.track(index)
                    val active = index == currentIndex
                    Row(Modifier.fillMaxWidth().background(if (active) tones.secondaryContainer else Color.Transparent)
                        .semantics { selected = active }
                        .clickable { keyboard.clearFocus(); Playback.go(index, plan.token) }
                        .padding(start = 20.dp, end = 5.dp, top = 7.dp, bottom = 7.dp),
                        verticalAlignment = Alignment.CenterVertically) {
                        Box(Modifier.width(48.dp)) {
                            if (active) Symbol(Mark.Equalizer, 20.dp, tones.primary, "当前歌曲")
                            else Subtle((index + 1).toString(), lines = 1)
                        }
                        Column(Modifier.weight(1f).padding(end = 6.dp)) {
                            Text(item.title, maxLines = 1, overflow = TextOverflow.Ellipsis, fontWeight = FontWeight.Medium,
                                color = if (active) tones.primary else tones.onSurface)
                            if (item.artist.isNotEmpty()) Subtle(item.artist, lines = 1)
                        }
                        if (item.durationMs > 0) Subtle(timeText(item.durationMs))
                        Box {
                            var open by remember(plan.token, currentIndex, index) { mutableStateOf(false) }
                            Action(Mark.Options, "第 ${index + 1} 首 · ${item.title} · 更多操作", tint = tones.onSurfaceVariant,
                                size = 22.dp) { keyboard.clearFocus(); open = true }
                            DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
                                if (!active && index != currentIndex + 1) DropdownMenuItem(
                                    leadingIcon = { Symbol(Mark.Next, 19.dp) },
                                    text = { Text(if (plan.mode == PlayMode.REPEAT_ONE) "移到当前歌曲之后" else "下一首播放") },
                                    onClick = {
                                        open = false
                                        if (Playback.moveNext(index, currentIndex, plan.token)) locateCurrent()
                                    })
                                DropdownMenuItem(leadingIcon = { Symbol(Mark.Close, 19.dp) },
                                    text = { Text("从队列移除") }, onClick = {
                                        open = false
                                        if (plan.size == 1) confirm = true else Playback.remove(index, currentIndex, plan.token)
                                    })
                            }
                        }
                    }
                }
            }
        }
    }
    if (confirm) Confirm("清空播放队列？", "将停止播放并移除队列中的 ${plan.size} 首歌。原歌单和本地文件都会保留。",
        close = { confirm = false }) {
        model.showQueue = false
        model.expanded = false
        Playback.clear(plan.token)
    }
}
