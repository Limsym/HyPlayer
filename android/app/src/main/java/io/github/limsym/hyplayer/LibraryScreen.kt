package io.github.limsym.hyplayer

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.*
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import io.github.limsym.hyplayer.data.Playlist
import io.github.limsym.hyplayer.data.Song
import io.github.limsym.hyplayer.playback.PlayingQueue
import io.github.limsym.hyplayer.playback.QueueTrack
import kotlin.math.PI
import kotlin.math.sin

internal val charts = listOf("3778678" to "热歌榜", "3779629" to "新歌榜", "19723756" to "飙升榜", "2884035" to "原创榜")

@Composable
fun LibraryScreen(model: PlayerModel, playback: PlayingQueue, local: () -> Unit, openPlaylist: () -> Unit) {
    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().heightIn(min = 64.dp).padding(start = 19.dp, end = 10.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Image(painterResource(R.drawable.hyplayer_icon), null, Modifier.size(34.dp))
            Spacer(Modifier.width(9.dp))
            Text("HyPlayer", Modifier.weight(1f), fontWeight = FontWeight.Bold, fontSize = 25.sp, letterSpacing = (-.8).sp)
            Action(Mark.Link, "打开网易云歌单", onClick = openPlaylist)
            Action(Mark.Search, "搜索歌曲") { model.navigate(Screen.SEARCH) }
        }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 20.dp)) {
            item("hero") { LocalFeature(model.openingFile, local) }
            if (model.recent.isNotEmpty()) {
                item("history") { SectionTitle("最近播放", "全部") { model.navigate(Screen.HISTORY) } }
                items(model.recent.take(3), key = { song -> "recent-${song.id}" }) { song ->
                    SongRow(song, active = songIsCurrent(playback, song.id)) { model.playHistory(song.id) }
                }
            }
            if (model.opened.isNotEmpty()) {
                item("opened") { SectionTitle("最近打开", "打开歌单", openPlaylist) }
                items(model.opened.take(4), key = { "opened-${it.id}" }) { list -> PlaylistRow(list, model) }
            }
            val account = model.session.account
            if (account?.uid != null) {
                item("directory") { SectionTitle("我的歌单", "刷新", model::refreshDirectory) }
                if (model.directoryBusy && model.lists.isEmpty()) item { Loading("正在读取歌单") }
                model.directoryError?.let { error -> item { NoticeRow(error, "重试", model::refreshDirectory) } }
                val (owned, saved) = model.lists.partition { it.ownedBy(account.uid.orEmpty()) }
                items(owned, key = { "own-${it.id}" }) { PlaylistRow(it, model) }
                if (saved.isNotEmpty()) item { SectionTitle("收藏的歌单") }
                items(saved, key = { "save-${it.id}" }) { PlaylistRow(it, model) }
                if (!model.directoryBusy && model.lists.isEmpty() && model.directoryError == null) {
                    item { NoticeRow("还没有歌单，可通过链接打开。", "打开", openPlaylist) }
                }
            } else {
                item("login") {
                    Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 6.dp)
                        .clip(RoundedCornerShape(18.dp)).background(tones.surfaceContainerLowest)
                        .clickable { model.navigate(Screen.PROFILE) }.padding(15.dp),
                        verticalAlignment = Alignment.CenterVertically) {
                        Box(Modifier.size(42.dp).background(tones.secondaryContainer, CircleShape),
                            contentAlignment = Alignment.Center) { Symbol(Mark.Person, 22.dp, tones.primary) }
                        Spacer(Modifier.width(13.dp))
                        Column(Modifier.weight(1f)) {
                            Text("登录网易云音乐", fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
                            Subtle("查看你创建和收藏的歌单")
                        }
                        Symbol(Mark.More, 18.dp, tones.onSurfaceVariant)
                    }
                }
            }
            item("charts") {
                SectionTitle("网易云榜单", "打开歌单", openPlaylist)
                ChartGrid { model.openPlaylist(it) }
            }
            if (model.recent.isEmpty()) {
                item("map") {
                    SectionTitle("音乐地图")
                    Row(Modifier.fillMaxWidth().clickable { model.navigate(Screen.MAP) }
                        .padding(horizontal = 22.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                        Mosaic(Modifier.size(58.dp))
                        Spacer(Modifier.width(14.dp))
                        Column(Modifier.weight(1f)) {
                            Text("按分类听歌", fontSize = 16.sp, fontWeight = FontWeight.Medium)
                            Subtle("用曲风、气质和来源组合筛选")
                        }
                        Symbol(Mark.More, 18.dp, tones.onSurfaceVariant)
                    }
                }
            }
        }
    }
}

