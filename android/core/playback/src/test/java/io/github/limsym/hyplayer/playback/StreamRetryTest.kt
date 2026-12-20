package io.github.limsym.hyplayer.playback

import io.github.limsym.hyplayer.data.NeteaseError
import java.io.IOException
import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import org.junit.Assert.*
import org.junit.Test

class StreamRetryTest {
    private val key = "9/11"
    private val gate = StreamRetry()
    private val network = IOException("interrupted", UnknownHostException())

    @Test fun shortInitialRetryAndNoReuseForNextTrackOrAccount() {
        assertEquals(700L, gate.delayMs(key, 1, network, null))
        assertNull(gate.delayMs(key, 2, network, null))
        gate.played(key)
        assertNull(gate.delayMs("9/12", 2, network, null))
        assertNull(gate.delayMs("10/11", 2, network, null))
        assertNull(gate.delayMs("", 1, network, null))
        gate.reset()
        assertNull(gate.delayMs(key, 2, network, null))
    }

    @Test fun boundedNetworkWindowIncludesThirtySeconds() {
        gate.played(key)
        for (failure in listOf(network, SocketTimeoutException(), SocketException(), NeteaseError(NeteaseError.Kind.NETWORK))) {
            val delays = (1..100).mapNotNull { gate.delayMs(key, it, failure, null) }
            assertEquals(6, delays.size)
            assertEquals(42_000L, delays.sum())
            assertEquals(delays, delays.sorted())
        }
        assertNull(gate.delayMs(key, 0, network, null))
    }

    @Test fun deniedExpiredAndProtocolErrorsDoNotTriggerNetworkRetry() {
        gate.played(key)
        for (kind in NeteaseError.Kind.entries.filterNot { it == NeteaseError.Kind.NETWORK }) {
            assertNull(gate.delayMs(key, 1, IOException(NeteaseError(kind)), null))
        }
        for (status in listOf(401,403,404,410,429,503)) {
            assertNull(gate.delayMs(key, 1, network, status))
        }
        assertNull(gate.delayMs(key, 1, IOException(), null))
    }
}
