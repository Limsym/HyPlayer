package io.github.limsym.hyplayer

import android.app.Application
import android.content.Intent
import android.graphics.BitmapFactory
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.OpenableColumns
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.net.toUri
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import io.github.limsym.hyplayer.data.*
import io.github.limsym.hyplayer.playback.*
import java.util.UUID
import kotlinx.coroutines.*
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.stateIn

enum class Screen { LIBRARY, DETAIL, MAP, PROFILE, SEARCH, HISTORY }

class PlayerModel(application: Application) : AndroidViewModel(application) {
    private val app = application
    val documents = AtlasDocuments(application, viewModelScope)
    private val provider = NeteaseProvider.get(app)
    private val library = MusicLibrary.get(app)
    private val settings = UserPreferences(app)
    val preferences = settings.values.stateIn(viewModelScope, SharingStarted.Eagerly, Preferences())
    private val notices = Channel<String>(Channel.CONFLATED)
    val messages = notices.receiveAsFlow()

    var screen by mutableStateOf(Screen.LIBRARY)
        private set
    var expanded by mutableStateOf(false)
    var showQueue by mutableStateOf(false)
    var session by mutableStateOf(provider.session())
        private set
    var authBusy by mutableStateOf(false)
        private set
    var authError by mutableStateOf<String?>(null)
        private set
    var lists by mutableStateOf<List<Playlist>>(emptyList())
        private set
    var opened by mutableStateOf<List<Playlist>>(emptyList())
        private set
    var recent by mutableStateOf<List<Song>>(emptyList())
        private set
    var directoryBusy by mutableStateOf(false)
        private set
    var directoryError by mutableStateOf<String?>(null)
        private set
    var active by mutableStateOf<LibrarySnapshot?>(null)
        private set
    var loadingIndex by mutableStateOf(false)
        private set
    var loadingDetails by mutableStateOf(false)
        private set
    var loadingTags by mutableStateOf(false)
        private set
    var sourceError by mutableStateOf<String?>(null)
        private set
    var searchText by mutableStateOf("")
        private set
    var searchResult by mutableStateOf<List<Song>>(emptyList())
        private set
    var searchBusy by mutableStateOf(false)
        private set
    var searchStatus by mutableStateOf<String?>(null)
        private set
    var nextOffset by mutableStateOf<Int?>(null)
        private set
    var openingFile by mutableStateOf(false)
        private set

    private var playlistId: String? = null
    private var origin = Screen.LIBRARY
    private var connected = false
    private var visible = false
    private var accountChecked = false
    private var pending: QueueSelection? = null
    private var pendingTimeout: Job? = null
    private var directoryJob: Job? = null
    private var historyJob: Job? = null
    private var sourceJob: Job? = null
    private var tagsJob: Job? = null
    private var searchJob: Job? = null
    private var selectionJob: Job? = null
    private var searchToken = UUID.randomUUID().toString()
    private val subscription = provider.observe { updated ->
        viewModelScope.launch { if (updated == provider.session()) updateSession(updated) }
    }

    init { restoreAccount() }

    fun notice(message: String) { notices.trySend(message) }

    fun navigate(destination: Screen) {
        if (screen == Screen.MAP && destination != Screen.MAP && documents.pendingMap) {
            documents.guard { navigate(destination) }
            return
        }
        if (destination == Screen.MAP && screen != Screen.MAP) origin = screen
        if (destination != Screen.SEARCH) {
            searchJob?.cancel()
            searchBusy = false
        }
        screen = destination
        if (destination == Screen.HISTORY || destination == Screen.LIBRARY) observeHistory()
    }

    fun back() {
        when {
            showQueue -> showQueue = false
            expanded -> expanded = false
            screen == Screen.MAP -> navigate(origin.takeUnless { it == Screen.MAP } ?: Screen.LIBRARY)
            else -> navigate(Screen.LIBRARY)
        }
    }

    fun onConnected(available: Boolean) {
        connected = available
        if (!available) return
        val waiting = pending
        cancelPending()
        if (waiting != null) play(waiting) else Playback.restore(session, localOnly = !accountChecked)
    }

