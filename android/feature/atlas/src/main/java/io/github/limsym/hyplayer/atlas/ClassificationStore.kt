package io.github.limsym.hyplayer.atlas

import android.content.Context
import android.util.AtomicFile
import java.io.File
import java.io.FileNotFoundException
import java.io.IOException
import java.util.UUID
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext

/** New revision for every durable state, even after an undo. WebView instances have independent origins. */
data class AtlasRevision(
    val value: Classification,
    val revision: String = UUID.randomUUID().toString(),
    val writer: String? = null,
    val notice: String? = null,
)

data class ImportPreview(
    val current: AtlasRevision, val incoming: Classification, val merged: ClassificationMerge, val restoring: Boolean,
)

sealed interface CommitResult {
    data class Saved(val state: AtlasRevision) : CommitResult
    data class Conflict(val latest: AtlasRevision) : CommitResult
}

internal interface ClassificationFiles {
    fun load(file: String): Classification?
    fun replace(file: String, value: Classification)
    fun preserveUnreadable()
    fun seed(): Classification
}

internal class DiskFiles(private val context: Context) : ClassificationFiles {
    private val directory = File(context.noBackupFilesDir, "music-atlas")
    private fun file(name: String) = AtomicFile(File(directory, name))
    override fun seed() = context.assets.open("music-atlas/classifications.json").use { Classification.read(it) }
    override fun load(file: String): Classification? {
        val source = file(file)
        return try {
            source.openRead().use { Classification.read(it) }
        } catch (missing: FileNotFoundException) {
            if (source.baseFile.exists()) throw missing
            null
        }
    }

    override fun replace(file: String, value: Classification) {
        val destination = file(file)
        val output = destination.startWrite()
        try {
            output.write(value.text.toByteArray())
            output.fd.sync()
            destination.finishWrite(output)
        } catch (error: Exception) {
            destination.failWrite(output)
            throw error
        }
        // AtomicFile.finishWrite has no success return value. Acknowledgement requires the intended data.
        if (!destination.readFully().contentEquals(value.text.toByteArray())) throw IOException("Atlas storage verification")
    }

    override fun preserveUnreadable() {
        val source = file(ClassificationStore.MAIN).baseFile
        if (source.exists()) source.copyTo(File(directory, "unreadable-${UUID.randomUUID()}.json"))
    }
}

/** All I/O is serialized, off the main thread. Only an absent installation is bootstrapped from assets. */
class ClassificationStore internal constructor(private val files: ClassificationFiles) {
    companion object {
        internal const val MAIN = "state-v4.json"
        private const val PREVIOUS = "previous-v4.json"
        private const val BEFORE_IMPORT = "before-import-v4.json"
        @Volatile private var instance: ClassificationStore? = null
        fun get(context: Context) = instance ?: synchronized(this) {
            instance ?: ClassificationStore(DiskFiles(context.applicationContext)).also { instance = it }
        }
    }

    private val latest = MutableStateFlow<AtlasRevision?>(null)
    val changes = latest.asStateFlow()
    private var unreadable = false

    suspend fun read() = withContext(Dispatchers.IO) { current() }

    @Synchronized private fun current(): AtlasRevision {
        latest.value?.let { return it }
        val primary = try {
            files.load(MAIN)
        } catch (_: Exception) {
            unreadable = true
            null
        }
        val backup = if (primary == null) {
            runCatching { files.load(PREVIOUS) }.getOrNull() ?: runCatching { files.load(BEFORE_IMPORT) }.getOrNull()
        } else null
        val loaded = primary ?: backup ?: files.seed()
        val warning = when {
            backup != null -> "原分类文件无法读取，已从本机备份恢复"
            unreadable -> "原分类文件无法读取，已载入初始配置。下次保存前会另存原文件。"
            else -> null
        }
        if (primary == null && !unreadable) files.replace(MAIN, loaded)
        return AtlasRevision(loaded, notice = warning).also { latest.value = it }
    }

    suspend fun save(value: Classification, revision: String, writer: String): CommitResult =
        withContext(Dispatchers.IO) { commit(value, revision, writer, false) }

    suspend fun preview(incoming: Classification): ImportPreview = withContext(Dispatchers.IO) {
        val existing = current()
        ImportPreview(existing, incoming, existing.value.merge(incoming), false)
    }

    suspend fun backupPreview(): ImportPreview = withContext(Dispatchers.IO) {
        val (existing, backup) = synchronized(this@ClassificationStore) {
            current() to (files.load(BEFORE_IMPORT) ?: files.load(PREVIOUS)
                ?: throw InvalidClassification("还没有可恢复的分类备份"))
        }
        ImportPreview(existing, backup, existing.value.merge(backup), true)
    }

    suspend fun apply(preview: ImportPreview, replace: Boolean): CommitResult = withContext(Dispatchers.IO) {
        val next = if (replace) preview.incoming else preview.merged.value
        commit(next, preview.current.revision, null, true)
    }

    @Synchronized private fun commit(value: Classification, revision: String, writer: String?, importing: Boolean): CommitResult {
        val before = current()
        if (before.revision != revision) return CommitResult.Conflict(before)
        if (unreadable) files.preserveUnreadable()
        files.replace(PREVIOUS, before.value)
        if (importing) files.replace(BEFORE_IMPORT, before.value)
        files.replace(MAIN, value)
        unreadable = false
        val saved = AtlasRevision(value, writer = writer)
        latest.value = saved
        return CommitResult.Saved(saved)
    }
}
