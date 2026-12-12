package io.github.limsym.hyplayer.data

import okhttp3.Cookie
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class NeteaseProviderTest {
    @get:Rule val server = MockWebServer()

    @Test fun encodesReferenceEnvelopeAndDecodesBothReplyFormats() {
        val expected = "FA90B329E9614F79E79598F37DC2EDB487F00D1BC4C9B24CD57E6C318B90735693" +
            "38432CD7D98D1A3626E997A2C5312196EAA6061696E185EE1BA15409319F18FC3E" +
            "FACB2FE8701EC6F730758725EB9A6ADB9852504337ED3C4EDA52621DB28B925419" +
            "194061F33845E3950B6A57792F0E2EAC095126A30AEE5D21B0319FEC66"
        assertEquals(expected, Eapi.encode("/api/song/enhance/player/url/v1", """{"ids":"[123]","level":"standard"}"""))
        assertEquals(200, Eapi.decode("51B05E35C69B2F9FF4967735DED68881".hexToByteArray()).getInt("code"))
        assertEquals(200, Eapi.decode(" \n {\"code\":200}".toByteArray()).getInt("code"))
    }

    @Test fun retainsSessionCookiesWithEqualsAndClearsThemOnLogout() {
        val store = MemoryStore()
        server.enqueue(MockResponse().setBody("""{"code":200,"profile":{"nickname":"Fixture"}}""")
            .addHeader("Set-Cookie", "MUSIC_U=fixture==; Path=/; HttpOnly"))
        val provider = NeteaseProvider(server.url("/"), store)
        assertEquals("Fixture", provider.login("12345678", "86", "test-only"))
        val login = server.takeRequest()
        assertEquals("/eapi/w/login/cellphone", login.path)
        assertTrue(login.body.readUtf8().startsWith("params="))
        assertEquals("fixture==", store.saved.single().value)
        server.enqueue(MockResponse().setBody("""{"code":200,"profile":{"nickname":"Fixture"}}"""))
        val restored = NeteaseProvider(server.url("/"), store)
        assertEquals("Fixture", restored.account())
        assertEquals("MUSIC_U=fixture==", server.takeRequest().getHeader("Cookie"))
        restored.logout()
        assertNull(restored.account())
        assertTrue(store.saved.isEmpty())
    }

    @Test fun preservesQueueOrderAndLargeSongIdsFromResponses() {
        server.enqueue(MockResponse().setBody("""{"code":200,"songs":[
            {"id":2,"name":"B","ar":[{"name":"Artist"}]},{"id":9007199254740993,"name":"A"}]}"""))
        val result = provider().songs(listOf("9007199254740993", "2"))
        assertEquals(listOf(Song("9007199254740993", "A", ""), Song("2", "B", "Artist")), result)
        assertEquals("/eapi/v3/song/detail", server.takeRequest().path)
    }

    @Test fun distinguishesFullTrackTrialUnavailableAndInsecureUrl() {
        val provider = provider()
        fun enqueue(code: Int, url: String?, trial: String = "null") {
            val value = url?.let { "\"$it\"" } ?: "null"
            server.enqueue(MockResponse().setBody("""{"code":200,"data":[{"id":123,"code":$code,"url":$value,"freeTrialInfo":$trial}]}"""))
        }
        enqueue(200, "https://media.example/example.mp3")
        assertEquals("https://media.example/example.mp3", provider.resolve("123"))
        assertFalse(server.takeRequest().headers.names().contains("Cookie"))
        enqueue(200, "https://media.example/trial.mp3", "{}")
        assertError(NeteaseError.Kind.TRIAL) { provider.resolve("123") }
        enqueue(404, null)
        assertError(NeteaseError.Kind.NOT_AVAILABLE) { provider.resolve("123") }
        enqueue(200, "http://media.example/example.mp3")
        assertError(NeteaseError.Kind.INSECURE_SOURCE) { provider.resolve("123") }
    }

    @Test fun classifiesChallengeHttpAndMalformedReplies() {
        val provider = provider()
        server.enqueue(MockResponse().setBody("""{"code":502}"""))
        assertError(NeteaseError.Kind.ACCOUNT) { provider.login("12345678", "86", "test-only") }
        server.enqueue(MockResponse().setResponseCode(503))
        assertError(NeteaseError.Kind.HTTP) { provider.resolve("123") }
        server.enqueue(MockResponse().setBody("invalid json"))
        assertError(NeteaseError.Kind.PROTOCOL) { provider.resolve("123") }
    }

    private fun provider() = NeteaseProvider(server.url("/"), MemoryStore())

    private fun assertError(kind: NeteaseError.Kind, block: () -> Unit) {
        assertEquals(kind, assertThrows(NeteaseError::class.java, block).kind)
    }

    private class MemoryStore : SessionStore {
        var saved: List<Cookie> = emptyList()
        override fun read() = saved
        override fun write(cookies: List<Cookie>) { saved = cookies }
    }
}
