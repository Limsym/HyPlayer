package io.github.limsym.hyplayer.atlas

import android.content.ContextWrapper
import android.util.AtomicFile
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.util.UUID
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class ClassificationDeviceTest {
    private val app get() = InstrumentationRegistry.getInstrumentation().targetContext.also {
        require(it.packageName.endsWith(".test"))
    }

    @Test fun realSeedConcurrentCommitImportAndInterruptedWrite() = runBlocking {
        val sandbox = File(app.cacheDir, "classification-test-${UUID.randomUUID()}").apply { check(mkdirs()) }
        val context = object : ContextWrapper(app) {
            override fun getNoBackupFilesDir() = sandbox
        }
        val disk = DiskFiles(context)
        val store = ClassificationStore(disk)
        try {
            val seed = store.read()
            assertEquals(53, seed.value.songs)
            assertEquals(2, seed.value.clears)
            val changes = (1..6).map { i ->
                val data = seed.value.json()
                data.getJSONObject("overrides").put("ncm-song-$i", JSONObject().put("genre", JSONArray()))
                Classification.parse(data.toString())
            }
            val saved = changes.mapIndexed { i, data -> async { store.save(data, seed.revision, "test-$i") } }.awaitAll()
            val winner = saved.filterIsInstance<CommitResult.Saved>().single().state
            assertEquals(5, saved.filterIsInstance<CommitResult.Conflict>().size)
            assertEquals(54, winner.value.songs)
            assertEquals(3, winner.value.clears)
            assertEquals(winner.value.text, ClassificationStore(disk).read().value.text)
            val file = File(sandbox, "music-atlas/state-v4.json")
            val interrupted = AtomicFile(file)
            interrupted.startWrite().use { it.write("{".toByteArray()) } // Simulate termination before finishWrite.
            assertEquals(winner.value.text, ClassificationStore(disk).read().value.text)
            val cleared = winner.value.json().put("overrides", JSONObject())
            val preview = store.preview(Classification.parse(cleared.toString()))
            assertEquals(0, (store.apply(preview, true) as CommitResult.Saved).state.value.songs)
            assertEquals(0, ClassificationStore(disk).read().value.songs)
            assertEquals(winner.value.text, store.backupPreview().incoming.text)
            assertTrue(store.apply(preview, true) is CommitResult.Conflict)
            file.writeText("{broken")
            val recovered = ClassificationStore(disk)
            val prior = recovered.read()
            assertEquals(winner.value.text, prior.value.text)
            assertNotNull(prior.notice)
            assertEquals("{broken", file.readText())
            assertTrue(recovered.save(prior.value, prior.revision, "recovered") is CommitResult.Saved)
            val preserved = file.parentFile!!.listFiles()!!.single { it.name.startsWith("unreadable-") }
            assertEquals("{broken", preserved.readText())
            assertEquals(prior.value.text, ClassificationStore(disk).read().value.text)
        } finally {
            sandbox.deleteRecursively()
        }
    }
}
