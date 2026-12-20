package io.github.limsym.hyplayer

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import io.github.limsym.hyplayer.data.LibrarySnapshot
import io.github.limsym.hyplayer.playback.PlayingQueue
import kotlinx.coroutines.launch
import kotlin.random.Random

@Composable
internal fun SourceStatus(model: PlayerModel, current: LibrarySnapshot?) {
    if (model.loadingIndex) LinearProgressIndicator(Modifier.fillMaxWidth())
    else if (current != null && model.loadingDetails && current.ids.isNotEmpty()) {
        LinearProgressIndicator(progress = { (current.readyCount.toFloat() / current.uniqueIds.size).coerceIn(0f, 1f) },
            modifier = Modifier.fillMaxWidth())
    }
    val error = model.sourceError
    if (error != null && !model.loadingDetails && !model.loadingIndex) NoticeRow(error, "重试", model::retrySource)
    else if (current != null && !model.loadingDetails && !model.loadingIndex && current.readyCount < current.uniqueIds.size) {
        NoticeRow("还有 ${current.uniqueIds.size - current.readyCount} 首缺少详情，已保留原顺序", "补查", model::retrySource)
    }
}

@Composable
fun DetailScreen(model: PlayerModel, queue: PlayingQueue) {
    val current = model.active
    val list = rememberLazyListState()
    var filtering by rememberSaveable { mutableStateOf(false) }
    var raw by rememberSaveable { mutableStateOf("") }
    val query = raw.trim()
    val ids = remember(current?.ids, if (query.isEmpty()) null else current?.songs, query) {
        if (current == null) emptyList() else if (query.isEmpty()) current.ids else current.ids.filter { id ->
            val item = current.songs[id]
            id == query || item != null && (item.title.contains(query, true) || item.artist.contains(query, true) ||
                item.album.contains(query, true))
        }
    }
    val scope = rememberCoroutineScope()
    var previousQuery by rememberSaveable { mutableStateOf(query) }
    LaunchedEffect(query) {
        if (query != previousQuery) {
            previousQuery = query
            list.scrollToItem(0)
        }
    }
    val currentRow = remember(ids, queue.plan?.token, queue.index) {
        val active = queue.current ?: return@remember -1
        val plan = queue.plan ?: return@remember -1
        val slot = plan.order[queue.index]
        if (ids.getOrNull(slot) == active.id && plan.source.token == current?.token &&
            plan.tracks.size == ids.size && ids.indices.all { ids[it] == plan.tracks[it].id }) slot
        else ids.indexOf(active.id)
    }
    Column(Modifier.fillMaxSize()) {
        TitleBar("歌单", model::back) {
            if (currentRow >= 0) Action(Mark.Equalizer, "定位当前歌曲", tint = tones.primary) {
                scope.launch { list.scrollToItem(currentRow + if (filtering) 1 else 2) }
            }
            Action(Mark.Search, "歌单内搜索") {
                filtering = !filtering
                if (!filtering) raw = ""
            }
            Action(Mark.Reload, "刷新歌单", enabled = !model.loadingIndex && current != null) {
                current?.let { model.openPlaylist(it.playlist.id, refresh = true) }
            }
        }
        if (filtering) {
            OutlinedTextField(raw, { raw = it.take(128) }, Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 6.dp),
                singleLine = true, placeholder = { Text("筛选歌曲、歌手或专辑") }, shape = RoundedCornerShape(16.dp),
                trailingIcon = { Action(Mark.Close, "清除筛选") { raw = ""; filtering = false } })
        }
        SourceStatus(model, current)
        if (current == null) {
            if (model.loadingIndex) Loading("正在读取歌单")
            return@Column
        }
        LazyColumn(state = list, contentPadding = PaddingValues(bottom = 22.dp)) {
            if (!filtering) item(key = "header") {
                Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically) {
                    Artwork(current.playlist.name, current.playlist.cover, Modifier.size(98.dp), 17.dp, 320)
                    Spacer(Modifier.width(16.dp))
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text(current.playlist.name, fontSize = 22.sp, fontWeight = FontWeight.Bold, lineHeight = 28.sp,
                            maxLines = 3, overflow = TextOverflow.Ellipsis)
                        Subtle("${current.ids.size} 首" + when {
                            current.cached -> " · 本地缓存"
                            model.loadingDetails -> " · 已读取 ${current.readyCount} 首详情"
                            else -> ""
                        })
                    }
                }
            }
            item(key = "actions") {
                Row(Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Button(onClick = { model.playSource(ids, 0, false, current.token) }, enabled = ids.isNotEmpty(),
                        modifier = Modifier.weight(1f), contentPadding = PaddingValues(8.dp, 12.dp)) {
                        Symbol(Mark.Play, 17.dp)
                        Spacer(Modifier.width(6.dp))
                        Text(if (filtering) "播放 ${ids.size} 首" else "播放全部", maxLines = 1)
                    }
                    FilledTonalButton(onClick = { model.navigate(Screen.MAP) }, modifier = Modifier.weight(1f),
                        contentPadding = PaddingValues(8.dp, 12.dp)) {
                        Symbol(Mark.Map, 17.dp)
                        Spacer(Modifier.width(6.dp))
                        Text("音乐地图", maxLines = 1)
                    }
                    Action(Mark.Shuffle, "随机播放", ids.isNotEmpty()) {
                        model.playSource(ids, Random.nextInt(ids.size), false, current.token, shuffle = true)
                    }
                }
            }
            if (ids.isEmpty()) item { NoticeRow(if (query.isBlank()) "这个歌单暂时没有歌曲" else "未找到匹配歌曲") }
            itemsIndexed(ids, key = { index, id -> "$index:$id" }) { index, id ->
                val song = current.songs[id]
                if (song != null) SongRow(song, currentRow == index, index + 1) {
                    model.playSource(ids, index, false, current.token)
                } else {
                    Row(Modifier.fillMaxWidth().clickable { model.playSource(ids, index, false, current.token) }
                        .padding(horizontal = 20.dp, vertical = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                        Subtle((index + 1).toString(), Modifier.width(40.dp), 1)
                        Column(Modifier.weight(1f)) {
                            Text("歌曲 $id", fontSize = 15.sp)
                            Subtle(if (id in current.missing) "详情缺失，可按 ID 尝试播放" else "等待歌曲详情")
                        }
                    }
                }
            }
        }
    }
}
