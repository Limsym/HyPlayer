package io.github.limsym.hyplayer.atlas

import java.io.ByteArrayInputStream
import java.io.IOException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class ClassificationTest {
    private fun seed() = requireNotNull(javaClass.getResourceAsStream("/music-atlas/classifications.json"))
        .use { Classification.read(it) }
    private val id = "ncm-song-863849628"
    private val newId = "ncm-song-9007199254740993"
    private fun changed(seed: Classification): Classification {
        val root = seed.json()
        val manual = root.getJSONObject("overrides")
        manual.getJSONObject(id).put("mood", JSONArray().put("mood:浪漫"))
        manual.put(newId, JSONObject().put("genre", JSONArray()))
        return Classification.fromJson(root)
    }

    @Test fun seedRoundTripKeepsEveryManualRowAndClear() {
        val initial = seed()
        assertEquals(53, initial.songs)
        assertEquals(2, initial.clears)
        assertEquals(238, initial.labels)
        val data = Classification.parse("\uFEFF" + initial.text, importing = true)
        assertEquals(initial.text, data.text)
        assertTrue(data.json().getJSONArray("home").toString().contains("m-epic"))
        assertEquals(0, data.json().getJSONObject("overrides").getJSONObject(id).getJSONArray("source").length())
    }

    @Test fun schemaThreeImportsOnlyPortableFields() {
        val state = seed().json().put("schema", 3).put("tracks", JSONArray().put(JSONObject().put("url", "redacted")))
            .put("cookies", "redacted").put("preferences", JSONObject().put("other", "redacted"))
        state.getJSONArray("categories").getJSONObject(0).put("unknown", "redacted")
        val converted = Classification.parse(state.toString(), importing = true)
        assertFalse(converted.text.contains("redacted"))
        assertEquals(4, converted.json().getInt("schema"))
        assertEquals(53, converted.songs)
        assertEquals(2, converted.clears)
        assertThrows(InvalidClassification::class.java) { Classification.fromJson(state) }
    }

    @Test fun localClearsWinAndOnlyMissingFieldsMerge() {
        val base = seed()
        val incoming = changed(base)
        val merge = base.merge(incoming)
        assertEquals(1, merge.added)
        assertEquals(1, merge.conflicts)
        assertEquals(54, merge.value.songs)
        assertEquals(3, merge.value.clears)
        assertEquals(0, merge.value.json().getJSONObject("overrides").getJSONObject(id).getJSONArray("mood").length())
        assertEquals(0, merge.value.merge(incoming).added)
        assertTrue(merge.value.text.contains(newId))
    }

    @Test fun malformedCrossDimensionAndOverlongInputsFailClosed() {
        val origin = seed()
        fun invalid(change: (JSONObject) -> Unit) {
            val doc = origin.json()
            change(doc)
            assertThrows(InvalidClassification::class.java) { Classification.fromJson(doc, importing = true) }
        }
        invalid { it.put("schema", "4") }
        invalid { it.put("schema", 7) }
        invalid { it.getJSONObject("overrides").put("ncm-song-01", JSONObject()) }
        invalid { it.getJSONObject("overrides").put("ncm-song-ncm-song-1", JSONObject()) }
        invalid { it.getJSONObject("overrides").getJSONObject(id).put("genre", JSONArray().put("mood:浪漫")) }
        invalid { it.getJSONObject("overrides").getJSONObject(id).put("mood", JSONArray().put("missing")) }
        invalid { it.getJSONObject("overrides").getJSONObject(id).put("invalid", JSONArray()) }
        invalid { it.getJSONArray("categories").getJSONObject(0).put("id", "__proto__") }
        invalid { it.getJSONArray("categories").getJSONObject(0).apply { put("parent", getString("id")) } }
        invalid { it.getJSONArray("categories").getJSONObject(0).put("color", "url(https://invalid.invalid)") }
        invalid { it.getJSONArray("categories").getJSONObject(0).put("name", "a\nb") }
        invalid { it.getJSONArray("categories").put(it.getJSONArray("categories")[0]) }
        assertThrows(InvalidClassification::class.java) { Classification.parse(origin.text + " trailing") }
        assertThrows(InvalidClassification::class.java) { Classification.read(ByteArrayInputStream(ByteArray(MAX_DOCUMENT_BYTES+1))) }
    }

    private class MemoryFiles(private val initial: Classification) : ClassificationFiles {
        val data = mutableMapOf<String, Classification>()
        var fail = false
        var corrupt = false
        var preserved = false
        override fun seed() = initial
        override fun load(file: String): Classification? {
            if (corrupt && file == ClassificationStore.MAIN) throw IOException("bad file")
            return data[file]
        }
        override fun replace(file: String, value: Classification) {
            if (file == ClassificationStore.MAIN) {
                if (fail) throw IOException("full")
                corrupt = false
            }
            data[file] = value
        }
        override fun preserveUnreadable() { preserved = true }
    }

    @Test fun twoWindowsOnlyOneRevisionCanBeCommitted() = runBlocking {
        val files = MemoryFiles(seed())
        val store = ClassificationStore(files)
        val start = store.read()
        val results = listOf("map", "editor").map { writer ->
            async { store.save(changed(start.value), start.revision, writer) }
        }.awaitAll()
        assertEquals(1, results.filterIsInstance<CommitResult.Saved>().size)
        assertEquals(1, results.filterIsInstance<CommitResult.Conflict>().size)
        val saved = results.filterIsInstance<CommitResult.Saved>().single().state
        assertEquals(saved, results.filterIsInstance<CommitResult.Conflict>().single().latest)
        assertEquals(saved, store.changes.value)
        assertEquals(54, ClassificationStore(files).read().value.songs)
    }

    @Test fun storageFailureDoesNotAdvanceRevisionOrLoseState() = runBlocking {
        val files = MemoryFiles(seed())
        val store = ClassificationStore(files)
        val start = store.read()
        files.fail = true
        try { store.save(changed(start.value), start.revision, "map"); fail("expected failure") } catch (_: IOException) {}
        assertEquals(start, store.changes.value)
        assertEquals(53, ClassificationStore(files).read().value.songs)
        files.fail = false
        assertTrue(store.save(changed(start.value), start.revision, "map") is CommitResult.Saved)
    }

    @Test fun previewRechecksRevisionAndCanUndoReplacement() = runBlocking {
        val files = MemoryFiles(seed())
        val store = ClassificationStore(files)
        val start = store.read()
        val preview = store.preview(changed(start.value))
        assertEquals(53, store.read().value.songs)
        assertTrue(store.apply(preview, replace = true) is CommitResult.Saved)
        assertTrue(store.apply(preview, replace = false) is CommitResult.Conflict)
        val before = store.backupPreview()
        assertEquals(53, before.incoming.songs)
        assertTrue(store.apply(before, replace = true) is CommitResult.Saved)
        assertEquals(start.value.text, store.read().value.text)
    }

    @Test fun anExistingEmptyDocumentIsNotRepopulated() = runBlocking {
        val files = MemoryFiles(seed())
        files.data[ClassificationStore.MAIN] = Classification.fromJson(seed().json().put("overrides", JSONObject()))
        val store = ClassificationStore(files)
        assertEquals(0, store.read().value.songs)
        val start = store.read()
        store.save(changed(seed()), start.revision, "editor")
        files.corrupt = true
        val recovered = ClassificationStore(files)
        val restored = recovered.read()
        assertEquals(0, restored.value.songs)
        assertNotNull(restored.notice)
        recovered.save(seed(), restored.revision, "editor")
        assertTrue(files.preserved)
    }
}
