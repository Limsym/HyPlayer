package io.github.limsym.hyplayer.data

import android.content.Context
import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlin.random.Random
import okhttp3.Cookie
import okhttp3.FormBody
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject

class NeteaseError(val kind: Kind, val code: Int? = null) : IOException("${kind.name}${code?.let { " ($it)" }.orEmpty()}") {
    enum class Kind { NETWORK, HTTP, PROTOCOL, ACCOUNT, API, NOT_AVAILABLE, TRIAL, INSECURE_SOURCE, STORAGE }
}

data class Song(val id: String, val title: String, val artist: String)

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

    fun login(phone: String, countryCode: String, password: String): String {
        val request = JSONObject().put("phone", phone).put("countrycode", countryCode)
            .put("password", Eapi.md5(password)).put("rememberLogin", true)
        val reply = call("/api/w/login/cellphone", request, login = true)
        val profile = accountName(reply.payload)
        if (reply.cookies.none { it.name == "MUSIC_U" && it.expiresAt > System.currentTimeMillis() }) {
            throw NeteaseError(NeteaseError.Kind.ACCOUNT)
        }
        synchronized(sessionLock) {
            if (reply.generation != generation) throw NeteaseError(NeteaseError.Kind.ACCOUNT)
            persist(reply.cookies)
            generation++
        }
        return profile
    }

    fun account(): String? {
        val hasSession = synchronized(sessionLock) {
            getCookies().any { it.name == "MUSIC_U" && it.expiresAt > System.currentTimeMillis() }
        }
        if (!hasSession) return null
        return accountName(call("/api/w/nuser/account/get", JSONObject()).payload)
    }

    fun logout() = synchronized(sessionLock) {
        persist(emptyList())
        generation++
    }

    fun songs(ids: List<String>): List<Song> {
        require(ids.isNotEmpty() && ids.size <= 30 && ids.all(::validSongId))
        // The reference provider encodes the validated ID list as a nested string.
        val items = ids.joinToString(separator = ",", prefix = "[", postfix = "]") { "{\"id\":'$it'}" }
        val result = call("/api/v3/song/detail", JSONObject().put("c", items)).payload
        val array = result.optJSONArray("songs") ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val byId = (0 until array.length()).mapNotNull(array::optJSONObject).associateBy { it.optString("id") }
        return ids.map { id ->
            val song = byId[id] ?: throw NeteaseError(NeteaseError.Kind.NOT_AVAILABLE)
            val artists = song.optJSONArray("ar") ?: JSONArray()
            val credits = (0 until artists.length()).mapNotNull { index ->
                artists.optJSONObject(index)?.optString("name")?.takeIf(String::isNotBlank)
            }
            Song(id, song.optString("name", id), credits.joinToString(" / "))
        }
    }

    fun resolve(id: String): String {
        require(validSongId(id))
        val request = JSONObject().put("ids", "[$id]").put("level", "standard")
            .put("encodeType", "flac").put("immerseType", "c51")
        val response = call("/api/song/enhance/player/url/v1", request)
        val entries = response.payload.optJSONArray("data") ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
        val song = (0 until entries.length()).firstNotNullOfOrNull { index ->
            entries.optJSONObject(index)?.takeIf { it.optString("id") == id }
        } ?: throw NeteaseError(NeteaseError.Kind.NOT_AVAILABLE)
        if (!song.isNull("freeTrialInfo")) throw NeteaseError(NeteaseError.Kind.TRIAL)
        val code = song.optInt("code", 0)
        if (code != 200 || song.isNull("url")) throw NeteaseError(NeteaseError.Kind.NOT_AVAILABLE, code)
        val url = song.optString("url").toHttpUrlOrNull() ?: throw NeteaseError(NeteaseError.Kind.NOT_AVAILABLE)
        if (!url.isHttps || url.username.isNotEmpty() || url.password.isNotEmpty()) {
            throw NeteaseError(NeteaseError.Kind.INSECURE_SOURCE)
        }
        return url.toString()
    }

    private fun accountName(payload: JSONObject): String = payload.optJSONObject("profile")
        ?.optString("nickname")?.takeIf(String::isNotBlank) ?: throw NeteaseError(NeteaseError.Kind.ACCOUNT)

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

    private fun call(path: String, body: JSONObject, login: Boolean = false): Reply {
        val url = origin.resolve(path.replaceFirst("/api/", "/eapi/"))!!
        val (snapshot, atGeneration) = synchronized(sessionLock) {
            (if (login) emptyList() else getCookies()) to generation
        }
        val now = System.currentTimeMillis()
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
                if (!response.isSuccessful) throw NeteaseError(NeteaseError.Kind.HTTP, response.code)
                val payload = try {
                    val source = response.body?.source() ?: error("Empty response")
                    require(!source.request(2L * 1024 * 1024 + 1))
                    Eapi.decode(source.readByteArray())
                } catch (error: IOException) {
                    throw error
                } catch (_: Exception) {
                    throw NeteaseError(NeteaseError.Kind.PROTOCOL)
                }
                val code = payload.optInt("code", 0)
                if (code != 200) throw NeteaseError(
                    if (code in setOf(301, 401, 502)) NeteaseError.Kind.ACCOUNT else NeteaseError.Kind.API, code,
                )
                val incoming = Cookie.parseAll(url, response.headers)
                return synchronized(sessionLock) {
                    if (atGeneration != generation) throw NeteaseError(NeteaseError.Kind.ACCOUNT)
                    val base = if (login) emptyList() else getCookies()
                    val merged = merge(base, incoming)
                    if (!login && incoming.isNotEmpty() && merged != base) persist(merged)
                    Reply(payload, merged, atGeneration)
                }
            }
        } catch (error: NeteaseError) {
            throw error
        } catch (_: IOException) {
            throw NeteaseError(NeteaseError.Kind.NETWORK)
        }
    }

    private fun merge(base: List<Cookie>, update: List<Cookie>): List<Cookie> = (base + update)
        .associateBy { Triple(it.name, it.domain, it.path) }.values
        .filter { it.expiresAt > System.currentTimeMillis() }
}

private fun validSongId(id: String): Boolean =
    id.isNotEmpty() && id.all { it in '0'..'9' } && id.toLongOrNull()?.let { it > 0 && it.toString() == id } == true
