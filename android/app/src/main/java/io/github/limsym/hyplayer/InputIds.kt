package io.github.limsym.hyplayer

import io.github.limsym.hyplayer.data.validId

private val playlistLink = Regex(
    """(?i)(?<![a-z0-9+.-])https?://(?:y\.)?music\.163\.com/(?:\#/|m/)?playlist(?:/detail)?\?([^\s#，。！？；、（）<>"'《》]+)"""
)
private val idSeparators = Regex("""[,\s，、]+""")

/** Parse a share locally. Never navigate to, or resolve, a pasted URL. */
internal fun enteredIds(value: String, songs: Boolean): List<String> {
    val text = value.trim()
    if (text.length !in 1..2048) return emptyList()
    if (songs) {
        val ids = text.split(idSeparators).filter(String::isNotEmpty)
        return ids.takeIf { it.size in 1..30 && it.all(::validId) } ?: emptyList()
    }
    if (validId(text)) return listOf(text)
    val query = playlistLink.find(text)?.groupValues?.get(1)?.trimEnd(')', ',', ';') ?: return emptyList()
    val ids = query.split('&').filter { it.substringBefore('=') == "id" }.map { it.substringAfter('=', "") }
    return listOfNotNull(ids.singleOrNull()?.takeIf(::validId))
}
