package io.github.limsym.hyplayer.playback

import android.content.Context
import android.util.AtomicFile
import io.github.limsym.hyplayer.data.Session
import java.io.File
import org.json.JSONArray
import org.json.JSONObject

/** The small cursor is journaled separately. An interrupted write cannot mix two different queues. */
internal object QueueCodec {
    fun encode(plan: QueuePlan): String {
        val entries = JSONArray()
        plan.tracks.forEach { track ->
            // A playback URL, account token and search text are never needed to restore a queue.
            entries.put(JSONArray().put(track.id).put(track.title).put(track.artist).put(track.album).put(track.durationMs))
        }
        return JSONObject().put("schema", 1).put("owner", plan.owner).put("token", plan.token)
            .put("source", plan.source.kind.name).put("label", plan.source.label)
            .put("mode", plan.mode.name).put("items", entries).put("order", JSONArray(plan.order)).toString()
    }

    fun cursor(plan: QueuePlan, index: Int, position: Long, duration: Long): String =
        JSONObject().put("token", plan.token).put("index", index).put("slot", plan.order[index])
            .put("position", position.coerceAtLeast(0)).put("duration", duration.coerceAtLeast(0)).toString()

    fun decode(document: String, cursor: String?, session: Session, localOnly: Boolean = false,
               allowed: (String) -> Boolean): QueueSelection? {
        require(document.length <= 16_000_000)
        val root = JSONObject(document)
        require(root.getInt("schema") == 1)
        val token = root.getString("token")
        require(token.length in 1..100)
        val kind = SourceKind.valueOf(root.getString("source"))
        if (localOnly && kind != SourceKind.LOCAL) return null
        val owner = root.getString("owner")
        if (kind != SourceKind.LOCAL && (owner != session.owner ||
                session.account?.let { it.uid == null } == true)) return null
        val items = root.getJSONArray("items")
        require(items.length() in 1..30_000)
        val tracks = List(items.length()) { i ->
            val row = items.getJSONArray(i)
            val item = QueueTrack(row.getString(0), row.getString(1), row.getString(2), row.getString(3),
                durationMs = row.getLong(4))
            item
        }
        val order = root.getJSONArray("order")
        require(order.length() == tracks.size)
        val plan = QueuePlan(QueueSource(kind, root.getString("label"), "resume-$token"),
            tracks, List(order.length()) { order.getInt(it) }, PlayMode.valueOf(root.getString("mode")),
            owner, session.generation, token)
        fun restore(index: Int = 0, ms: Long = 0) = QueueSelection(plan, index, ms).grantedOnly(allowed)
        val at = cursor?.let { runCatching { JSONObject(it) }.getOrNull() }
        if (at == null || at.optString("token") != token) return restore()
        val index = at.optInt("index", -1)
        if (index !in plan.order.indices || at.optInt("slot", -1) != plan.order[index]) return restore()
        val duration = at.optLong("duration").takeIf { it > 0 } ?: plan.track(index).durationMs
        return restore(index, restoredPosition(at.optLong("position"), duration))
    }
}

internal class QueueJournal(context: Context) {
    private val app = context.applicationContext
    private val queue = AtomicFile(File(app.noBackupFilesDir, "last-queue-v1.json"))
    private val cursor = AtomicFile(File(app.noBackupFilesDir, "last-position-v1.json"))
    private var recorded: QueuePlan? = null

    @Synchronized fun save(plan: QueuePlan, index: Int, position: Long, duration: Long) {
        if (plan !== recorded) {
            val document = QueueCodec.encode(plan)
            require(document.length <= 16_000_000)
            write(queue, document)
            recorded = plan
        }
        write(cursor, QueueCodec.cursor(plan, index, position, duration))
    }

    @Synchronized fun read(session: Session, localOnly: Boolean = false): QueueSelection? {
        if (!queue.baseFile.exists()) return null
        require(queue.baseFile.length() <= 48_000_000)
        val document = queue.readFully().decodeToString()
        val position = if (cursor.baseFile.exists() && cursor.baseFile.length() < 1024) cursor.readFully().decodeToString() else null
        val granted = app.contentResolver.persistedUriPermissions.filter { it.isReadPermission }.map { it.uri.toString() }.toSet()
        return QueueCodec.decode(document, position, session, localOnly, granted::contains)
    }

    @Synchronized fun clearOnline() {
        if (!queue.baseFile.exists()) return
        // Inspect the recorded source before deleting. A local queue is independent of the cloud account.
        val local = runCatching {
            require(queue.baseFile.length() <= 48_000_000)
            JSONObject(queue.readFully().decodeToString()).getString("source") == SourceKind.LOCAL.name
        }.getOrDefault(false)
        if (!local) clear()
    }

    @Synchronized fun clear() {
        recorded = null
        queue.delete()
        cursor.delete()
    }

    private fun write(target: AtomicFile, value: String) {
        val output = target.startWrite()
        try {
            output.write(value.toByteArray())
            target.finishWrite(output)
        } catch (error: Exception) {
            target.failWrite(output)
            throw error
        }
    }
}
