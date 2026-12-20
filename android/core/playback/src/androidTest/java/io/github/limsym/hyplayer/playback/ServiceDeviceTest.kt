package io.github.limsym.hyplayer.playback

import android.content.ComponentName
import android.os.SystemClock
import android.util.Log
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import androidx.test.platform.app.InstrumentationRegistry
import io.github.limsym.hyplayer.data.NeteaseProvider
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

/** A paused, generated timeline. No audio request, account, launch activity or real app data. */
@UnstableApi
class ServiceDeviceTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val app = instrumentation.targetContext.also { require(it.packageName.endsWith(".test")) }
    private fun main(action: () -> Unit) {
        var problem: Throwable? = null
        instrumentation.runOnMainSync { try { action() } catch (failure: Throwable) { problem = failure } }
        problem?.let { throw it }
    }

    private fun awaitState(condition: () -> Boolean) {
        val deadline = SystemClock.elapsedRealtime() + 20_000
        while (SystemClock.elapsedRealtime() < deadline) {
            var ready = false
            main { ready = condition() }
            if (ready) return
            SystemClock.sleep(40)
        }
        fail("Service state did not settle")
    }

    private fun connect(): MediaController {
        val session = SessionToken(app, ComponentName(app, PlaybackService::class.java))
        val builder = MediaController.Builder(app, session).setApplicationLooper(app.mainLooper)
        return builder.buildAsync().get(15, TimeUnit.SECONDS)
    }

    @Test fun largeFilteredTimelineSurvivesServiceAndControllerReconnection() {
        val journal = QueueJournal(app)
        val session = NeteaseProvider.get(app).session()
        val tracks = List(5000) { i -> QueueTrack((9_007_199_254_740_993L + i * 2).toString(), "歌 $i",
            "演奏者", "回归样本", durationMs = 240_000) }
        val selection = QueuePlan.create(QueueSource(SourceKind.ATLAS, "筛选", "fixed"), tracks, 4321,
            session.owner, session.generation, PlayMode.SHUFFLE)
        val plan = selection.plan
        val slot = 1732
        journal.save(plan, slot, 33_650, 240_000)
        val expected = plan.track(slot).mediaId
        var controller = connect()
        try {
            val started = SystemClock.elapsedRealtime()
            main { Playback.restore(session) }
            awaitState { controller.mediaItemCount == 5000 && controller.currentMediaItemIndex == slot }
            val elapsed = SystemClock.elapsedRealtime() - started
            Log.i("HyDeviceTest", "Media3Restore n=5000 serviceAndControllerMs=$elapsed")
            main {
                assertFalse(controller.playWhenReady)
                assertFalse(controller.isPlaying)
                assertEquals(Player.STATE_IDLE, controller.playbackState)
                assertFalse(controller.isCommandAvailable(Player.COMMAND_CHANGE_MEDIA_ITEMS))
                assertFalse(controller.isCommandAvailable(Player.COMMAND_SET_MEDIA_ITEM))
                assertEquals(expected, controller.currentMediaItem!!.mediaId)
                assertEquals(33_650L, controller.currentPosition)
                assertEquals(plan.order, Playback.state.value.plan!!.order)
                assertEquals(SourceKind.ATLAS, Playback.state.value.plan!!.source.kind)
                assertEquals(plan.track(4999).mediaId, controller.getMediaItemAt(4999).mediaId)
                Playback.go(0, "stale")
                Playback.clear("stale")
                assertEquals(slot, Playback.state.value.index)
                assertEquals(5000, Playback.state.value.plan!!.size)
                controller.seekToNextMediaItem()
            }
            awaitState { Playback.state.value.index == slot + 1 && controller.currentMediaItemIndex == slot + 1 }
            val current = plan.track(slot + 1)
            main {
                assertEquals(current.mediaId, controller.currentMediaItem?.mediaId)
                Playback.setMode(PlayMode.ORDERED)
            }
            awaitState { controller.mediaItemCount == 5000 && controller.currentMediaItemIndex == plan.order[slot+1] }
            main {
                assertEquals(current.mediaId, controller.currentMediaItem?.mediaId)
                assertFalse(controller.playWhenReady)
                assertEquals(PlayMode.ORDERED, Playback.state.value.plan!!.mode)
                controller.release()
            }
            controller = connect()
            main { Playback.restore(session) }
            awaitState { controller.mediaItemCount == 5000 && controller.currentMediaItem?.mediaId == current.mediaId }
            val playing = plan.order[slot + 1]
            val from = if (playing >= 2) 0 else 4999
            val destination = if (from < playing) playing - 1 else playing
            val original = Playback.state.value.plan!!
            main {
                assertFalse(controller.playWhenReady)
                assertFalse(Playback.moveNext(from, playing, "old"))
                assertFalse(Playback.remove(from, playing + 1, original.token))
                assertTrue(Playback.moveNext(from, playing, original.token))
                assertFalse(Playback.remove(from, playing, original.token))
            }
            awaitState { controller.currentMediaItemIndex == destination &&
                controller.getMediaItemAt(destination + 1).mediaId == original.track(from).mediaId }
            main {
                assertEquals(current.mediaId, controller.currentMediaItem?.mediaId)
                assertFalse(controller.playWhenReady)
                val edited = Playback.state.value.plan!!
                assertEquals(edited.track(destination + 1).mediaId, controller.getMediaItemAt(destination + 1).mediaId)
                assertTrue(Playback.remove(destination, destination, edited.token))
            }
            awaitState { controller.mediaItemCount == 4999 && controller.currentMediaItemIndex == destination &&
                controller.currentMediaItem?.mediaId == original.track(from).mediaId }
            main {
                assertFalse(controller.playWhenReady)
                assertEquals(0L, controller.currentPosition)
                val edited = Playback.state.value.plan!!
                for (i in 0 until controller.mediaItemCount) {
                    assertEquals(edited.track(i).mediaId, controller.getMediaItemAt(i).mediaId)
                }
                Log.i("HyDeviceTest", "Media3Edits stale=3 move=1 removeCurrent=1 verifiedAll=4999")
                Playback.clear()
            }
            awaitState { controller.mediaItemCount == 0 && Playback.state.value.current == null }
            val deadline = SystemClock.elapsedRealtime() + 5_000
            while (SystemClock.elapsedRealtime() < deadline && java.io.File(app.noBackupFilesDir, "last-queue-v1.json").exists())
                SystemClock.sleep(40)
            assertNull(journal.read(session))
        } finally {
            main { Playback.clear(); controller.release() }
            journal.clear()
        }
    }
}