@Composable
private fun LocalFeature(busy: Boolean, action: () -> Unit) {
    val shape = RoundedCornerShape(24.dp)
    Box(Modifier.padding(start = 20.dp, end = 20.dp, top = 6.dp, bottom = 8.dp).fillMaxWidth().clip(shape)
        .background(Brush.linearGradient(listOf(Color(0xFF103A46), Color(0xFF116A74), Color(0xFF3BA29C))))) {
        Canvas(Modifier.matchParentSize()) {
            repeat(11) { i ->
                val y = size.height * (.22f + .069f * i)
                val line = Path().apply {
                    moveTo(0f, y + size.height * .23f)
                    cubicTo(size.width * .35f, y + size.height * .8f, size.width * .6f,
                        y - size.height * .65f, size.width, y - size.height * .34f)
                }
                drawPath(line, Color.White.copy(.09f), style = Stroke(1.dp.toPx()))
            }
        }
        DiscArt(Modifier.align(Alignment.CenterEnd).offset(x = 46.dp, y = 19.dp).size(192.dp), "hyplayer", false)
        Column(Modifier.padding(start = 22.dp, top = 20.dp, end = 12.dp, bottom = 18.dp)
            .fillMaxWidth(.61f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text("本地音乐", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 24.sp, lineHeight = 30.sp)
            Text("可一次选择多首", color = Color(0xFFC7E6E8), fontSize = 13.sp, lineHeight = 19.sp)
            Spacer(Modifier.height(8.dp))
            Button(onClick = action, enabled = !busy, colors = ButtonDefaults.buttonColors(
                containerColor = Color(0xFFDBFBF2), contentColor = Color(0xFF08454A)),
                contentPadding = PaddingValues(horizontal = 15.dp, vertical = 10.dp)) {
                Symbol(Mark.Folder, 18.dp)
                Spacer(Modifier.width(7.dp))
                Text(if (busy) "正在读取" else "选择音频", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            }
        }
    }
}

@Composable
internal fun ChartGrid(choose: (String) -> Unit) {
    Column(Modifier.padding(horizontal = 20.dp, vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        charts.chunked(2).forEachIndexed { row, pair ->
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                pair.forEachIndexed { column, (id, title) ->
                    val design = row * 2 + column
                    val colors = palettes[listOf(1, 0, 2, 3)[design]]
                    Box(Modifier.weight(1f).heightIn(min = 94.dp).clip(RoundedCornerShape(18.dp))
                        .background(Brush.linearGradient(colors.take(2))).clickable { choose(id) }) {
                        Canvas(Modifier.matchParentSize()) {
                            val x = size.width * .82f
                            val y = size.height * .64f
                            val unit = size.height * .048f
                            val ink = colors[2].copy(alpha = .72f)
                            when (design) {
                                0 -> repeat(13) { i ->
                                    drawCircle(ink, unit * (i + 1) * .97f, Offset(x, y), style = Stroke(unit * .32f))
                                }
                                1 -> rotate(-18f, Offset(x, y)) {
                                    repeat(15) { i ->
                                        val t = (i - 7) * .94f
                                        val height = unit * (1.6f + 6.2f * (.5f + .5f * sin(t * PI / 4)).toFloat())
                                        drawLine(ink, Offset(x + t * unit, y - height), Offset(x + t * unit, y + height),
                                            unit * .44f, StrokeCap.Round)
                                    }
                                }
                                2 -> repeat(10) { i ->
                                    val t = y + unit * (i - 5) * 1.4f
                                    val path = Path().apply {
                                        moveTo(x - 10 * unit, t + unit * 8)
                                        lineTo(x - 2 * unit, t - unit * 3)
                                        lineTo(x + unit, t + unit)
                                        lineTo(x + 8 * unit, t - unit * 10)
                                    }
                                    drawPath(path, ink, style = Stroke(.34f * unit, join = StrokeJoin.Round))
                                }
                                else -> repeat(13) { i ->
                                    rotate(i * 14f, Offset(x, y)) {
                                        drawOval(ink, Offset(x - unit * 8, y - unit * 3.1f),
                                            androidx.compose.ui.geometry.Size(unit * 16, unit * 6.2f), style = Stroke(unit * .35f))
                                    }
                                }
                            }
                        }
                        Column(Modifier.padding(horizontal = 16.dp, vertical = 13.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                            Text(title, color = Color.White, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
                            Box(Modifier.size(25.dp).background(Color.White.copy(.19f), CircleShape),
                                contentAlignment = Alignment.Center) { Symbol(Mark.More, 16.dp, Color.White) }
                        }
                    }
                }
            }
        }
    }
}

@Composable
internal fun Mosaic(modifier: Modifier) {
    Row(modifier.clip(RoundedCornerShape(12.dp)), horizontalArrangement = Arrangement.spacedBy(2.dp)) {
        listOf(listOf(0, 3), listOf(2, 1, 4)).forEachIndexed { column, items ->
            Column(Modifier.weight(if (column == 0) 1.25f else 1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                items.forEachIndexed { i, color ->
                    Box(Modifier.weight(if (i == 0) 1.6f else 1f).fillMaxWidth()
                        .background(Brush.linearGradient(palettes[color].drop(1))))
                }
            }
        }
    }
}

@Composable
internal fun PlaylistRow(playlist: Playlist, model: PlayerModel, map: Boolean = false) {
    Row(Modifier.fillMaxWidth().clickable { model.openPlaylist(playlist.id, map = map) }.padding(start = 20.dp, end = 8.dp, top = 7.dp, bottom = 7.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Artwork(playlist.name, playlist.cover, Modifier.size(54.dp))
        Spacer(Modifier.width(13.dp))
        Column(Modifier.weight(1f)) {
            Text(playlist.name, fontWeight = FontWeight.Medium, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Subtle("${playlist.count} 首")
        }
        if (map) Symbol(Mark.More, 18.dp, tones.onSurfaceVariant)
        else Action(Mark.Map, "打开${playlist.name}的音乐地图", tint = tones.primary, size = 20.dp) {
            model.openPlaylist(playlist.id, map = true)
        }
    }
}

@Composable
internal fun SongRow(song: Song, active: Boolean = false, number: Int? = null, onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().background(if (active) tones.secondaryContainer else Color.Transparent)
        .clickable(onClick = onClick).padding(horizontal = 20.dp, vertical = 9.dp),
        verticalAlignment = Alignment.CenterVertically) {
        if (number == null) Artwork(song.title, song.cover, Modifier.size(46.dp), 10.dp)
        else Box(Modifier.width(34.dp), contentAlignment = Alignment.CenterStart) {
            if (active) Symbol(Mark.Equalizer, 18.dp, tones.primary) else Subtle(number.toString(), lines = 1)
        }
        Spacer(Modifier.width(if (number == null) 13.dp else 6.dp))
        Column(Modifier.weight(1f)) {
            Text(song.title, color = if (active) tones.primary else tones.onSurface, fontWeight = FontWeight.Medium,
                fontSize = 16.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            val subtitle = listOf(song.artist, song.album).filter(String::isNotBlank).joinToString(" · ")
            if (subtitle.isNotEmpty()) Subtle(subtitle, lines = 1)
        }
        if (active && number == null) Symbol(Mark.Equalizer, 20.dp, tones.primary)
        else if (song.durationMs > 0) Subtle(timeText(song.durationMs), Modifier.padding(start = 8.dp))
    }
}

@Composable
fun HistoryScreen(model: PlayerModel, queue: PlayingQueue) {
    Column(Modifier.fillMaxSize()) {
        TitleBar("最近播放", model::back)
        LazyColumn {
            if (model.recent.isEmpty()) item { NoticeRow("还没有播放记录") }
            items(model.recent, key = { it.id }) { song ->
                SongRow(song, songIsCurrent(queue, song.id)) { model.playHistory(song.id) }
            }
        }
    }
}

@Composable
fun SearchScreen(model: PlayerModel, queue: PlayingQueue) {
    val focus = LocalFocusManager.current
    fun submit() { focus.clearFocus(); model.search() }
    Column(Modifier.fillMaxSize()) {
        TitleBar("搜索歌曲", model::back)
        OutlinedTextField(model.searchText, model::updateQuery, Modifier.fillMaxWidth().padding(horizontal = 20.dp),
            shape = RoundedCornerShape(20.dp), placeholder = { Text("输入歌曲名或歌手") }, singleLine = true,
            leadingIcon = { Action(Mark.Search, "开始搜索") { submit() } },
            trailingIcon = { if (model.searchText.isNotEmpty()) Action(Mark.Close, "清空搜索") { model.updateQuery("") } },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search), keyboardActions = KeyboardActions(onSearch = { submit() }))
        Spacer(Modifier.height(10.dp))
        LazyColumn(contentPadding = PaddingValues(bottom = 16.dp)) {
            items(model.searchResult, key = { it.id }) { song ->
                SongRow(song, songIsCurrent(queue, song.id)) { focus.clearFocus(); model.playSearch(song.id) }
            }
            if (model.searchBusy) item { Loading("正在搜索") }
            else if (model.nextOffset != null) item {
                TextButton(onClick = { model.search(true) }, modifier = Modifier.fillMaxWidth()) { Text("加载更多") }
            }
            model.searchStatus?.let { text -> item { NoticeRow(text, "重试") { submit() } } }
            if (model.searchText.isBlank()) item {
                SectionTitle("从榜单开始")
                ChartGrid { focus.clearFocus(); model.openPlaylist(it) }
            }
        }
    }
}
