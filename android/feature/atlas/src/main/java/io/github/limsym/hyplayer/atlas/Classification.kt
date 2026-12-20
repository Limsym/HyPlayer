package io.github.limsym.hyplayer.atlas

import io.github.limsym.hyplayer.data.validId
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.nio.ByteBuffer
import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener

const val MAX_DOCUMENT_BYTES = 4 * 1024 * 1024
private val dimensions = listOf("genre", "mood", "source")
private val colorCode = Regex("#[a-fA-F0-9]{6}")
private val prefixes = listOf("nc:", "mood:", "custom-", "g-", "m-", "s-")

class InvalidClassification(message: String = "分类文件格式不正确，原有分类未变更") : IllegalArgumentException(message)

internal fun JSONObject.requiredText(key: String): String = opt(key) as? String ?: throw InvalidClassification()
internal fun JSONObject.namesList(): List<String> = keys().asSequence().toList()
internal fun parseObject(text: String): JSONObject {
    val input = JSONTokener(text.removePrefix("\uFEFF"))
    val value = input.nextValue() as? JSONObject ?: throw InvalidClassification()
    if (input.nextClean() != '\u0000') throw InvalidClassification()
    return value
}

/** Immutable, sanitized, portable schema 4. The original WebView object is never retained. */
class Classification private constructor(val text: String, val songs: Int, val clears: Int, val labels: Int) {
    fun json(): JSONObject = JSONObject(text)
    override fun toString() = "Classification(songs=$songs, clears=$clears, labels=$labels)"

    companion object {
        fun read(stream: InputStream, importing: Boolean = false): Classification {
            val output = ByteArrayOutputStream()
            val buffer = ByteArray(8192)
            while (true) {
                val count = stream.read(buffer)
                if (count == -1) break
                if (count == 0) throw InvalidClassification("无法读取文件")
                if (output.size() + count > MAX_DOCUMENT_BYTES) throw InvalidClassification("分类文件超过 4 MiB")
                output.write(buffer, 0, count)
            }
            val text = Charsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(output.toByteArray())).toString()
            return parse(text, importing)
        }

        fun parse(text: String, importing: Boolean = false): Classification {
            if (text.length > MAX_DOCUMENT_BYTES || text.toByteArray().size > MAX_DOCUMENT_BYTES)
                throw InvalidClassification("分类文件超过 4 MiB")
            return checked { fromJson(parseObject(text), importing) }
        }

        private inline fun checked(action: () -> Classification): Classification = try {
            action()
        } catch (problem: InvalidClassification) {
            throw problem
        } catch (_: Exception) {
            throw InvalidClassification()
        } catch (_: StackOverflowError) {
            // Some framework JSON parsers accept arbitrarily deep nested arrays.
            throw InvalidClassification("分类文件嵌套过深")
        }

        private fun label(text: String): String = text.also {
            require(text.isNotBlank() && text.length <= 160 && text.none(Char::isISOControl))
        }

        private fun categoryId(text: String) = label(text).also {
            require(prefixes.any { prefix -> text.length > prefix.length && text.startsWith(prefix) })
        }

