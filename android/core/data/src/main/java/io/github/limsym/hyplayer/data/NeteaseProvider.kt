package io.github.limsym.hyplayer.data

import android.content.Context
import java.io.IOException
import java.util.concurrent.CopyOnWriteArraySet
import java.util.concurrent.TimeUnit
import kotlin.random.Random
import okhttp3.Cookie
import okhttp3.FormBody
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject

class NeteaseError(val kind: Kind, val code: Int? = null) : IOException("${kind.name}${code?.let { " ($it)" }.orEmpty()}") {
    enum class Kind {
        NETWORK, HTTP, PROTOCOL, ACCOUNT, API, NOT_AVAILABLE, TRIAL, INSECURE_SOURCE, STORAGE,
        WRONG_TRACK, EMPTY_SOURCE, FORBIDDEN, EXPIRED, INCOMPLETE,
    }
}

class NeteaseProvider internal constructor(
    private val origin: HttpUrl,
    private val store: SessionStore,
    private val client: OkHttpClient = OkHttpClient.Builder()
        .callTimeout(20, TimeUnit.SECONDS)
        .connectTimeout(8, TimeUnit.SECONDS)
        .followRedirects(false)
        .retryOnConnectionFailure(false)
        .build(),
) {
    companion object {
        private val productionOrigin = "https://interface.music.163.com/".toHttpUrl()
        @Volatile private var instance: NeteaseProvider? = null

        fun get(context: Context): NeteaseProvider = instance ?: synchronized(this) {
            instance ?: NeteaseProvider(productionOrigin, KeystoreSessionStore(context.applicationContext, productionOrigin))
                .also { instance = it }
        }
    }

    private val sessionLock = Any()
    private var generation = 0L
    private var cookies: List<Cookie>? = null
    private var verified: Account? = null
    private val observers = CopyOnWriteArraySet<(Session) -> Unit>()
    private val requests = InFlight<RequestKey, JSONObject>()
    private val streams = InFlight<RequestKey, Stream>()
    private val streamCache = LinkedHashMap<RequestKey, Stream>()
    private val catalogOrigin = if (origin == productionOrigin) "https://music.163.com/".toHttpUrl() else origin
    private val lyricOrigin = if (origin == productionOrigin) "https://interface3.music.163.com/".toHttpUrl() else origin

    private data class RequestKey(val generation: Long, val operation: String, val id: String)

    fun session(): Session = synchronized(sessionLock) { Session(generation, verified) }

    /** Called on the thread performing the change. UI and Media3 callers post to their own looper. */
    fun observe(observer: (Session) -> Unit): AutoCloseable {
        observers.add(observer)
        return AutoCloseable { observers.remove(observer) }
    }

    private fun changed() {
        val state = session()
        observers.forEach { it(state) }
    }

    fun checkSession(expected: Long) = synchronized(sessionLock) {
        if (generation != expected) throw NeteaseError(NeteaseError.Kind.ACCOUNT)
    }

    fun login(phone: String, countryCode: String, password: String): String {
        val request = JSONObject().put("phone", phone).put("countrycode", countryCode)
            .put("password", Eapi.md5(password)).put("rememberLogin", true)
        val reply = call("/api/w/login/cellphone", request, login = true)
        val profile = accountInfo(reply.payload)
        if (!hasToken(reply.cookies)) throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        synchronized(sessionLock) {
            checkSession(reply.generation)
            persist(reply.cookies)
            verified = profile
            generation++
            streamCache.clear()
        }
        changed()
        return profile.nickname
    }

    fun account(): String? {
        val start = synchronized(sessionLock) {
            if (getCookies().none { it.name == "MUSIC_U" }) return null
            generation to hasToken(getCookies())
        }
        if (!start.second) {
            invalidate(start.first)
            return null
        }
        val reply = call("/api/w/nuser/account/get", JSONObject(), expected = start.first)
        if (reply.payload.has("profile") && reply.payload.isNull("profile") &&
            reply.payload.has("account") && reply.payload.isNull("account")) {
            invalidate(reply.generation)
            throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        }
        val profile = accountInfo(reply.payload)
        synchronized(sessionLock) {
            checkSession(reply.generation)
            if (verified?.uid != profile.uid) {
                generation++
                streamCache.clear()
            }
            verified = profile
        }
        changed()
        return profile.nickname
    }

    fun logout() = invalidate(null)

    private fun invalidate(expected: Long?) {
        var failure: NeteaseError? = null
        synchronized(sessionLock) {
            if (expected != null && expected != generation) return
            generation++
            verified = null
            cookies = emptyList()
            streamCache.clear()
            try { persist(emptyList()) } catch (error: NeteaseError) { failure = error }
        }
        changed()
        failure?.let { throw it }
    }

    fun songs(ids: List<String>): List<Song> = details(ids).found

    fun details(ids: List<String>, expected: Long = session().generation): SongBatch {
        require(ids.isNotEmpty() && ids.size <= 30 && ids.all(::validId))
        val unique = ids.distinct()
        val items = unique.joinToString(separator = ",", prefix = "[", postfix = "]") { "{\"id\":'$it'}" }
        val result = requests.join(RequestKey(expected, "detail", items)) {
            call("/api/v3/song/detail", JSONObject().put("c", items), expected = expected).payload
        }
        val array = result.optJSONArray("songs") ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val byId = array.objects().mapNotNull(::parseSong).associateBy(Song::id)
        checkSession(expected)
        return SongBatch(ids.map { byId[it] }, unique.filterNot(byId::containsKey))
    }

    fun playlists(offset: Int, limit: Int = 50, scope: Session = session()): DirectoryPage {
        require(offset >= 0 && limit in 1..100)
        checkSession(scope.generation)
        val uid = scope.account?.uid ?: throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        if (scope != session()) throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        val payload = requests.join(RequestKey(scope.generation, "directory", "$uid:$offset:$limit")) {
            val body = JSONObject().put("uid", uid).put("offset", offset).put("limit", limit).put("includeVideo", false)
            call("/api/user/playlist", body, host = catalogOrigin, expected = scope.generation).payload
        }
        val array = payload.optJSONArray("playlist") ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val page = array.objects().map(::parsePlaylist)
        if (page.size != array.length()) throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        checkSession(scope.generation)
        return DirectoryPage(page, array.length(), payload.optBoolean("more", array.length() >= limit))
    }

    fun playlist(id: String, expected: Long = session().generation): PlaylistIndex {
        require(validId(id))
        val payload = requests.join(RequestKey(expected, "playlist", id)) {
            call("/api/v6/playlist/detail", JSONObject().put("id", id).put("n", 10).put("s", 0),
                expected = expected, maxBytes = 8L * 1024 * 1024).payload
        }
        val info = payload.optJSONObject("playlist") ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val playlist = parsePlaylist(info)
        if (playlist.id != id) throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val trackIds = info.optJSONArray("trackIds") ?: throw NeteaseError(NeteaseError.Kind.INCOMPLETE)
        if (trackIds.length() > 30_000) throw NeteaseError(NeteaseError.Kind.INCOMPLETE)
        val ids = (0 until trackIds.length()).map { i ->
            trackIds.optJSONObject(i)?.identifier() ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        }
        val known = info.optJSONArray("tracks")?.objects()?.mapNotNull(::parseSong).orEmpty()
        val allowed = ids.toHashSet()
        checkSession(expected)
        return PlaylistIndex(playlist, ids, known.filter { it.id in allowed })
    }

    fun search(query: String, offset: Int = 0, limit: Int = 30, expected: Long = session().generation): SearchPage {
        val keyword = query.trim()
        require(keyword.length in 1..120 && limit in 1..60 && offset in 0..30_000)
        val body = JSONObject().put("s", keyword).put("type", 1).put("offset", offset).put("limit", limit)
        val result = call("/api/cloudsearch/pc", body, expected = expected).payload.optJSONObject("result")
            ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val raw = result.optJSONArray("songs")
        val count = result.optInt("songCount", raw?.length() ?: -1)
        if (count < 0 || (raw == null && count > 0)) throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val items = raw?.objects()?.mapNotNull(::parseSong).orEmpty().distinctBy(Song::id)
        val received = raw?.length() ?: 0
        return SearchPage(items, count, (offset + received).takeIf { received > 0 && it < count && it <= 30_000 })
    }

    fun lyrics(id: String, expected: Long = session().generation, version: Int = -1): LyricsText {
        require(validId(id) && version in -1..0)
        val result = requests.join(RequestKey(expected, "lyrics:$version", id)) {
            val body = JSONObject().put("id", id)
            listOf("tv", "lv", "rv", "kv", "yv", "ytv", "yrv").forEach { body.put(it, version) }
            call("/api/song/lyric/v1", body, host = lyricOrigin, expected = expected).payload
        }
        checkSession(expected)
        return LyricsText(result.optJSONObject("lrc")?.text("lyric").orEmpty(),
            result.optJSONObject("tlyric")?.text("lyric").orEmpty(), result.optBoolean("nolyric"))
    }

    fun resolve(id: String): String = stream(id).url

    fun stream(id: String, expected: Long = session().generation, quality: String = "standard"): Stream {
        require(validId(id) && quality in setOf("standard", "higher", "exhigh", "lossless"))
        val key = RequestKey(expected, "stream:$quality", id)
        synchronized(sessionLock) {
            checkSession(expected)
            streamCache[key]?.takeIf { it.validUntilMs > System.currentTimeMillis() }?.let { return it }
            streamCache.remove(key)
        }
        val result = streams.join(key) {
            val request = JSONObject().put("ids", "[$id]").put("level", quality)
                .put("encodeType", "flac").put("immerseType", "c51")
            val response = call("/api/song/enhance/player/url/v1", request, expected = expected)
            val entries = response.payload.optJSONArray("data") ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
            if (entries.length() == 0) throw NeteaseError(NeteaseError.Kind.EMPTY_SOURCE)
            val song = entries.objects().singleOrNull { it.identifier() == id }
                ?: throw NeteaseError(NeteaseError.Kind.WRONG_TRACK)
            if (!song.isNull("freeTrialInfo")) throw NeteaseError(NeteaseError.Kind.TRIAL)
            val code = song.optInt("code", 0)
            when (code) {
                200 -> Unit
                403 -> throw NeteaseError(NeteaseError.Kind.FORBIDDEN, code)
                404 -> throw NeteaseError(NeteaseError.Kind.NOT_AVAILABLE, code)
                0 -> throw NeteaseError(NeteaseError.Kind.PROTOCOL)
                else -> throw NeteaseError(NeteaseError.Kind.API, code)
            }
            if (song.text("url").isBlank()) throw NeteaseError(NeteaseError.Kind.EMPTY_SOURCE)
            val raw = song.text("url").toHttpUrlOrNull() ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
            if (raw.username.isNotEmpty() || raw.password.isNotEmpty()) throw NeteaseError(NeteaseError.Kind.INSECURE_SOURCE)
            // Some successful, non-trial responses use the legacy HTTP scheme for NetEase's own CDN.
            // Upgrade in memory before any connection. Keep the exact host/path/query; never fall back to HTTP.
            val url = when {
                raw.isHttps -> raw
                raw.port == 80 && raw.host.endsWith(".music.126.net") -> raw.newBuilder().scheme("https").port(443).build()
                else -> throw NeteaseError(NeteaseError.Kind.INSECURE_SOURCE)
            }
            val lifetime = (song.optLong("expi").coerceIn(0, 70) - 10).coerceAtLeast(0)
            val resolved = Stream(url.toString(), song.text("level").ifBlank { null },
                System.currentTimeMillis() + lifetime * 1000)
            synchronized(sessionLock) {
                checkSession(expected)
                if (lifetime > 0) {
                    if (streamCache.size >= 8) streamCache.remove(streamCache.keys.first())
                    streamCache[key] = resolved
                }
            }
            resolved
        }
        checkSession(expected)
        return result
    }

    fun discardStream(id: String, expected: Long) = synchronized(sessionLock) {
        streamCache.keys.removeAll { it.generation == expected && it.id == id }
        Unit
    }

    private fun accountInfo(payload: JSONObject): Account {
        val profile = payload.optJSONObject("profile") ?: throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        val name = profile.text("nickname").ifBlank { throw NeteaseError(NeteaseError.Kind.ACCOUNT) }
        return Account(name, profile.identifier("userId") ?: payload.optJSONObject("account")?.identifier())
    }

    private fun hasToken(all: List<Cookie>) = all.any {
        it.name == "MUSIC_U" && it.value.isNotBlank() && it.expiresAt > System.currentTimeMillis()
    }

    private fun getCookies(): List<Cookie> = cookies ?: store.read().also { cookies = it }

    private fun persist(updated: List<Cookie>) {
        try {
            store.write(updated)
            cookies = updated
        } catch (_: Exception) {
            throw NeteaseError(NeteaseError.Kind.STORAGE)
        }
    }

    private data class Reply(val payload: JSONObject, val cookies: List<Cookie>, val generation: Long)

    private fun call(
        path: String, body: JSONObject, login: Boolean = false, host: HttpUrl = origin,
        expected: Long = session().generation, maxBytes: Long = 2L * 1024 * 1024,
    ): Reply {
        val url = host.resolve(path.replaceFirst("/api/", "/eapi/"))!!
        val (snapshot, atGeneration, anonymous) = synchronized(sessionLock) {
            checkSession(expected)
            val saved = if (login) emptyList() else getCookies()
            // A token on disk is not a verified account. While the account request is pending,
            // guest requests must neither borrow nor mutate the saved account cookies.
            val isolated = !login && path != "/api/w/nuser/account/get" && verified?.uid == null && hasToken(saved)
            Triple(if (isolated) emptyList() else saved, generation, isolated)
        }
        val now = System.currentTimeMillis()
        if (!login && snapshot.any { it.name == "MUSIC_U" } && !hasToken(snapshot)) {
            invalidate(atGeneration)
            throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        }
        val cookieValues = snapshot.filter { it.expiresAt > now && it.matches(url) }
            .associate { it.name to it.value }.toMutableMap()
        if (login) cookieValues.putAll(mapOf("os" to "pc", "appver" to "2.9.8"))
        val header = JSONObject()
        val defaults = mapOf(
            "osver" to "", "deviceId" to "", "appver" to "8.10.10", "versioncode" to "140",
            "mobilename" to "", "buildver" to (now / 1000).toString(), "resolution" to "1920x1080",
            "os" to "android", "channel" to "",
        )
        defaults.forEach { (name, value) -> header.put(name, cookieValues[name] ?: value) }
        header.put("__csrf", cookieValues["__csrf"] ?: JSONObject.NULL)
        header.put("requestId", "${now}_${Random.nextInt(1000).toString().padStart(4, '0')}")
        listOf("MUSIC_U", "MUSIC_A").forEach { name -> cookieValues[name]?.let { header.put(name, it) } }
        body.put("header", header.toString())
        val builder = Request.Builder().url(url).header("Referer", "https://music.163.com")
            .header("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:80.0) Gecko/20100101 Firefox/80.0")
            .post(FormBody.Builder().add("params", Eapi.encode(path, body.toString())).build())
        if (cookieValues.isNotEmpty()) builder.header("Cookie", cookieValues.entries.joinToString("; ") { "${it.key}=${it.value}" })
        try {
            client.newCall(builder.build()).execute().use { response ->
                if (response.code == 401 && !login && "MUSIC_U" in cookieValues && path == "/api/w/nuser/account/get") {
                    invalidate(atGeneration)
                    throw NeteaseError(NeteaseError.Kind.ACCOUNT, 401)
                }
                if (!response.isSuccessful) throw NeteaseError(NeteaseError.Kind.HTTP, response.code)
                val payload = try {
                    val source = response.body?.source() ?: error("Empty response")
                    require(!source.request(maxBytes + 1))
                    Eapi.decode(source.readByteArray())
                } catch (error: IOException) {
                    throw error
                } catch (_: Exception) {
                    throw NeteaseError(NeteaseError.Kind.PROTOCOL)
                }
                val code = payload.optInt("code", 0)
                checkSession(atGeneration)
                if (code != 200) {
                    val authError = code == 301 || code == 401 || (login && code == 502)
                    if (!login && authError && "MUSIC_U" in cookieValues) invalidate(atGeneration)
                    throw NeteaseError(if (authError) NeteaseError.Kind.ACCOUNT else NeteaseError.Kind.API, code)
                }
                val incoming = Cookie.parseAll(url, response.headers)
                if (!login && hasToken(snapshot) && incoming.any { it.name == "MUSIC_U" } &&
                    !hasToken(merge(snapshot, incoming))) {
                    invalidate(atGeneration)
                    throw NeteaseError(NeteaseError.Kind.ACCOUNT)
                }
                return synchronized(sessionLock) {
                    if (atGeneration != generation) throw NeteaseError(NeteaseError.Kind.ACCOUNT)
                    if (anonymous) return@synchronized Reply(payload, emptyList(), atGeneration)
                    val base = if (login) emptyList() else getCookies()
                    val merged = merge(base, incoming.filter { login || it.name != "MUSIC_U" || hasToken(base) })
                    if (!login && incoming.isNotEmpty() && merged != base) persist(merged)
                    Reply(payload, merged, atGeneration)
                }
            }
        } catch (error: NeteaseError) {
            if (error.kind != NeteaseError.Kind.STORAGE && error.kind != NeteaseError.Kind.ACCOUNT) {
                checkSession(atGeneration)
            }
            throw error
        } catch (_: IOException) {
            checkSession(atGeneration)
            throw NeteaseError(NeteaseError.Kind.NETWORK)
        }
    }

    private fun merge(base: List<Cookie>, update: List<Cookie>): List<Cookie> = (base + update)
        .associateBy { Triple(it.name, it.domain, it.path) }.values
        .filter { it.expiresAt > System.currentTimeMillis() }
}
