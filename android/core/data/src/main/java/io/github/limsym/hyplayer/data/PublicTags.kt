package io.github.limsym.hyplayer.data

import java.io.IOException
import java.util.concurrent.TimeUnit
import okhttp3.CookieJar
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject

enum class TagStatus { PENDING, READY, EMPTY, FAILED }

data class SongTags(
    val styles: List<String> = emptyList(),
    val moods: List<String> = emptyList(),
    val checkedAt: Long = 0,
    val failedAt: Long = 0,
    val version: Int = FORMAT,
) {
    companion object { const val FORMAT = 1 }

    val status: TagStatus get() = when {
        failedAt > 0 -> TagStatus.FAILED
        checkedAt <= 0 -> TagStatus.PENDING
        styles.isEmpty() && moods.isEmpty() -> TagStatus.EMPTY
        else -> TagStatus.READY
    }

    fun shouldFetch(now: Long, retryFailures: Boolean = false): Boolean = when {
        failedAt > 0 -> retryFailures || now - failedAt !in 0 until TimeUnit.MINUTES.toMillis(15)
        version != FORMAT || checkedAt <= 0 -> true
        else -> now - checkedAt !in 0 until TimeUnit.DAYS.toMillis(30)
    }
}

/** Public metadata has its own connection policy. Never pass the account provider or its Cookie header. */
class PublicTags internal constructor(private val endpoint: HttpUrl) {
    constructor() : this("https://music.163.com/api/song/play/about/block/page".toHttpUrl())

    private val client = OkHttpClient.Builder().cookieJar(CookieJar.NO_COOKIES)
        .connectTimeout(6, TimeUnit.SECONDS).callTimeout(12, TimeUnit.SECONDS)
        .followRedirects(false).retryOnConnectionFailure(false).build()
    private val requests = InFlight<String, SongTags>()

    fun fetch(id: String): SongTags {
        require(validId(id))
        return requests.join(id) {
            val url = endpoint.newBuilder().addQueryParameter("songId", id).build()
            try {
                client.newCall(Request.Builder().url(url).build()).execute().use { response ->
                    if (!response.isSuccessful) throw NeteaseError(NeteaseError.Kind.HTTP, response.code)
                    val source = response.body?.source() ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
                    if (source.request(2_097_153)) throw NeteaseError(NeteaseError.Kind.PROTOCOL)
                    parse(JSONObject(source.readUtf8()), System.currentTimeMillis())
                }
            } catch (error: NeteaseError) {
                throw error
            } catch (_: IOException) {
                throw NeteaseError(NeteaseError.Kind.NETWORK)
            } catch (_: Exception) {
                throw NeteaseError(NeteaseError.Kind.PROTOCOL)
            }
        }
    }

    companion object {
        private val allowedMoods = setOf("放松", "治愈", "悲伤", "平静", "活力", "思念", "浪漫", "孤独",
            "欢快", "苦情", "狂欢", "热血励志", "自信", "抑郁", "甜蜜")

        internal fun parse(root: JSONObject, checkedAt: Long): SongTags {
            val code = root.optInt("code")
            if (code != 200) throw NeteaseError(NeteaseError.Kind.API, code)
            val blocks = root.optJSONObject("data")?.optJSONArray("blocks")
                ?: throw NeteaseError(NeteaseError.Kind.PROTOCOL)
            val styles = linkedSetOf<String>()
            val moods = linkedSetOf<String>()
            for (block in blocks.objects()) {
                if (block.text("code") != "SONG_PLAY_ABOUT_SONG_BASIC") continue
                for (creative in block.optJSONArray("creatives")?.objects().orEmpty()) {
                    val kind = creative.text("creativeType")
                    if (kind != "songTag" && kind != "songBizTag") continue
                    for (resource in creative.optJSONArray("resources")?.objects().orEmpty()) {
                        val title = resource.optJSONObject("uiElement")?.optJSONObject("mainTitle")
                            ?.text("title")?.takeIf { it.length in 1..120 } ?: continue
                        if (kind == "songTag") styles.add(title)
                        else if (title in allowedMoods) moods.add(title)
                    }
                }
            }
            return SongTags(styles.toList(), moods.toList(), checkedAt)
        }
    }
}