        fun fromJson(input: JSONObject, importing: Boolean = false): Classification = checked {
            val schema = (input.opt("schema") as? Number)?.toDouble()
            if (schema != 4.0 && !(importing && schema == 3.0))
                throw InvalidClassification("仅支持音乐地图 schema 3、4 分类文件")
            val catalog = input.getJSONArray("categories")
            require(catalog.length() in 1..4096)
            val categories = JSONArray()
            val byId = LinkedHashMap<String, String>()
            val parents = mutableMapOf<String, String>()
            for (index in 0 until catalog.length()) {
                val item = catalog.getJSONObject(index)
                val id = categoryId(item.requiredText("id"))
                val dim = item.requiredText("dim")
                val color = item.requiredText("color")
                require(dim in dimensions && id !in byId && colorCode.matches(color))
                require(when {
                    id.startsWith("custom-") -> true
                    id.startsWith("nc:") || id.startsWith("g-") -> dim == "genre"
                    id.startsWith("s-") -> dim == "source"
                    else -> dim == "mood"
                })
                byId[id] = dim
                val clean = JSONObject().put("id", id).put("name", label(item.requiredText("name")))
                    .put("dim", dim).put("color", color)
                if (item.has("defaultHome")) clean.put("defaultHome", item.get("defaultHome") as Boolean)
                if (item.has("parent")) {
                    val parent = categoryId(item.requiredText("parent"))
                    parents[id] = parent
                    clean.put("parent", parent)
                }
                categories.put(clean)
            }
            for ((id, parent) in parents) require(byId[parent] == byId[id] && parent !in parents)
            val manual = input.getJSONObject("overrides")
            val overrides = JSONObject()
            require(manual.length() <= 30_000)
            var clears = 0
            for (id in manual.namesList()) {
                require(id.startsWith("ncm-song-") && validId(id.removePrefix("ncm-song-")))
                val entry = manual.getJSONObject(id)
                val result = JSONObject()
                for (dim in entry.namesList()) {
                    require(dim in dimensions)
                    val choices = entry.getJSONArray(dim)
                    val selected = linkedSetOf<String>()
                    for (index in 0 until choices.length()) {
                        val key = choices.get(index) as String
                        require(byId[key] == dim)
                        selected.add(key)
                    }
                    if (selected.isEmpty()) clears++
                    result.put(dim, JSONArray(selected))
                }
                if (result.length() > 0) overrides.put(id, result)
            }
            val active = if (input.has("activeDim")) input.requiredText("activeDim") else "genre"
            require(active in dimensions)
            val home = linkedSetOf<String>()
            if (input.has("home")) {
                val pins = input.getJSONArray("home")
                require(pins.length() <= 4096)
                // Dormant homepage pins such as m-epic and m-dark must survive older inventories.
                for (index in 0 until pins.length()) home.add(categoryId(pins.get(index) as String))
            }
            val expansion = JSONObject()
            val modes = if (input.has("expansion")) input.getJSONObject("expansion") else JSONObject()
            for (dim in dimensions) {
                val mode = if (modes.has(dim)) modes.requiredText(dim) else "auto"
                require(mode == "auto" || mode == "custom")
                expansion.put(dim, mode)
            }
            val text = JSONObject().put("schema", 4).put("categories", categories).put("home", JSONArray(home))
                .put("overrides", overrides).put("activeDim", active).put("expansion", expansion).toString()
            require(text.toByteArray().size <= MAX_DOCUMENT_BYTES)
            Classification(text, overrides.length(), clears, categories.length())
        }
    }

    /** Never overwrite an explicit local clear. A merge copies missing dimensions only. */
    fun merge(incoming: Classification): ClassificationMerge {
        val local = json()
        val remote = incoming.json()
        val categories = local.getJSONArray("categories")
        val known = (0 until categories.length()).map(categories::getJSONObject).associateBy { it.getString("id") }
        val otherCategories = remote.getJSONArray("categories")
        for (index in 0 until otherCategories.length()) {
            val item = otherCategories.getJSONObject(index)
            val id = item.getString("id")
            val before = known[id]
            if (before == null) categories.put(item)
            else if (item.getString("dim") != before.getString("dim") ||
                item.optString("parent") != before.optString("parent") ||
                (id.startsWith("custom-") && item.getString("name") != before.getString("name")))
                throw InvalidClassification("有同名编号的不同类别，请先检查导入文件")
        }
        val original = local.getJSONObject("overrides")
        val addedRows = remote.getJSONObject("overrides")
        var added = 0
        var conflicts = 0
        for (key in addedRows.namesList()) {
            val entry = original.optJSONObject(key) ?: JSONObject()
            val other = addedRows.getJSONObject(key)
            for (dim in other.namesList()) {
                if (!entry.has(dim)) {
                    entry.put(dim, other.getJSONArray(dim))
                    added++
                } else if (entry.getJSONArray(dim).toString() != other.getJSONArray(dim).toString()) conflicts++
            }
            original.put(key, entry)
        }
        return ClassificationMerge(fromJson(local), added, conflicts)
    }
}

data class ClassificationMerge(val value: Classification, val added: Int, val conflicts: Int)