    fun foreground(value: Boolean) {
        visible = value
        if (!value) cancelPending()
    }

    fun cancelPending() {
        pendingTimeout?.cancel()
        pendingTimeout = null
        pending = null
    }

    fun restoreAccount() = authenticate { checkAccount() }

    private fun checkAccount() {
        if (provider.account() != null && provider.session().account?.uid == null)
            throw NeteaseError(NeteaseError.Kind.ACCOUNT)
    }

    fun login(phone: String, country: String, password: String) = authenticate {
        provider.login(phone, country, password)
        if (provider.session().account?.uid == null) checkAccount()
    }

    fun logout() = authenticate { provider.logout() }

    private fun authenticate(action: () -> Unit) {
        if (authBusy) return
        authBusy = true
        authError = null
        viewModelScope.launch {
            var verified = false
            try {
                withContext(Dispatchers.IO) { action() }
                verified = true
            } catch (error: Exception) {
                rethrowCancellation(error)
                authError = describe(error)
            } finally {
                authBusy = false
                val now = provider.session()
                updateSession(now)
                accountChecked = verified || now.account?.uid != null
                if (connected) Playback.restore(now, localOnly = !accountChecked)
                if (accountChecked) refreshDirectory()
            }
        }
    }

    private fun updateSession(updated: Session) {
        if (updated == session) return
        documents.resetView()
        closeEditor()
        val lost = session.account != null && updated.account == null
        if (lost || (session.account != null && session.owner != updated.owner)) Playback.removeSavedOnlineQueue(app)
        session = updated
        if (pending?.plan?.local != true) cancelPending()
        historyJob?.cancel()
        historyJob = null
        directoryJob?.cancel()
        sourceJob?.cancel()
        tagsJob?.cancel()
        searchJob?.cancel()
        selectionJob?.cancel()
        openingFile = false
        directoryBusy = false
        loadingIndex = false
        loadingDetails = false
        loadingTags = false
        searchBusy = false
        active = null
        playlistId = null
        lists = emptyList()
        opened = emptyList()
        recent = emptyList()
        searchText = ""
        searchResult = emptyList()
        searchStatus = null
        nextOffset = null
        directoryError = null
        sourceError = null
        if (screen != Screen.PROFILE) screen = Screen.LIBRARY
        if (Playback.state.value.plan?.local != true) {
            expanded = false
            showQueue = false
        }
        if (lost && !authBusy) {
            refreshDirectory()
            authError = "登录状态已失效，请重新登录"
            notice(authError!!)
        }
    }

    fun refreshDirectory() {
        val scope = session
        directoryJob?.cancel()
        observeHistory()
        directoryJob = viewModelScope.launch {
            directoryBusy = true
            directoryError = null
            try {
                opened = library.opened(scope)
                if (scope.account == null) return@launch
                val cached = library.cachedDirectory(scope)
                if (cached.isNotEmpty()) lists = cached
                val page = library.directory(scope)
                if (page.complete) lists = page.lists else {
                    lists = (page.lists + cached).distinctBy(Playlist::id)
                    directoryError = "歌单目录未取全，已保留缓存"
                }
            } catch (error: Exception) {
                rethrowCancellation(error)
                if (scope == session) directoryError = describe(error)
            } finally {
                if (isActive) directoryBusy = false
            }
        }
    }

    private fun observeHistory() {
        if (historyJob?.isActive == true) return
        val scope = session
        historyJob = viewModelScope.launch {
            try {
                library.recent(scope).collect { songs ->
                    if (scope == session) recent = songs
                }
            } catch (error: Exception) { rethrowCancellation(error) }
        }
    }

