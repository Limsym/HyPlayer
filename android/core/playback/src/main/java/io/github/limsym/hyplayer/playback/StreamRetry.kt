package io.github.limsym.hyplayer.playback

import io.github.limsym.hyplayer.data.NeteaseError
import java.io.EOFException
import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.UnknownHostException

/**
 * Only extend retries for the exact online item that was already audible. Keep the retry inside
 * Media3's load task: seeking, switching, clearing and releasing the player cancel the old work,
 * and a caller's Pause can never be undone by an asynchronous Play command.
 */
internal class StreamRetry {
    @Volatile private var audible: String? = null

    fun reset() { audible = null }
    fun played(key: String) { audible = key }

    fun delayMs(key: String, errorCount: Int, error: Throwable, httpStatus: Int?): Long? {
        if (key.isEmpty() || httpStatus != null || errorCount !in 1..MAX_RETRIES) return null
        val causes = generateSequence(error) { it.cause }.take(12).toList()
        val api = causes.filterIsInstance<NeteaseError>().firstOrNull()
        val network = if (api != null) api.kind == NeteaseError.Kind.NETWORK
            else causes.any { it is SocketException || it is UnknownHostException ||
                it is SocketTimeoutException || it is EOFException }
        if (!network) return null
        if (audible != key) return if (errorCount == 1) 700L else null
        return waits[errorCount - 1]
    }

    companion object {
        private val waits = longArrayOf(1_000, 2_000, 4_000, 8_000, 12_000, 15_000)
        val MAX_RETRIES get() = waits.size
    }
}
