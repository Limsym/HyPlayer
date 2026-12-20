package io.github.limsym.hyplayer.playback

import io.github.limsym.hyplayer.data.Session
import kotlin.random.Random
import org.junit.Assert.*
import org.junit.Test

class QueueEditTest {
    private val scope = Session(40, null)

    private fun plan(n: Int, mode: PlayMode, random: Random = Random(7)): QueuePlan {
        val tracks = List(n) { QueueTrack("${1 + it / 3}", "相同录音 · 第 $it 个位置") }
        return QueuePlan.create(QueueSource(SourceKind.ATLAS, "筛选", "fixed"), tracks, 0, scope.owner, scope.generation)
            .plan.selectMode(mode, 0, random).plan
    }

    private fun QueuePlan.actual() = order.map(tracks::get)
    private fun roundTrip(change: QueueChange): QueueSelection {
        val saved = QueueCodec.encode(change.plan)
        val cursor = QueueCodec.cursor(change.plan, change.index, 9092, 200000)
        return QueueCodec.decode(saved, cursor, scope) { false }!!
    }

    @Test fun allModesKeepTheExactOccurrenceAndSurvivingOrderAcrossEdits() {
        val random = Random(9126)
        for (mode in PlayMode.entries) repeat(300) { iteration ->
            val n = if (iteration == 0) 5000 else random.nextInt(2, 60)
            val original = plan(n, mode, random)
            val before = original.actual()
            val at = random.nextInt(n)
            val index = random.nextInt(n)
            val moved = original.moveAfterCurrent(at, index)
            if (at == index || at + 1 == index) assertNull(moved) else {
                val after = before.toMutableList()
                val item = after.removeAt(index)
                val pos = after.indexOf(before[at])
                after.add(pos + 1, item)
                assertEquals(after, moved!!.plan.actual())
                assertEquals(before[at], moved.plan.track(moved.index))
                assertEquals(pos + 1, moved.moveTo)
                assertNotEquals(original.token, moved.plan.token)
                assertEquals(original.source, moved.plan.source)
                assertEquals(mode, moved.plan.mode)
                assertFalse(moved.stop)
                assertEquals(after, roundTrip(moved).plan.actual())
                val base = if (mode == PlayMode.SHUFFLE) original.tracks else after
                assertEquals(base, moved.plan.selectMode(PlayMode.ORDERED, moved.index).plan.actual())
            }
            val result = original.removeAt(at, index)!!
            val after = before.toMutableList().apply { removeAt(index) }
            val last = at == index && at == n - 1
            val expected = when {
                at != index -> before[at]
                last && mode == PlayMode.ORDERED -> after.last()
                last -> after.first()
                else -> before[at + 1]
            }
            assertEquals(after, result.plan.actual())
            assertEquals(expected, result.plan.track(result.index))
            assertEquals(last && mode == PlayMode.ORDERED, result.stop)
            assertEquals(original.source, result.plan.source)
            assertNotEquals(original.token, result.plan.token)
            val restored = roundTrip(result)
            assertEquals(after, restored.plan.actual())
            assertEquals(expected, restored.current)
            assertEquals(9092L, restored.positionMs)
            assertEquals(before, original.actual())
        }
    }

    @Test fun removingTheCurrentSongAndTheLastSongIsExplicit() {
        for (mode in PlayMode.entries) {
            val plan = plan(4, mode)
            for (at in plan.order.indices) {
                val change = plan.removeAt(at, at)!!
                assertEquals(3, change.plan.size)
                assertFalse(plan.track(at) in change.plan.actual())
                if (at < 3) assertEquals(plan.track(at + 1), change.plan.track(change.index))
                else if (mode == PlayMode.ORDERED) {
                    assertTrue(change.stop)
                    assertEquals(plan.track(2), change.plan.track(change.index))
                } else {
                    assertFalse(change.stop)
                    assertEquals(plan.track(0), change.plan.track(change.index))
                }
            }
        }
        val only = plan(1, PlayMode.ORDERED)
        assertNull(only.removeAt(0, 0))
        assertNull(only.moveAfterCurrent(0, 0))
        assertNull(only.removeAt(0, -1))
        assertNull(only.moveAfterCurrent(1, 0))
    }

    @Test fun cursorWrittenBeforeAnEditCannotAttachToAnotherOccurrence() {
        val original = plan(6, PlayMode.ORDERED)
        val at = QueueCodec.cursor(original, 2, 91000, 170000)
        for (edit in listOf(original.moveAfterCurrent(2, 0)!!, original.removeAt(2, 0)!!)) {
            val saved = QueueCodec.decode(QueueCodec.encode(edit.plan), at, scope) { false }!!
            assertEquals(0L, saved.positionMs)
            assertEquals(0, saved.index)
        }
    }
}