    fun openPlaylist(id: String, map: Boolean = false, refresh: Boolean = false) {
        if (!validId(id)) { notice("请输入有效的歌单 ID 或分享链接"); return }
        if (documents.pendingMap) {
            documents.guard { openPlaylist(id, map, refresh) }
            return
        }
        val scope = session
        val previous = active?.takeIf { it.playlist.id == id }
        if (!refresh && previous != null) {
            navigate(if (map) Screen.MAP else Screen.DETAIL)
            return
        }
        playlistId = id
        if (map) {
            if (screen != Screen.MAP) origin = Screen.LIBRARY
            screen = Screen.MAP
        } else navigate(Screen.DETAIL)
        sourceJob?.cancel()
        tagsJob?.cancel()
        loadingTags = false
        loadingDetails = false
        sourceError = null
        active = previous
        sourceJob = viewModelScope.launch {
            loadingIndex = true
            try {
                if (previous == null) active = library.cached(scope, id)
                val fresh = library.open(scope, id)
                ensureActive()
                val saved = active
                if (fresh.completeIndex || saved == null || saved.ids.size < fresh.ids.size) active = fresh
                if (!fresh.completeIndex) sourceError = "平台只返回 ${fresh.ids.size} / ${fresh.playlist.count} 首，尚未取全"
                opened = (listOf(fresh.playlist) + opened).distinctBy(Playlist::id).take(12)
            } catch (error: Exception) {
                rethrowCancellation(error)
                if (scope == session) sourceError = if (active == null) describe(error) else "已显示缓存 · ${describe(error)}"
            } finally {
                if (isActive) loadingIndex = false
            }
            active?.takeIf { scope == session && !it.cached }?.let { hydrate(scope, it) }
        }
    }

    fun retrySource() {
        val current = active
        if (current == null || current.cached || !current.completeIndex) {
            playlistId?.let { openPlaylist(it, screen == Screen.MAP, refresh = true) }
            return
        }
        sourceJob?.cancel()
        sourceError = null
        sourceJob = viewModelScope.launch { hydrate(session, current) }
    }

    private suspend fun hydrate(scope: Session, snapshot: LibrarySnapshot) {
        loadingDetails = true
        try {
            library.hydrate(scope, snapshot) page@{ progress ->
                val current = active?.takeIf { it.token == snapshot.token } ?: return@page
                if (scope != session) return@page
                active = current.withPage(progress)
                if (progress.error != null) sourceError = describe(progress.error!!)
                Playback.hydrate(snapshot.token, progress.songs.associateBy(Song::id))
            }
        } catch (error: Exception) {
            rethrowCancellation(error)
            if (scope == session) sourceError = describe(error)
        } finally {
            if (currentCoroutineContext().isActive) loadingDetails = false
        }
    }

    fun toggleTags() {
        if (loadingTags) {
            tagsJob?.cancel()
            loadingTags = false
            return
        }
        val snapshot = active ?: return
        val scope = session
        tagsJob = viewModelScope.launch {
            loadingTags = true
            try {
                library.enrich(scope, snapshot, true) { records ->
                    val current = active?.takeIf { it.token == snapshot.token } ?: return@enrich
                    active = current.copy(tags = current.tags + records)
                }
            } catch (error: Exception) {
                rethrowCancellation(error)
                if (scope == session) notice(describe(error))
            } finally { if (isActive) loadingTags = false }
        }
    }

    fun updateQuery(value: String) {
        searchJob?.cancel()
        searchText = value.take(120)
        searchBusy = false
        searchStatus = null
        searchResult = emptyList()
        nextOffset = null
        searchToken = UUID.randomUUID().toString()
    }

    fun search(more: Boolean = false) {
        val term = searchText.trim()
        if (term.isBlank() || searchBusy) return
        val offset = if (more) nextOffset ?: return else 0
        val token = searchToken
        val account = session
        searchJob?.cancel()
        searchJob = viewModelScope.launch {
            searchBusy = true
            searchStatus = null
            try {
                val page = library.search(account, term, offset)
                if (token != searchToken || account != session || screen != Screen.SEARCH) return@launch
                val before = if (more) searchResult else emptyList()
                searchResult = (before + page.songs).distinctBy(Song::id)
                nextOffset = page.nextOffset.takeIf { searchResult.size > before.size }
                searchStatus = if (searchResult.isEmpty()) "没有找到匹配的歌曲" else null
            } catch (error: Exception) {
                rethrowCancellation(error)
                if (token == searchToken) searchStatus = describe(error)
            } finally { if (isActive) searchBusy = false }
        }
    }

