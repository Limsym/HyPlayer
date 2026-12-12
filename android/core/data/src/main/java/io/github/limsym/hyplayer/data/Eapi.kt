package io.github.limsym.hyplayer.data

import android.annotation.SuppressLint
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.spec.SecretKeySpec
import org.json.JSONObject

// Wire format from HyPlayer.NeteaseProvider at 742fbfad26319384f1a29b1d163a9a7f27045977.
internal object Eapi {
    private val key = SecretKeySpec("e82ckenh8dichen8".toByteArray(), "AES")
    private const val separator = "-36cd479b6b5-"

    fun encode(path: String, json: String): String {
        val digest = md5("nobody${path}use${json}md5forencrypt")
        val payload = "$path$separator$json$separator$digest"
        return crypt(Cipher.ENCRYPT_MODE, payload.toByteArray()).toHexString().uppercase()
    }

    fun decode(body: ByteArray): JSONObject {
        val plain = body.decodeToString().trimStart('\uFEFF', ' ', '\r', '\n', '\t')
        val json = if (plain.startsWith('{')) plain else crypt(Cipher.DECRYPT_MODE, body).decodeToString()
        return JSONObject(json)
    }

    fun md5(input: String): String =
        MessageDigest.getInstance("MD5").digest(input.toByteArray()).toHexString()

    // ECB is mandated by the upstream wire format. Session storage uses AES-GCM.
    @SuppressLint("GetInstance")
    private fun crypt(mode: Int, input: ByteArray): ByteArray =
        Cipher.getInstance("AES/ECB/PKCS5Padding").apply { init(mode, key) }.doFinal(input)
}
