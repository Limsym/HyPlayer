package io.github.limsym.hyplayer.playback

import android.content.Context
import android.content.ContextWrapper
import android.os.SystemClock
import android.util.Log
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.ByteArrayDataSource
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DataSpec
import androidx.media3.datasource.HttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.test.platform.app.InstrumentationRegistry
import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.NeteaseProvider
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import org.junit.Assert.*
import org.junit.Test

/** Real ExoPlayer and our production queue/retry policy, with generated PCM and no network. */
@UnstableApi
class EngineDeviceTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val app = instrumentation.targetContext.also { require(it.packageName.endsWith(".test")) }
    private val fixture = object : ContextWrapper(app) {
        override fun getApplicationContext(): Context = this
        override fun getNoBackupFilesDir() = File(cacheDir, "engine-queue").apply { mkdirs() }
    }

    private fun main(action: () -> Unit) {
        var error: Throwable? = null
        instrumentation.runOnMainSync { try { action() } catch (failure: Throwable) { error = failure } }
        error?.let { throw it }
    }

    private fun pcm(seconds: Double): ByteArray {
        val rate = 44_100
        val bytes = (seconds * rate).toInt() * 2
        return ByteBuffer.allocate(44 + bytes).order(ByteOrder.LITTLE_ENDIAN)
            .put("RIFF".toByteArray()).putInt(bytes + 36).put("WAVEfmt ".toByteArray())
            .putInt(16).putShort(1).putShort(1).putInt(rate).putInt(rate * 2).putShort(2).putShort(16)
            .put("data".toByteArray()).putInt(bytes).array()
    }

    private inner class Rig {
        private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        private val provider = NeteaseProvider.get(app)
        private val session = provider.session()
        val opened = ConcurrentHashMap<String, Int>()
        private val short = pcm(.70)
        private val long = pcm(15.0)
        private val data = DataSource.Factory {
            ByteArrayDataSource { uri ->
                val id = checkNotNull(uri.lastPathSegment)
                val count = opened.merge(id, 1, Int::plus)!!
                when {
                    id in listOf("2", "3", "4", "5", "6") -> throw NeteaseError(NeteaseError.Kind.TRIAL)
                    id == "7" -> throw NeteaseError(NeteaseError.Kind.FORBIDDEN, 403)
                    id == "8" -> throw NeteaseError(NeteaseError.Kind.NOT_AVAILABLE, 404)
                    id == "9" || (id == "10" && count == 1) ->
                        throw HttpDataSource.InvalidResponseCodeException(410, "Gone", null, emptyMap(), DataSpec(uri), byteArrayOf())
                    id == "11" && count == 1 -> throw NeteaseError(NeteaseError.Kind.NETWORK)
                    id == "1" -> short
                    else -> long
                }
            }
        }
        private val recovery = StreamRetry()
        private val factory = DefaultMediaSourceFactory(data).setLoadErrorHandlingPolicy(
            StreamLoadPolicy(recovery) { key -> scope.launch { engine.retrying(key) } })
        val player = ExoPlayer.Builder(app).setMediaSourceFactory(factory).build()
        private val engine: QueueEngine = QueueEngine(fixture, player, provider, scope, recovery)
        val state get() = Playback.state.value

        init { Playback.connect(engine) }

        fun start(vararg ids: Int) {
            val tracks = ids.map { QueueTrack(it.toString(), "测试 $it") }
            val selected = QueuePlan.create(QueueSource(SourceKind.ATLAS, "测试", "queue"), tracks, 0,
                session.owner, session.generation)
            assertTrue(Playback.choose(selected))
        }

        fun close() {
            engine.clear()
            engine.close()
            scope.cancel()
            player.release()
        }
    }

    private fun runFixture(test: Rig.() -> Unit) {
        lateinit var rig: Rig
        main { rig = Rig() }
        try { rig.test() } finally { main { rig.close() } }
    }

    private fun Rig.waitFor(label: String, predicate: () -> Boolean) {
        val until = SystemClock.elapsedRealtime() + 12000
        var result = ""
        while (SystemClock.elapsedRealtime() < until) {
            var done = false
            main {
                done = predicate()
                result = "index=${state.index} state=${player.playbackState} ready=${player.playWhenReady} " +
                    "issue=${state.problem} loads=$opened"
            }
            if (done) {
                Log.i("HyDeviceTest", "Engine $label $result")
                return
            }
            SystemClock.sleep(25)
        }
        fail("Timeout $label $result")
    }

    @Test fun naturalTransitionSkipsOnlyConfirmedTrialsAndStopsAtLimit() = runFixture {
        main { start(1, 2, 3, 12) }
        waitFor("twoTrials") { state.index == 3 && player.isPlaying }
        main {
            assertEquals("12", state.current?.id)
            assertEquals(1, opened["2"])
            assertEquals(1, opened["3"])
            start(1, 2, 3, 4, 5, 6, 12)
        }
        waitFor("trialLimit") { state.index == 5 && player.playerError != null && state.problem == NeteaseError.Kind.TRIAL }
        main {
            assertFalse(player.isPlaying)
            assertEquals("6", state.current?.id)
            assertEquals(1, opened["6"])
        }
    }

    @Test fun manualTrialForbiddenAndUnavailableDoNotAdvance() = runFixture {
        main { start(2, 12) }
        waitFor("manualTrial") { state.index == 0 && state.problem == NeteaseError.Kind.TRIAL }
        main { start(1, 7, 12) }
        waitFor("denied") { state.index == 1 && state.problem == NeteaseError.Kind.FORBIDDEN }
        main { start(1, 8, 12) }
        waitFor("missing") { state.index == 1 && state.problem == NeteaseError.Kind.NOT_AVAILABLE }
        main {
            assertEquals(404, state.code)
            assertFalse(player.isPlaying)
            assertNull(opened["12"])
        }
    }

    @Test fun expiryIsRefreshedOnceAndPauseWinsDuringRetry() = runFixture {
        main { start(10) }
        waitFor("refreshSucceeded") { player.isPlaying && state.current?.id == "10" }
        main { assertEquals(2, opened["10"]); start(9) }
        waitFor("refreshBounded") { opened["9"] == 2 && player.playerError != null }
        main {
            assertEquals(2, opened["9"])
            assertEquals(NeteaseError.Kind.EXPIRED, state.problem)
            assertEquals(410, state.code)
            assertNull(state.notice)
            start(11)
        }
        waitFor("networkRetry") { state.retrying && player.playWhenReady }
        main { player.pause() }
        waitFor("pausePreserved") { opened["11"] == 2 && player.playbackState == Player.STATE_READY }
        main {
            assertFalse(player.playWhenReady)
            assertFalse(player.isPlaying)
            assertEquals(0L, player.currentPosition)
        }
    }

    @Test fun editsKeepLivePositionAndRespectPauseAndOrderedEnd() = runFixture {
        main { start(12, 13, 14, 15) }
        waitFor("started") { player.isPlaying && player.currentPosition > 500 }
        main {
            val before = player.currentPosition
            assertTrue(Playback.moveNext(3, 0, state.plan!!.token))
            assertEquals("15", state.plan!!.track(1).id)
            assertTrue(Playback.remove(2, 0, state.plan!!.token))
            assertTrue(player.isPlaying)
            assertTrue(player.currentPosition >= before)
            assertEquals(1, opened["12"])
            assertTrue(Playback.remove(0, 0, state.plan!!.token))
        }
        waitFor("playingSuccessor") { player.isPlaying && state.current?.id == "15" }
        main {
            player.pause()
            player.seekToNextMediaItem()
            assertEquals("ncm-song-14", player.currentMediaItem?.mediaId)
            assertEquals("14", state.current?.id)
            assertFalse(Playback.remove(1, 0, state.plan!!.token))
            assertTrue(Playback.remove(1, 1, state.plan!!.token))
            assertFalse(player.playWhenReady)
            assertEquals("15", state.current?.id)
            assertEquals(0L, player.currentPosition)
        }
    }
}
