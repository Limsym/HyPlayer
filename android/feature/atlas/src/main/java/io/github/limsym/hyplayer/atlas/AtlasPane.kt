package io.github.limsym.hyplayer.atlas

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import androidx.webkit.JavaScriptReplyProxy
import androidx.webkit.WebMessageCompat
import androidx.webkit.WebViewAssetLoader
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import io.github.limsym.hyplayer.data.LibrarySnapshot
import io.github.limsym.hyplayer.data.validId
import java.io.ByteArrayInputStream
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

enum class Transfer { IMPORT, EXPORT, RESTORE }

class AtlasViewport(val token: String, internal val text: String)

class AtlasEvents(
    val choose: (AtlasSelection) -> Boolean,
    val retryTags: () -> Unit,
    val pending: (Boolean) -> Unit,
    val transfer: (Transfer) -> Unit,
    val back: () -> Unit,
    val viewChanged: (AtlasViewport) -> Unit,
    val unavailable: (String) -> Unit,
    val loaded: () -> Unit,
)

/**
 * The native player is the only playback authority. A single APK asset, the exact main frame and
 * a versioned message listener form the entire web interface. There is no generic JS interface.
 */
@SuppressLint("ViewConstructor") // Created programmatically by AndroidView, never inflated from XML.
class AtlasPane(context: Context, private val editor: Boolean, private val events: AtlasEvents) : FrameLayout(context) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val store = ClassificationStore.get(context)
    private val settings = context.getSharedPreferences("atlas-display", Context.MODE_PRIVATE)
    private val instance = UUID.randomUUID().toString()
    private val input = Channel<Pair<String, JavaScriptReplyProxy>>(160)
    private val pages = Channel<LibrarySnapshot>(Channel.CONFLATED)
    private val frames = AtlasFrames()
    private var view: WebView? = null
    private var peer: JavaScriptReplyProxy? = null
    private var snapshot: LibrarySnapshot? = null
    private var restored: AtlasViewport? = null
    private var dark = false
    private var playing: String? = null
    private var ready = false
    private var closed = false
    private var foreground = true
    private var dirty = false
    private var failed = false
    private var sentRevision = ""
    private var serial = 0L

    init {
        // Post to allow AndroidView to install its callbacks and initial snapshot first.
        post {
            if (!closed) try {
                start()
            } catch (_: Exception) { fail("系统 WebView 暂不可用") }
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun start() {
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)) {
            fail("系统 WebView 版本过低，请更新后重试")
            return
        }
        val loader = WebViewAssetLoader.Builder()
            .addPathHandler("/assets/", WebViewAssetLoader.AssetsPathHandler(context.applicationContext))
            .build()
        val web = WebView(context)
        view = web
        web.setBackgroundColor(if (dark) Color.rgb(15, 23, 26) else Color.rgb(247, 249, 249))
        // The Android 16 software GLES emulator can deliver a fully interactive but invisible WebView.
        // Keep hardware rendering on physical devices.
        if (Build.HARDWARE == "ranchu" || Build.HARDWARE == "goldfish") {
            web.setLayerType(LAYER_TYPE_SOFTWARE, null)
        }
        web.settings.apply {
            javaScriptEnabled = true
            allowFileAccess = false
            allowContentAccess = false
            domStorageEnabled = false
            blockNetworkLoads = true
            mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
            javaScriptCanOpenWindowsAutomatically = false
            setSupportMultipleWindows(false)
            mediaPlaybackRequiresUserGesture = true
            cacheMode = WebSettings.LOAD_NO_CACHE
        }
        web.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean = true
            override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse {
                if (request.isForMainFrame && request.method == "GET" && request.url.toString() == AtlasProtocol.URL) {
                    loader.shouldInterceptRequest(request.url)?.let { return it }
                }
                return WebResourceResponse("text/plain", "UTF-8", 403, "Local assets only", emptyMap(),
                    ByteArrayInputStream(ByteArray(0)))
            }
            override fun onReceivedError(view: WebView, request: WebResourceRequest, error: WebResourceError) {
                if (request.isForMainFrame) fail("无法加载本地音乐地图")
            }
            override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
                fail("地图进程已关闭，播放仍由播放器管理")
                return true
            }
        }
        if (WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER))
            WebViewCompat.addWebMessageListener(web, AtlasProtocol.NAME, setOf(AtlasProtocol.ORIGIN)) {
                source: WebView, message: WebMessageCompat, origin: Uri, mainFrame: Boolean, reply: JavaScriptReplyProxy ->
            if (closed || failed || source !== view || !AtlasProtocol.trusted(origin.toString(), mainFrame, source.url) ||
                message.type != WebMessageCompat.TYPE_STRING) return@addWebMessageListener
            val data = message.data ?: return@addWebMessageListener
            if (data.length > AtlasFrames.CHUNK * 6 + 256) return@addWebMessageListener
            if (!input.trySend(data to reply).isSuccess) fail("地图消息过多，请重新打开")
        }
        addView(web, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        scope.launch {
            for ((raw, reply) in input) {
                try {
                    val message = withContext(Dispatchers.Default) { frames.decode(raw) } ?: continue
                    handle(message, reply)
                } catch (error: CancellationException) { throw error }
                catch (_: Exception) { send(AtlasProtocol.message("error").put("message", "地图指令无效，请重试")) }
            }
        }
        scope.launch {
            delay(15_000)
            if (!ready) fail("地图加载超时，可切换到基础列表")
        }
        web.loadUrl(AtlasProtocol.URL)
        if (!foreground) {
            web.visibility = INVISIBLE
            web.onPause()
        }
    }

    /** Pause this WebView only. Other windows and a separate track editor may still be active. */
    fun foreground(active: Boolean) {
        if (closed || failed || foreground == active) return
        foreground = active
        val web = view ?: return
        if (!active) {
            web.clearFocus()
            web.visibility = INVISIBLE
            web.onPause()
            return
        }
        web.visibility = VISIBLE
        web.onResume()
        if (ready) {
            appearance()
            markCurrent()
            snapshot?.let { pages.trySend(it) }
        }
    }

    fun update(current: LibrarySnapshot, now: String?, isDark: Boolean, viewport: AtlasViewport?) {
        if (closed || failed) return
        if (snapshot !== current) {
            snapshot = current
            if (!ready || foreground) pages.trySend(current)
        }
        if (!ready && viewport?.token == current.token) restored = viewport
        if (dark != isDark) {
            dark = isDark
            if (ready && foreground) appearance()
        }
        val onlineId = now?.takeIf(::validId)
        if (playing != onlineId) {
            playing = onlineId
            if (ready && foreground) markCurrent()
        }
    }

    private suspend fun startSession(reply: JavaScriptReplyProxy) {
        if (peer != null || closed || failed) return
        peer = reply
        val initial = try { store.read() }
        catch (error: CancellationException) { throw error }
        catch (_: Exception) { fail("无法读取本机分类，原数据已保留"); return }
        appearance()
        publishDocument(initial)
        ready = true
        markCurrent()
        scope.launch {
            store.changes.collect { value ->
                if (value != null && value.revision != sentRevision && value.writer != instance) publishDocument(value)
            }
        }
        scope.launch {
            var sent: LibrarySnapshot? = null
            for (current in pages) {
                if (sent === current || (!foreground && sent != null)) continue
                try {
                    val update = withContext(Dispatchers.Default) { AtlasProtocol.snapshot(current, sent, editor) }
                    if (snapshot?.token != current.token || (!foreground && sent != null)) continue
                    if (update != null) send(update)
                    if (sent == null) {
                        restored?.takeIf { it.token == current.token }?.let {
                            send(AtlasProtocol.message("viewport").put("snapshotId", it.token).put("view", JSONObject(it.text)))
                        }
                        restored = null
                        events.loaded()
                    }
                    sent = current
                } catch (error: CancellationException) { throw error }
                catch (_: Exception) { fail("这份歌单暂时无法绘制，请使用基础列表"); return@launch }
            }
        }
    }

    private suspend fun publishDocument(state: AtlasRevision) {
        val message = withContext(Dispatchers.Default) { AtlasProtocol.document(state) }
        send(message)
        sentRevision = state.revision
    }

    private fun appearance() {
        sendShort(AtlasProtocol.message("appearance").put("theme", if (dark) "dark" else "light")
            .put("autoPlay", settings.getBoolean("autoPlay", false)))
    }

    private fun markCurrent() {
        sendShort(AtlasProtocol.message("playback").put("id", playing?.let { AtlasProtocol.PREFIX + it }.orEmpty()))
    }

    private suspend fun handle(message: JSONObject, reply: JavaScriptReplyProxy) {
        val type = AtlasProtocol.checkCommand(message)
        if (type == "ready") { startSession(reply); return }
        if (!ready || closed || failed) return
        if (!foreground && type in setOf("back", "play", "retryTags", "import", "export", "restoreBackup")) return
        when (type) {
            "pending" -> { dirty = message.get("value") as Boolean; events.pending(dirty) }
            "back" -> events.back()
            "preferences" -> settings.edit().putBoolean("autoPlay", message.get("autoPlay") as Boolean).apply()
            "retryTags" -> events.retryTags()
            "play" -> choose(message)
            "saveState" -> save(message)
            "viewport" -> {
                val token = message.requiredText("snapshotId")
                if (!editor && token == snapshot?.token) {
                    val text = message.getJSONObject("view").toString()
                    if (text.length <= 12_000) events.viewChanged(AtlasViewport(token, text))
                }
            }
            "import", "export", "restoreBackup" -> {
                if (dirty) { notice("请等待分类保存完成"); return }
                if (!editor) events.transfer(when (type) {
                    "import" -> Transfer.IMPORT
                    "export" -> Transfer.EXPORT
                    else -> Transfer.RESTORE
                })
            }
        }
    }

    private suspend fun choose(message: JSONObject) {
        val current = snapshot ?: return
        val request = message.requiredText("requestId")
        val choice = try { withContext(Dispatchers.Default) { AtlasProtocol.selection(message, current, editor) } }
        catch (e: CancellationException) { throw e }
        catch (_: Exception) { null }
        if (!foreground || choice == null || snapshot?.token != current.token || !events.choose(choice)) {
            sendShort(AtlasProtocol.message("error").put("requestId", request)
                .put("message", "歌单已更新或选曲无效，请重新选择"))
            return
        }
        sendShort(AtlasProtocol.message("accepted").put("requestId", request)
            .put("title", current.songOrPlaceholder(choice.ids[choice.index]).title.take(256)))
    }

    private suspend fun save(message: JSONObject) {
        val request = message.requiredText("requestId")
        val response = try {
            // Once the view has submitted an edit it survives navigation and a configuration change.
            withContext(Dispatchers.IO + NonCancellable) {
                val document = Classification.fromJson(message.getJSONObject("state"))
                when (val result = store.save(document, message.requiredText("baseRevision"), instance)) {
                    is CommitResult.Saved -> AtlasProtocol.document(result.state, "saved", request)
                    is CommitResult.Conflict -> AtlasProtocol.document(result.latest, "conflict", request)
                }
            }
        } catch (e: CancellationException) { throw e }
        catch (problem: Exception) {
            AtlasProtocol.message("saveError").put("requestId", request).put("message",
                if (problem is InvalidClassification) problem.message else "保存失败，请检查可用空间后重试")
        }
        if (!closed) send(response)
    }

    fun notice(message: String) = sendShort(AtlasProtocol.message("notice").put("message", message))
    fun back() { if (ready && !failed) sendShort(AtlasProtocol.message("back")) else events.back() }

    private fun sendShort(message: JSONObject) {
        if (closed || failed) return
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)) return
        try { peer?.postMessage(message.toString()) }
        catch (_: Exception) { fail("地图页面已断开，请重试") }
    }

    private suspend fun send(message: JSONObject) {
        if (closed || failed) return
        val transfer = (++serial).toString()
        val pieces = withContext(Dispatchers.Default) { AtlasFrames.encode(message, transfer) }
        if (closed || failed) return
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)) return
        try { for (piece in pieces) peer?.postMessage(piece) }
        catch (_: Exception) { fail("地图页面已断开，请重试") }
    }

    private fun fail(reason: String) {
        if (closed || failed) return
        failed = true
        events.unavailable(reason)
    }

    fun dispose() {
        if (closed) return
        closed = true
        input.close()
        pages.close()
        scope.cancel()
        peer = null
        view?.let { web ->
            removeView(web)
            runCatching { web.stopLoading() }
            web.destroy()
        }
        view = null
    }
}
