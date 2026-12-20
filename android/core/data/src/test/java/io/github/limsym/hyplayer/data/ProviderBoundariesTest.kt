package io.github.limsym.hyplayer.data

import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import okhttp3.Cookie
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ProviderBoundariesTest {
    @get:Rule val server = MockWebServer()
    private val store = object : SessionStore {
        var value: List<Cookie> = emptyList()
        override fun read() = value
        override fun write(cookies: List<Cookie>) { value = cookies }
    }
    private val provider by lazy { NeteaseProvider(server.url("/"), store) }

    private fun reply(body: String) = server.enqueue(MockResponse().setBody(body))
    private fun login(uid: String = "123") {
        server.enqueue(MockResponse().setBody("""{"code":200,"profile":{"nickname":"Test","userId":$uid}}""")
            .addHeader("Set-Cookie", "MUSIC_U=fixture; Path=/; HttpOnly"))
        provider.login("111111", "86", "fixture")
        server.takeRequest()
    }

    @Test fun keepsSlotsAndLargeIdsWhenDetailsAreOutOfOrderOrOmitted() {
        reply("""{"code":200,"songs":[{"id":4,"name":"D"},{"id":2,"name":"B"},{"id":99,"name":"ignored"},
            {"id":9007199254740993,"name":"Large"},{"id":1,"name":null}]}""")
        val batch = provider.details(listOf("1", "2", "3", "4", "2", "9007199254740993"))
        assertEquals(listOf(null, "B", null, "D", "B", "Large"), batch.ordered.map { it?.title })
        assertEquals(listOf("1", "3"), batch.missing)
        assertEquals("ncm-song-9007199254740993", batch.found.last().mediaId)
        listOf("-1", "+1", "0", "001", "ncm-song-2", "1,2", " 2", "２", "9223372036854775808").forEach {
            assertThrows(IllegalArgumentException::class.java) { provider.details(listOf(it)) }
        }
        assertEquals(1, server.requestCount)
    }

    @Test fun distinguishesWrongTrackEmptySourceTrialAndServerErrors() {
        fun check(entry: String, expected: NeteaseError.Kind) {
            reply("""{"code":200,"data":[$entry]}""")
            assertEquals(expected, assertThrows(NeteaseError::class.java) { provider.resolve("1") }.kind)
        }
        check("""{"id":2,"code":200,"url":"https://example.org/2"}""", NeteaseError.Kind.WRONG_TRACK)
        check("""{"id":1,"code":200,"url":"   "}""", NeteaseError.Kind.EMPTY_SOURCE)
        check("""{"id":1,"code":500,"url":null}""", NeteaseError.Kind.API)
        check("""{"id":1,"code":403,"url":null}""", NeteaseError.Kind.FORBIDDEN)
        check("""{"id":1,"code":200,"freeTrialInfo":{},"url":"https://example.org/1"}""", NeteaseError.Kind.TRIAL)
        check("""{"id":1,"code":200,"url":"https://user:pw@example.org/1"}""", NeteaseError.Kind.INSECURE_SOURCE)
        check("""{"id":1,"code":200,"url":"http://example.org/1"}""", NeteaseError.Kind.INSECURE_SOURCE)
        check("""{"id":1,"code":200,"url":"https://example.org/a"},{"id":1,"code":200,"url":"https://example.org/b"}""",
            NeteaseError.Kind.WRONG_TRACK)
        reply("""{"code":200,"data":[{"id":2,"freeTrialInfo":{}},{"id":1,"code":200,"url":"https://example.org/1"}]}""")
        assertEquals("https://example.org/1", provider.resolve("1"))
    }

    @Test fun upgradesOnlyKnownCdnOnDefaultPortAndNeverBypassesTrial() {
        fun enqueue(url: String, trial: String = "null") {
            reply("""{"code":200,"data":[{"id":1,"code":200,"url":"$url","freeTrialInfo":$trial}]}""")
        }
        enqueue("http://m8.music.126.net/path%20one/a.mp3?t=abc%2B123")
        assertEquals("https://m8.music.126.net/path%20one/a.mp3?t=abc%2B123", provider.resolve("1"))
        for (bad in listOf("http://music.126.net.example.org/one", "http://evilmusic.126.net/one",
            "http://user:token@m8.music.126.net/path", "http://m8.music.126.net:8080/test")) {
            enqueue(bad)
            assertEquals(NeteaseError.Kind.INSECURE_SOURCE, assertThrows(NeteaseError::class.java) { provider.resolve("1") }.kind)
        }
        enqueue("http://m8.music.126.net/one", "{}")
        assertEquals(NeteaseError.Kind.TRIAL, assertThrows(NeteaseError::class.java) { provider.resolve("1") }.kind)
    }

    @Test fun onlyConfirmedAccountErrorsInvalidateTheActiveSession() {
        login()
        val changes = mutableListOf<Session>()
        provider.observe { changes.add(it) }.use {
            val start = provider.session()
            assertEquals("123", start.account!!.uid)
            reply("""{"code":502}""")
            assertEquals(NeteaseError.Kind.API, assertThrows(NeteaseError::class.java) { provider.account() }.kind)
            assertEquals(start, provider.session())
            reply("""{"code":301}""")
            assertEquals(NeteaseError.Kind.ACCOUNT, assertThrows(NeteaseError::class.java) { provider.account() }.kind)
            assertNull(provider.account())
            assertTrue(store.value.isEmpty())
            assertEquals(listOf(Session(start.generation + 1, null)), changes)
        }
        reply("""{"code":200,"songs":[]}""")
        provider.details(listOf("9"))
        repeat(2) { assertNotNull(server.takeRequest().getHeader("Cookie")) }
        assertNull(server.takeRequest().getHeader("Cookie"))
    }

    @Test fun explicitGuestResponseAndAccount401RevokeButTransportErrorsDoNot() {
        login()
        server.enqueue(MockResponse().setResponseCode(503))
        assertThrows(NeteaseError::class.java) { provider.account() }
        assertNotNull(provider.session().account)
        server.takeRequest()
        reply("""{"code":200,"profile":null,"account":null}""")
        assertEquals(NeteaseError.Kind.ACCOUNT, assertThrows(NeteaseError::class.java) { provider.account() }.kind)
        server.takeRequest()
        assertNull(provider.session().account)
        assertTrue(store.value.isEmpty())
        login()
        server.enqueue(MockResponse().setResponseCode(401))
        assertEquals(401, assertThrows(NeteaseError::class.java) { provider.account() }.code)
        assertTrue(store.value.isEmpty())
        assertNull(provider.session().account)
    }

    @Test fun aColdStartDoesNotLendSavedCookiesToGuestRequestsOrAcceptTheirCookieUpdates() {
        val saved = listOf(Cookie.Builder().name("MUSIC_U").value("fixture").hostOnlyDomain(server.hostName).build(),
            Cookie.Builder().name("__csrf").value("old").hostOnlyDomain(server.hostName).build())
        store.value = saved
        val guest = provider.session()
        server.enqueue(MockResponse().setBody("""{"code":200,"songs":[{"id":42,"name":"Public"}]}""")
            .addHeader("Set-Cookie", "MUSIC_U=replaced; Path=/")
            .addHeader("Set-Cookie", "__csrf=changed; Path=/"))
        assertEquals("Public", provider.details(listOf("42")).found.first().title)
        assertNull(server.takeRequest().getHeader("Cookie"))
        assertEquals(saved, store.value)
        assertEquals(guest, provider.session())
        reply("""{"code":200,"profile":{"nickname":"Test","userId":9001}}""")
        provider.account()
        assertTrue(server.takeRequest().getHeader("Cookie")!!.contains("MUSIC_U=fixture"))
        assertEquals("9001", provider.session().owner)
        assertThrows(NeteaseError::class.java) { provider.details(listOf("42"), guest.generation) }
        reply("""{"code":200,"songs":[{"id":42,"name":"Personal"}]}""")
        assertEquals("Personal", provider.details(listOf("42")).found.first().title)
        assertTrue(server.takeRequest().getHeader("Cookie")!!.contains("MUSIC_U=fixture"))
    }

    @Test fun slowGuestResponseCannotEnterTheVerifiedScope() {
        store.value = listOf(Cookie.Builder().name("MUSIC_U").value("fixture").hostOnlyDomain(server.hostName).build())
        val start = provider.session()
        server.enqueue(MockResponse().setBodyDelay(400, TimeUnit.MILLISECONDS)
            .setBody("""{"code":200,"songs":[{"id":42,"name":"Late"}]}"""))
        val pool = Executors.newSingleThreadExecutor()
        try {
            val task = pool.submit<Throwable?> {
                runCatching { provider.details(listOf("42"), start.generation) }.exceptionOrNull()
            }
            val request = server.takeRequest(3, TimeUnit.SECONDS)!!
            reply("""{"code":200,"profile":{"nickname":"Test","userId":1001}}""")
            provider.account()
            assertNull(request.getHeader("Cookie"))
            assertEquals(NeteaseError.Kind.ACCOUNT, (task.get(3, TimeUnit.SECONDS) as NeteaseError).kind)
            assertEquals("1001", provider.session().owner)
        } finally { pool.shutdownNow() }
    }

    @Test fun expiredSessionsCannotIssueAnotherCredentialedRequest() {
        store.value = listOf(Cookie.Builder().name("MUSIC_U").value("fixture").hostOnlyDomain(server.hostName)
            .expiresAt(System.currentTimeMillis() - 10_000).build())
        assertEquals(NeteaseError.Kind.ACCOUNT, assertThrows(NeteaseError::class.java) {
            provider.details(listOf("42"))
        }.kind)
        assertEquals(0, server.requestCount)
        assertTrue(store.value.isEmpty())
    }

    @Test fun logoutRejectsLateTrackAndCannotRestoreCookies() {
        login()
        val before = provider.session()
        server.enqueue(MockResponse().setBodyDelay(300, TimeUnit.MILLISECONDS)
            .addHeader("Set-Cookie", "MUSIC_U=stale; Path=/")
            .setBody("""{"code":200,"data":[{"id":1,"code":200,"url":"https://example.org/a","expi":900}]}"""))
        val thread = Executors.newSingleThreadExecutor()
        try {
            val task = thread.submit<Throwable?> { runCatching { provider.stream("1", before.generation) }.exceptionOrNull() }
            assertNotNull(server.takeRequest(3, TimeUnit.SECONDS))
            provider.logout()
            assertEquals(NeteaseError.Kind.ACCOUNT, (task.get(3, TimeUnit.SECONDS) as NeteaseError).kind)
            assertNull(provider.account())
            assertTrue(store.value.isEmpty())
            assertThrows(NeteaseError::class.java) { provider.details(listOf("1"), before.generation) }
            assertEquals(2, server.requestCount)
        } finally { thread.shutdownNow() }
    }

    @Test fun staleAccountFailureCannotClearNewLogin() {
        login()
        server.enqueue(MockResponse().setBodyDelay(350, TimeUnit.MILLISECONDS).setBody("""{"code":301}"""))
        val executor = Executors.newSingleThreadExecutor()
        try {
            val task = executor.submit<Throwable?> { runCatching { provider.account() }.exceptionOrNull() }
            assertNotNull(server.takeRequest(3, TimeUnit.SECONDS))
            provider.logout()
            login("456")
            assertTrue(task.get(3, TimeUnit.SECONDS) is NeteaseError)
            assertEquals("456", provider.session().account?.uid)
            assertEquals("fixture", store.value.single().value)
        } finally { executor.shutdownNow() }
    }

    @Test fun joinsConcurrentStreamsAndSeparatesAccountsAndQuality() {
        val song = """{"code":200,"data":[{"id":1,"code":200,"url":"https://example.org/one","level":"standard","expi":300}]}"""
        server.enqueue(MockResponse().setBodyDelay(200, TimeUnit.MILLISECONDS).setBody(song))
        val ready = CountDownLatch(4)
        val executor = Executors.newFixedThreadPool(4)
        try {
            val futures = List(4) { executor.submit<Stream> { ready.countDown(); ready.await(); provider.stream("1") } }
            futures.forEach { assertEquals("standard", it.get(5, TimeUnit.SECONDS).quality) }
            assertFalse(provider.stream("1").toString().contains("https://"))
            assertEquals(1, server.requestCount)
            reply(song)
            provider.stream("1", quality = "higher")
            provider.logout()
            reply(song)
            provider.stream("1")
            assertEquals(3, server.requestCount)
        } finally { executor.shutdownNow() }
    }

    @Test fun playlistRetainsFullIndexEvenWithOnlyOnePreviewTrack() {
        reply("""{"code":200,"playlist":{"id":9,"name":"Example","trackCount":3,
            "trackIds":[{"id":40},{"id":20},{"id":10}],"tracks":[{"id":20,"name":"B"},{"id":99,"name":"Other"}]}}""")
        val index = provider.playlist("9")
        assertEquals("/eapi/v6/playlist/detail", server.takeRequest().path)
        assertTrue(index.complete)
        assertEquals(listOf("40", "20", "10"), index.ids)
        assertEquals(listOf("B"), index.known.map { it.title })
        reply("""{"code":200,"playlist":{"id":9,"trackCount":3,"tracks":[]}}""")
        assertEquals(NeteaseError.Kind.INCOMPLETE, assertThrows(NeteaseError::class.java) { provider.playlist("9") }.kind)
    }

    @Test fun directoryRequiresVerifiedIdentityAndUsesCreatorInsteadOfPosition() {
        assertThrows(NeteaseError::class.java) { provider.playlists(0) }
        login()
        reply("""{"code":200,"more":true,"playlist":[{"id":9,"userId":456,"name":"Other"},
            {"id":8,"creator":{"userId":123},"name":"Mine"}]}""")
        val page = provider.playlists(0, 2)
        assertEquals("/eapi/user/playlist", server.takeRequest().path)
        assertTrue(page.more)
        assertFalse(page.playlists.first().ownedBy("123"))
        assertTrue(page.playlists.last().ownedBy("123"))
        assertThrows(NeteaseError::class.java) {
            provider.playlists(0, 2, provider.session().copy(account = Account("Test", "666")))
        }
    }
}
