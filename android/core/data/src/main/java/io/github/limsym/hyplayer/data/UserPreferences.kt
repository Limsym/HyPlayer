package io.github.limsym.hyplayer.data

import android.content.Context
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import java.io.IOException
import kotlinx.coroutines.flow.catch
import kotlinx.coroutines.flow.map

private val Context.preferences by preferencesDataStore(name = "player")
enum class Appearance { SYSTEM, LIGHT, DARK }

data class Preferences(val appearance: Appearance = Appearance.SYSTEM, val quality: String = "standard")

class UserPreferences(context: Context) {
    private val store = context.applicationContext.preferences
    private val theme = stringPreferencesKey("appearance")
    private val quality = stringPreferencesKey("quality")
    private val levels = setOf("standard", "higher", "exhigh", "lossless")

    val values = store.data.map { prefs ->
        Preferences(Appearance.entries.firstOrNull { it.name == prefs[theme] } ?: Appearance.SYSTEM,
            prefs[quality]?.takeIf(levels::contains) ?: "standard")
    }.catch { if (it is IOException) emit(Preferences()) else throw it }

    suspend fun setAppearance(value: Appearance) {
        store.edit { it[theme] = value.name }
    }

    suspend fun setQuality(value: String) {
        require(value in levels)
        store.edit { it[quality] = value }
    }
}