    // Room may reorder rows between pointer down and up. Resolve the ID against the latest data.
    fun playSearch(id: String) = playList(searchResult, searchResult.indexOfFirst { it.id == id },
        QueueSource(SourceKind.SEARCH, "搜索结果", searchToken))
    fun playHistory(id: String) = playList(recent, recent.indexOfFirst { it.id == id },
        QueueSource(SourceKind.RECENT, "最近播放", "history"))

    fun playSource(ids: List<String>, index: Int, map: Boolean, token: String, shuffle: Boolean = false): Boolean {
        val snapshot = active ?: return false
        if (snapshot.token != token || index !in ids.indices || ids.size > snapshot.ids.size) return false
        val allowed = snapshot.ids.toHashSet()
        if (ids.any { it !in allowed } || (map && ids.distinct().size != ids.size)) return false
        val source = QueueSource(if (map) SourceKind.ATLAS else SourceKind.PLAYLIST,
            (if (map) "音乐地图 · " else "") + snapshot.playlist.name.take(460), token)
        return playList(ids.map(snapshot::songOrPlaceholder), index, source, shuffle)
    }

    private fun playList(songs: List<Song>, index: Int, source: QueueSource, shuffle: Boolean = false): Boolean {
        if (index !in songs.indices) return false
        selectionJob?.cancel()
        openingFile = false
        val request = QueuePlan.create(source, songs.map(QueueTrack::from), index, session.owner, session.generation,
            if (shuffle) PlayMode.SHUFFLE else PlayMode.ORDERED)
        return play(request)
    }

    fun playIds(ids: List<String>) {
        if (ids.size !in 1..30 || !ids.all(::validId)) { notice("请输入 1 至 30 个有效的歌曲 ID"); return }
        val scope = session
        selectionJob?.cancel()
        openingFile = false
        selectionJob = viewModelScope.launch {
            try {
                val page = library.inputSongs(scope, ids)
                if (page.found.isEmpty()) { notice("没有返回这些歌曲的详情"); return@launch }
                if (page.missing.isNotEmpty()) notice("${page.missing.size} 首缺少详情，已保留其余歌曲")
                val request = QueuePlan.create(QueueSource(SourceKind.DIRECT, "歌曲 ID", UUID.randomUUID().toString()),
                    page.found.map(QueueTrack::from), 0, scope.owner, scope.generation)
                if (session == scope) play(request)
            } catch (error: Exception) { rethrowCancellation(error); notice(describe(error)) }
        }
    }

    fun playDocuments(files: List<Uri>) {
        if (files.isEmpty()) return
        selectionJob?.cancel()
        selectionJob = viewModelScope.launch {
            openingFile = true
            try {
                val selected = files.asSequence().filter { it.scheme == "content" && it.toString().length in 11..8192 }
                    .distinct().take(5_000).toList()
                if (selected.isEmpty()) { notice("没有可读取的音频，请重新选择"); return@launch }
                val first = withContext(Dispatchers.IO) { localTrack(selected.first()) }
                val items = selected.mapIndexed { index, uri ->
                    if (index == 0) first else QueueTrack(uri.toString(), "本地音频 ${index + 1}")
                }
                val source = QueueSource(SourceKind.LOCAL, "本地音乐", UUID.randomUUID().toString())
                if (!play(QueuePlan.create(source, items, 0, session.owner, session.generation))) return@launch
                if (items.size != files.size) notice("已打开 ${items.size} 个不重复的音频文件")
                openingFile = false
                // The first track is already starting. Populate labels and persist remaining grants in order.
                for (page in selected.drop(1).chunked(24)) {
                    val metadata = withContext(Dispatchers.IO) {
                        page.mapNotNull { uri ->
                            ensureActive()
                            runCatching { localTrack(uri) }.getOrNull()
                        }.associateBy(QueueTrack::id)
                    }
                    val waiting = pending
                    if (waiting != null && waiting.plan.source.token == source.token) {
                        pending = waiting.copy(plan = waiting.plan.withLocalMetadata(metadata))
                    } else Playback.hydrateLocal(source.token, metadata)
                }
            } catch (error: Exception) {
                rethrowCancellation(error)
                notice("无法打开音频，请检查文件是否仍可读取")
            } finally { if (isActive) openingFile = false }
        }
    }

