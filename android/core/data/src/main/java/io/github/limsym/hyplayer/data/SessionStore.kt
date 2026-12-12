package io.github.limsym.hyplayer.data

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import java.io.File
import java.io.IOException
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import org.json.JSONArray
import okhttp3.Cookie
import okhttp3.HttpUrl

internal interface SessionStore {
    fun read(): List<Cookie>
    fun write(cookies: List<Cookie>)
}

internal class KeystoreSessionStore(context: Context, private val origin: HttpUrl) : SessionStore {
    private val file = AtomicFile(File(context.noBackupFilesDir, "netease-session-v1"))
    private val keys = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
    private val alias = "hyplayer-netease-session-v1"

    override fun read(): List<Cookie> {
        if (!file.baseFile.exists()) return emptyList()
        return try {
            val bytes = file.readFully()
            val ivSize = bytes[0].toInt()
            require(ivSize == 12 && bytes.size > ivSize + 16)
            val key = keys.getKey(alias, null) as? SecretKey ?: throw IOException("Session key unavailable")
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, bytes, 1, ivSize))
            val data = JSONArray(cipher.doFinal(bytes, ivSize + 1, bytes.size - ivSize - 1).decodeToString())
            (0 until data.length()).mapNotNull { index ->
                val entry = data.getJSONArray(index)
                // Cookie.toString includes persistent expiry. Session cookies keep their session semantics.
                Cookie.parse(origin, entry.getString(0))?.let { cookie ->
                    if (entry.getBoolean(1)) cookie else Cookie.Builder()
                        .name(cookie.name).value(cookie.value).path(cookie.path)
                        .apply {
                            if (cookie.hostOnly) hostOnlyDomain(cookie.domain) else domain(cookie.domain)
                            if (cookie.secure) secure()
                            if (cookie.httpOnly) httpOnly()
                        }.build()
                }
            }
        } catch (_: Exception) {
            file.delete()
            emptyList()
        }
    }

    override fun write(cookies: List<Cookie>) {
        if (cookies.isEmpty()) {
            file.delete()
            return
        }
        val key = keys.getKey(alias, null) as? SecretKey ?: KeyGenerator
            .getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
            .apply {
                init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
            }.generateKey()
        val data = JSONArray()
        cookies.forEach { data.put(JSONArray().put(it.toString()).put(it.persistent)) }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key)
        val output = file.startWrite()
        try {
            output.write(cipher.iv.size)
            output.write(cipher.iv)
            output.write(cipher.doFinal(data.toString().toByteArray()))
            file.finishWrite(output)
        } catch (error: Exception) {
            file.failWrite(output)
            throw error
        }
    }
}
