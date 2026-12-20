package io.github.limsym.hyplayer.playback

import io.github.limsym.hyplayer.data.Account
import io.github.limsym.hyplayer.data.NeteaseError
import io.github.limsym.hyplayer.data.Session
import io.github.limsym.hyplayer.data.Song
import kotlin.random.Random
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class QueuePlanTest {
    private val user = Session(5, Account("User", "70"))
    private val source = QueueSource(SourceKind.ATLAS, "音乐地图", "version")
    private val rows = listOf(QueueTrack("2", "B", cover = "https://p1.music.126.net/cover"),
        QueueTrack("4", "D"), QueueTrack("5", "E"), QueueTrack("6", "F"))
    private val selection = QueuePlan.create(source, rows, 0, user.owner, user.generation)

    @Test fun queueSearchReturnsOriginalShuffledIndicesEvenWithDuplicates() {
        val duplicate = QueueTrack("17", "B", artist = "Test Artist", album = "夜航")
        val plan = QueuePlan.create(source, rows + duplicate + duplicate, 2, user.owner, user.generation)
            .plan.selectMode(PlayMode.SHUFFLE, 2, Random(18)).plan
        val before = plan.order.toList()
        assertEquals(listOf("17", "17"), plan.matchingIndices(" artist ").map { plan.track(it).id })
        assertEquals(2, plan.matchingIndices("夜").size)
        assertEquals(3, plan.matchingIndices("b").size)
        assertEquals(2, plan.matchingIndices("17").size)
        assertTrue(plan.matchingIndices("不存在").isEmpty())
        assertEquals((0..5).toList(), plan.matchingIndices(""))
        assertEquals(before, plan.order)
        val local = QueuePlan.create(QueueSource(SourceKind.LOCAL, "文件", "x"),
            listOf(QueueTrack("content://files/private-uri", "Dawn")), 0, user.owner, user.generation)
        assertTrue(local.plan.matchingIndices("private").isEmpty())
    }

    @Test fun shuffleRestoresTheSameSlotAndTheActualTimeline() {
        val shuffled = selection.plan.selectMode(PlayMode.SHUFFLE, 1, Random(9))
        assertEquals("4", shuffled.current.id)
        val encoded = QueueCodec.encode(shuffled.plan)
        val position = QueueCodec.cursor(shuffled.plan, shuffled.index, 20_000, 90_000)
        assertFalse(encoded.contains("https://"))
        val restored = QueueCodec.decode(encoded, position, user.copy(generation = 9)) { false }!!
        assertEquals(9, restored.plan.generation)
        assertEquals(20_000, restored.positionMs)
        assertEquals(listOf("2", "4", "5", "6"), restored.plan.tracks.map { it.id })
        assertEquals(shuffled.plan.order, restored.plan.order)
        val normal = restored.plan.selectMode(PlayMode.ORDERED, restored.index)
        assertEquals(1, normal.index)
        assertEquals("4", normal.current.id)
        assertEquals(listOf(0, 1, 2, 3), normal.plan.order)
        assertNull(QueueCodec.decode(encoded, position, Session(5, Account("User", "8"))) { true })
        assertNull(QueueCodec.decode(encoded, position, Session(5, null)) { true })
    }

    @Test fun ignoresTornCursorsAndRejectsCorruptOrCrossSourceQueues() {
        val doc = QueueCodec.encode(selection.plan)
        val cursor = QueueCodec.cursor(selection.plan, 1, 20_000, 90_000)
        val wrong = JSONObject(cursor).put("token", "old").toString()
        assertEquals(0, QueueCodec.decode(doc, wrong, user) { true }!!.positionMs)
        assertEquals(0, QueueCodec.decode(doc, "broken", user) { true }!!.index)
        assertThrows(IllegalArgumentException::class.java) { selection.plan.copy(order = listOf(0, 1, 1, 3)) }
        assertThrows(IllegalArgumentException::class.java) { selection.plan.copy(order = listOf(0, 1, 2, 5)) }
        assertThrows(IllegalArgumentException::class.java) { QueueTrack("https://audio.example/secret", "Bad") }
        assertThrows(IllegalArgumentException::class.java) {
            selection.plan.copy(tracks = rows.drop(1) + QueueTrack("content://documents/7", "Foreign"))
        }
    }

    @Test fun restoreBeforeAccountVerificationIsStrictlyLocal() {
        val online = QueueCodec.encode(selection.plan)
        assertNull(QueueCodec.decode(online, null, user, localOnly = true) { true })
        val guest = QueuePlan.create(source, rows, 0, "guest", 0).plan
        assertNull(QueueCodec.decode(QueueCodec.encode(guest), null, Session(0, null), localOnly = true) { true })
        val local = QueuePlan.create(QueueSource(SourceKind.LOCAL, "本地音乐", "sample"),
            listOf(QueueTrack("content://files/one", "First")), 0, user.owner, user.generation).plan
        val position = QueueCodec.cursor(local, 0, 33000, 180000)
        val restored = QueueCodec.decode(QueueCodec.encode(local), position, Session(0, null), localOnly = true) { true }!!
        assertTrue(restored.plan.local)
        assertEquals(33000L, restored.positionMs)
        assertThrows(SecurityException::class.java) {
            QueueCodec.decode(QueueCodec.encode(local), position, user, localOnly = true) { false }
        }
    }

    @Test fun documentsWithEqualNamesKeepSeparatePositionsAndNeedPersistedGrants() {
        val files = listOf(QueueTrack("content://docs/1", "A"), QueueTrack("content://docs/2", "A"))
        val selected = QueuePlan.create(QueueSource(SourceKind.LOCAL, "本地音乐", "open"), files, 1, "guest", 0)
        val encoded = QueueCodec.encode(selected.plan)
        val cursor = QueueCodec.cursor(selected.plan, 1, 12_340, 90_000)
        assertThrows(SecurityException::class.java) { QueueCodec.decode(encoded, cursor, user) { false } }
        val partial = QueueCodec.decode(encoded, cursor, user) { it.endsWith("1") }!!
        assertEquals(1, partial.unavailable)
        assertEquals("content://docs/1", partial.current.id)
        assertEquals(0, partial.positionMs)
        val loaded = QueueCodec.decode(encoded, cursor, user) { true }!!
        assertEquals("content://docs/2", loaded.current.id)
        assertEquals(12_340, loaded.positionMs)
    }

    @Test fun lostGrantsRetainSurvivingShuffleOrderAndPosition() {
        val files = List(6) { QueueTrack("content://test/$it", "File $it") }
        val start = QueuePlan.create(QueueSource(SourceKind.LOCAL, "本地音乐", "src"), files, 2, "guest", 0)
        val order = start.plan.copy(order = listOf(1, 5, 2, 4, 3, 0), mode = PlayMode.SHUFFLE)
        val saved = QueueSelection(order, 2, 17_000)
        val restored = saved.grantedOnly { !it.endsWith("1") && !it.endsWith("4") }
        assertEquals(listOf("5","2","3","0"), restored.plan.order.indices.map { restored.plan.track(it).id.takeLast(1) })
        assertEquals(1, restored.index)
        assertEquals(17_000, restored.positionMs)
        assertEquals(2, restored.unavailable)
        val unavailable = saved.grantedOnly { !it.endsWith("2") }
        assertEquals("content://test/4", unavailable.current.id)
        assertEquals(0, unavailable.positionMs)
        assertNotEquals(order.token, unavailable.plan.token)
    }

    @Test fun localHydrationNeverSubstitutesAnotherDocument() {
        val selected = listOf(QueueTrack("content://source/first","First"),QueueTrack("content://source/second","Second"))
        val plan = QueuePlan.create(QueueSource(SourceKind.LOCAL, "本地音乐", "src"), selected, 0, "guest", 0).plan
        val updated = plan.withLocalMetadata(mapOf(
            selected[0].id to QueueTrack("content://foreign/0","Foreign"),
            selected[1].id to selected[1].copy(title="Tagged second", durationMs=120_000)))
        assertEquals(selected[0], updated.tracks[0])
        assertEquals("Tagged second", updated.tracks[1].title)
        assertEquals(plan.token, updated.token)
        assertEquals(plan.order, updated.order)
        assertEquals(plan.tracks.map { it.id }, updated.tracks.map { it.id })
    }

    @Test fun nearEndResumeAndSeekNeverPassEnd() {
        assertEquals(0, restoredPosition(95_000, 100_000))
        assertEquals(94_000, restoredPosition(94_000, 100_000))
        assertEquals(0, restoredPosition(150_000, 100_000))
        assertEquals(7000, restoredPosition(7000, 0))
        assertEquals(9999, seekTarget(9_900, 10_000, 10_000))
        assertEquals(0, seekTarget(1_000, -10_000, 10_000))
        assertEquals(Long.MAX_VALUE, seekTarget(Long.MAX_VALUE, 1, 0))
    }

    @Test fun onlyNaturalTransitionsCanSkipTrialsAndTheyStopBeforeRevisitingItems() {
        val guard = SkipGuard(3)
        val trial = NeteaseError.Kind.TRIAL
        assertNull(guard.next(0, 4, PlayMode.ORDERED, trial))
        guard.reset(auto = true)
        assertNull(guard.next(0, 4, PlayMode.REPEAT_ONE, trial))
        for (error in NeteaseError.Kind.entries.filterNot { it == trial }) {
            assertNull(guard.next(0, 4, PlayMode.ORDERED, error))
        }
        assertEquals(2, guard.next(1, 3, PlayMode.REPEAT_ALL, trial))
        assertEquals(0, guard.next(2, 3, PlayMode.REPEAT_ALL, trial))
        assertNull(guard.next(0, 3, PlayMode.REPEAT_ALL, trial))
        guard.reset(auto = true)
        assertNull(guard.next(2, 3, PlayMode.ORDERED, trial))
        guard.reset(auto = true)
        repeat(3) { assertEquals(it + 1, guard.next(it, 9, PlayMode.REPEAT_ALL, trial)) }
        assertNull(guard.next(3, 9, PlayMode.REPEAT_ALL, trial))
    }

    @Test fun updatingDetailsCannotReorderOrExpandSelection() {
        val plan = selection.plan.withSongs(mapOf("2" to Song("2", "New", "Artist"), "99" to Song("99", "X", "")))
        assertEquals("New", plan.track(0).title)
        assertEquals(selection.plan.order, plan.order)
        assertEquals(selection.plan.token, plan.token)
        assertEquals(listOf("2", "4", "5", "6"), plan.tracks.map { it.id })
    }

    @Test fun randomizedQueueRoundTripsWithDuplicateEntriesAndLongLists() {
        val random = Random(75)
        for (length in listOf(1, 2, 16, 1000, 2240, 5000)) {
            val tracks = List(length) { QueueTrack("${1 + it / 2}", "Row $it") }
            var selected = QueuePlan.create(source, tracks, length / 2, user.owner, user.generation)
            repeat(12) {
                val start = random.nextInt(length)
                val before = selected.plan.track(start)
                selected = selected.plan.selectMode(PlayMode.entries.random(random), start, random)
                assertEquals(before, selected.current)
                assertEquals(length, selected.plan.order.toSet().size)
                val at = QueueCodec.cursor(selected.plan, selected.index, 12345, 120000)
                selected = QueueCodec.decode(QueueCodec.encode(selected.plan), at, user) { false }!!
                assertEquals(before, selected.current)
            }
        }
    }
}