    private var coverKey: Pair<String, String>? = null
    private var cover: ImageBitmap? = null

    // Remember just the most recent local document, including an empty result. Reopening
    // Now Playing does not reopen a slow SAF provider or repeatedly decode a large embedded image.
    suspend fun documentCover(token: String, track: QueueTrack): ImageBitmap? {
        if (!track.local) return null
        val key = token to track.id
        if (key == coverKey) return cover
        val image = withContext(Dispatchers.IO) {
            runCatching {
                val reader = MediaMetadataRetriever()
                try {
                    reader.setDataSource(app, track.id.toUri())
                    val bytes = reader.embeddedPicture ?: return@runCatching null
                    val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                    BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)
                    if (options.outWidth <= 0 || options.outHeight <= 0) return@runCatching null
                    options.inJustDecodeBounds = false
                    options.inSampleSize = 1
                    while (maxOf(options.outWidth, options.outHeight) / options.inSampleSize > 1200)
                        options.inSampleSize *= 2
                    BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)?.asImageBitmap()
                } finally { reader.release() }
            }.getOrNull()
        }
        currentCoroutineContext().ensureActive()
        if (Playback.state.value.plan?.source?.token == token && Playback.state.value.current?.id == track.id) {
            cover = image
            coverKey = key
        }
        return image
    }

    private fun localTrack(uri: Uri): QueueTrack {
        require(uri.scheme == "content")
        val resolver = app.contentResolver
        try { resolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        catch (_: SecurityException) { /* Temporary grants remain usable in the current session. */ }
        val name = resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)
            ?.use { if (it.moveToFirst()) it.getString(0) else null } ?: "本地音频"
        val fallback = name.substringBeforeLast('.').ifBlank { name }.take(1024)
        val reader = MediaMetadataRetriever()
        return try {
            reader.setDataSource(app, uri)
            val title = reader.extractMetadata(MediaMetadataRetriever.METADATA_KEY_TITLE)?.takeIf { it.isNotBlank() }
            val artist = reader.extractMetadata(MediaMetadataRetriever.METADATA_KEY_ARTIST)
            val album = reader.extractMetadata(MediaMetadataRetriever.METADATA_KEY_ALBUM)
            val duration = reader.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull()
            QueueTrack(uri.toString(), title?.take(1024) ?: fallback, artist.orEmpty().take(2048),
                album.orEmpty().take(1024), durationMs = duration?.coerceAtLeast(0) ?: 0)
        } catch (_: Exception) {
            QueueTrack(uri.toString(), fallback)
        } finally { reader.release() }
    }

    private fun play(request: QueueSelection): Boolean {
        if (!connected) {
            if (!visible) return false
            cancelPending()
            pending = request
            pendingTimeout = viewModelScope.launch {
                delay(9_000)
                pending = null
                notice("播放服务尚未就绪，请重新选曲")
            }
            return true
        }
        if (Playback.choose(request)) return true
        notice("播放服务已断开，或账号已更换，请重新选曲")
        return false
    }

    var editing by mutableStateOf<LibrarySnapshot?>(null)
        private set
    private var editorJob: Job? = null

    fun editPlaying(track: QueueTrack) {
        val song = track.song() ?: return
        val account = session
        editorJob?.cancel()
        editorJob = viewModelScope.launch {
            try {
                val snapshot = library.single(account, song.id, song)
                if (account != session) return@launch
                editing = snapshot
                library.enrich(account, snapshot, true) { updates ->
                    if (editing?.token == snapshot.token) editing = snapshot.copy(tags = snapshot.tags + updates)
                    active?.takeIf { song.id in it.ids }?.let { active = it.copy(tags = it.tags + updates) }
                }
            } catch (error: Exception) { rethrowCancellation(error); notice(describe(error)) }
        }
    }

    fun retryEditorTags() {
        val selected = editing ?: return
        val account = session
        editorJob?.cancel()
        editorJob = viewModelScope.launch {
            try {
                library.enrich(account, selected, true) { updates ->
                    if (session == account && editing?.token == selected.token) {
                        editing = selected.copy(tags = selected.tags + updates)
                        active?.takeIf { selected.ids.single() in it.ids }?.let { active = it.copy(tags = it.tags + updates) }
                    }
                }
            } catch (error: Exception) { rethrowCancellation(error); notice(describe(error)) }
        }
    }

    fun closeEditor() = documents.guard(editor = true) {
        editorJob?.cancel()
        editing = null
    }

    suspend fun lyrics(id: String, refresh: Boolean) = library.lyrics(session, id, refresh)
    suspend fun currentTrack(id: String, fallback: Song?) = library.single(session, id, fallback)

    fun theme(value: Appearance) = perform { settings.setAppearance(value) }
    fun quality(value: String) = perform { settings.setQuality(value); notice("下次解析音源时使用新音质") }
    fun clearHistory() = perform { library.clearRecent(session); recent = emptyList(); notice("最近播放已清空") }
    fun clearCache() = perform {
        sourceJob?.cancel()
        tagsJob?.cancel()
        directoryJob?.cancel()
        loadingIndex = false
        loadingDetails = false
        loadingTags = false
        directoryBusy = false
        documents.resetView()
        coverKey = null
        cover = null
        library.clearMetadata(session)
        active = null
        opened = emptyList()
        lists = emptyList()
        notice("已清除歌单、歌词和标签缓存，个人分类已保留")
    }

    private fun perform(block: suspend () -> Unit) {
        viewModelScope.launch {
            try { block() } catch (error: Exception) { rethrowCancellation(error); notice(describe(error)) }
        }
    }

    override fun onCleared() {
        subscription.close()
        notices.close()
        super.onCleared()
    }
}

