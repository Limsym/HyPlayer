package io.github.limsym.hyplayer.data

data class LyricsText(val original: String, val translation: String = "", val instrumental: Boolean = false) {
    override fun toString() = "LyricsText(instrumental=$instrumental)"
}

data class LyricLine(val atMs: Long, val text: String, val translation: String? = null)
data class Lyrics(val lines: List<LyricLine>, val plain: String, val instrumental: Boolean) {
    fun activeIndex(positionMs: Long): Int {
        val result = lines.binarySearchBy(positionMs, selector = LyricLine::atMs)
        return if (result >= 0) result else -result - 2
    }
}

object Lrc {
    private val stamps = Regex("""\[(\d{1,4}):([0-5]?\d)(?:[.:](\d{1,3}))?]""")
    private val offset = Regex("""(?im)^\s*\[offset:\s*([+-]?\d{1,7})\s*]""")
    private val metadata = Regex("""^\s*(?:\[[A-Za-z]+:.*]|\{.*})\s*$""")
    private val solo = setOf("纯音乐，请欣赏", "纯音乐，请欣赏。", "纯音乐,请欣赏", "纯音乐")

    private fun parseRows(raw: String): List<LyricLine> {
        val shift = offset.find(raw)?.groupValues?.get(1)?.toLongOrNull() ?: 0L
        val lines = sortedMapOf<Long, LinkedHashSet<String>>()
        for (row in raw.lineSequence()) {
            if ('[' !in row) continue
            val words = stamps.replace(row, "").trim()
            if (words.isEmpty()) continue
            for (stamp in stamps.findAll(row)) {
                val (m, s, f) = stamp.destructured
                val time = (m.toLong() * 60 + s.toLong()) * 1000 + f.padEnd(3, '0').toLong() - shift
                lines.getOrPut(time.coerceAtLeast(0)) { linkedSetOf() }.add(words)
            }
        }
        return lines.map { (t, words) -> LyricLine(t, words.joinToString("\n")) }
    }

    fun parse(source: LyricsText): Lyrics {
        val rows = parseRows(source.original)
        val plain = if (rows.isEmpty()) source.original.lineSequence().map(String::trim)
            .filter { it.isNotEmpty() && !metadata.matches(it) && !stamps.containsMatchIn(it) }.joinToString("\n") else ""
        if (source.instrumental || plain in solo || (rows.size == 1 && rows[0].text in solo)) {
            return Lyrics(emptyList(), "", true)
        }
        // Reserve exact translations first so an adjacent line cannot steal one with the same timestamp.
        val translations = java.util.TreeMap<Long, String>()
        parseRows(source.translation).forEach { translations[it.atMs] = it.text }
        val exact = rows.associate { it.atMs to translations.remove(it.atMs) }
        val lines = rows.map { line ->
            val time = line.atMs
            val translation = exact[time] ?: listOfNotNull(translations.floorKey(time), translations.ceilingKey(time))
                .minByOrNull { kotlin.math.abs(it - time) }
                ?.takeIf { kotlin.math.abs(it - time) <= 60 }
                ?.let { translations.remove(it) }
            line.copy(translation = translation?.takeUnless { it == line.text })
        }
        return Lyrics(lines, plain, false)
    }
}

data class SearchPage(val songs: List<Song>, val total: Int, val nextOffset: Int?)
