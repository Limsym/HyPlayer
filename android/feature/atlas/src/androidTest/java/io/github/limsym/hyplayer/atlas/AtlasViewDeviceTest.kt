package io.github.limsym.hyplayer.atlas

import android.app.Activity
import android.content.Intent
import android.os.SystemClock
import android.util.Log
import android.webkit.WebView
import androidx.test.platform.app.InstrumentationRegistry
import io.github.limsym.hyplayer.data.LibrarySnapshot
import io.github.limsym.hyplayer.data.Playlist
import io.github.limsym.hyplayer.data.Song
import io.github.limsym.hyplayer.data.SongTags
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import org.junit.Assert.*
import org.junit.Test

class AtlasFixtureActivity : Activity()

/** Exercise the installed WebView, not a host-side DOM mock. JS inspection is limited to this test APK. */
class AtlasViewDeviceTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val app = instrumentation.targetContext.also { require(it.packageName.endsWith(".test")) }
    private val failure = AtomicReference<String>()
    private val choice = ArrayBlockingQueue<AtlasSelection>(4)
    private val viewport = AtomicReference<AtlasViewport>()
    private lateinit var pane: AtlasPane
    private lateinit var activity: Activity

    private fun main(action: () -> Unit) {
        var error: Throwable? = null
        instrumentation.runOnMainSync { try { action() } catch (t: Throwable) { error = t } }
        error?.let { throw it }
        failure.get()?.let { fail(it) }
    }

    private fun attach(snapshot: LibrarySnapshot, view: AtlasViewport? = null) {
        main {
            if (::pane.isInitialized) pane.dispose()
            pane = AtlasPane(activity, false, AtlasEvents(
                choose = choice::offer, retryTags = {}, pending = {}, transfer = {}, back = {},
                viewChanged = viewport::set, unavailable = failure::set, loaded = {},
            ))
            activity.setContentView(pane)
            pane.update(snapshot, snapshot.ids.first(), false, view)
        }
    }

    private fun js(code: String): String {
        val answer = ArrayBlockingQueue<String>(1)
        main {
            val web = pane.getChildAt(0) as? WebView
            if (web == null) answer.offer("null")
            else web.evaluateJavascript(code) { answer.offer(it ?: "null") }
        }
        return checkNotNull(answer.poll(10, TimeUnit.SECONDS))
    }

    private fun visible(test: String) {
        val deadline = SystemClock.elapsedRealtime() + 15_000
        while (js(test) != "true") {
            check(SystemClock.elapsedRealtime() < deadline) { "Render timeout. " + js("document.body.innerText.slice(0,150)") }
            SystemClock.sleep(12)
        }
        val drawn = ArrayBlockingQueue<Boolean>(1)
        main {
            (pane.getChildAt(0) as WebView).postVisualStateCallback(1L, object : WebView.VisualStateCallback() {
                override fun onComplete(requestId: Long) { drawn.offer(true) }
            })
        }
        assertTrue(drawn.poll(5, TimeUnit.SECONDS) == true)
    }

    @Test fun measuredRenderingExactBridgeAndViewRecreation() {
        activity = instrumentation.startActivitySync(Intent(app, AtlasFixtureActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        try {
            val now = System.currentTimeMillis()
            for (n in listOf(1000, 5000)) {
                val ids = List(n) { (9_007_199_254_740_993L + it).toString() }
                val songs = ids.associateWith { Song(it, "合成曲目 $it", "合成演唱者", "春日") }
                val tags = ids.mapIndexed { i, id -> id to SongTags(
                    listOf(if (i % 2 == 0) "摇滚-后摇" else "流行"), listOf(if (i % 3 == 0) "活力" else "平静"), now)
                }.toMap()
                val initial = LibrarySnapshot(Playlist("214", "音乐地图", n, null), ids, songs, tags, token = "first$n", cached = true)
                val start = SystemClock.elapsedRealtime()
                attach(initial)
                visible("document.getElementById('playlistName')?.textContent==='音乐地图' && document.querySelectorAll('.song').length===80")
                Log.i("HyDeviceTest", "WebViewAttach n=$n firstDrawMs=${SystemClock.elapsedRealtime()-start}")
                assertEquals("false", js("document.getElementById('autoPlay').checked"))
                assertEquals("true", js("!!document.querySelector('.song[aria-current=true]')"))
                val full = mutableListOf<Long>()
                val filter = mutableListOf<Long>()
                var last = initial
                repeat(20) { sample ->
                    last = initial.copy(playlist = initial.playlist.copy(id = (1000+sample).toString(), name = "曲单$sample"), token = "t$sample")
                    val begin = SystemClock.elapsedRealtime()
                    main { pane.update(last, ids.first(), false, null) }
                    visible("document.getElementById('playlistName')?.textContent==='曲单$sample' && document.querySelectorAll('.song').length===80")
                    full += SystemClock.elapsedRealtime() - begin
                    val before = SystemClock.elapsedRealtime()
                    js("document.querySelector('[data-filter=\"nc:摇滚\"]').click()")
                    visible("document.getElementById('detailMeta').textContent.startsWith('${n/2} ')")
                    filter += SystemClock.elapsedRealtime() - before
                }
                Log.i("HyDeviceTest", "WebViewWarm n=$n samples=20 fullP95Ms=${full.sorted()[18]} filterP95Ms=${filter.sorted()[18]}")
                assertTrue(choice.isEmpty())
                js("document.getElementById('randomBtn').click()")
                val subset = checkNotNull(choice.poll(5, TimeUnit.SECONDS))
                assertEquals(ids.filterIndexed { i, _ -> i%2 == 0 }, subset.ids)
                assertEquals(0, subset.index)
                assertEquals(last.token, subset.token)
                val view = checkNotNull(viewport.get())
                assertEquals(last.token, view.token)
                assertTrue(view.text.contains("nc:摇滚"))
                attach(last, view)
                visible("document.getElementById('playlistName')?.textContent==='曲单19' && document.getElementById('detailMeta').textContent.startsWith('${n/2} ')")
                js("document.getElementById('clearFilters').click();document.getElementById('randomBtn').click()")
                val all = checkNotNull(choice.poll(5, TimeUnit.SECONDS))
                assertEquals(ids, all.ids)
                assertEquals(last.token, all.token)
                // While covered by Now Playing, coalesce metadata changes. Resume the newest
                // snapshot and marker without reloading the page or emitting a play request.
                main {
                    pane.foreground(false)
                    repeat(30) { step ->
                        val next = last.copy(playlist = last.playlist.copy(name = "更新$step"), token = "paused$step")
                        pane.update(next, ids[1], true, null)
                    }
                }
                SystemClock.sleep(150)
                assertEquals("true", js("document.getElementById('playlistName').textContent==='曲单19'"))
                main { pane.foreground(true) }
                visible("document.getElementById('playlistName')?.textContent==='更新29' && " +
                    "document.querySelector('.song[aria-current=true]')?.dataset.track==='ncm-song-${ids[1]}'")
                assertTrue(choice.isEmpty())
            }
        } finally {
            instrumentation.runOnMainSync {
                if (::pane.isInitialized) pane.dispose()
                activity.finish()
            }
        }
    }
}