internal fun rethrowCancellation(error: Exception) { if (error is CancellationException) throw error }

internal fun describe(error: Exception): String {
    val problem = error as? NeteaseError
    return if (problem != null) describe(problem.kind, problem.code) else "操作失败，请重试"
}

internal fun describe(kind: NeteaseError.Kind, code: Int? = null): String {
    val detail = code?.let { "（$it）" }.orEmpty()
    return when (kind) {
        NeteaseError.Kind.NETWORK -> "网络连接失败，请重试"
        NeteaseError.Kind.ACCOUNT -> "登录未通过或会话失效，请重新登录$detail"
        NeteaseError.Kind.NOT_AVAILABLE -> "此次未取得播放地址，请检查登录状态$detail"
        NeteaseError.Kind.EXPIRED -> "播放地址已过期，轻触播放键重新获取"
        NeteaseError.Kind.EMPTY_SOURCE -> "平台返回空的播放地址，请重试"
        NeteaseError.Kind.WRONG_TRACK -> "返回的音源与所选歌曲不符"
        NeteaseError.Kind.FORBIDDEN -> "平台拒绝了本次播放请求$detail"
        NeteaseError.Kind.INCOMPLETE -> "歌单未取全，请刷新"
        NeteaseError.Kind.TRIAL -> "当前仅提供试听，未播放片段"
        NeteaseError.Kind.INSECURE_SOURCE -> "平台未提供安全音源"
        NeteaseError.Kind.STORAGE -> "会话存储失败，请检查设备存储"
        NeteaseError.Kind.HTTP, NeteaseError.Kind.API -> "网易云请求失败$detail"
        NeteaseError.Kind.PROTOCOL -> "无法识别网易云响应"
    }
}
