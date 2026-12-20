package io.github.limsym.hyplayer.data

import android.content.Context
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.Transaction
import kotlinx.coroutines.flow.Flow
import org.json.JSONArray

// Only public tags are shared across accounts. Local SAF documents never enter the online library.
@Entity(tableName = "directories", primaryKeys = ["owner", "id"])
internal data class DirectoryEntity(
    val owner: String, val id: String, val ordinal: Int, val name: String, val count: Int,
    val creatorId: String?, val cover: String?, val specialType: Int, val updatedAt: Long,
) {
    fun model() = Playlist(id, name, count, creatorId, cover, specialType, updatedAt)
    companion object {
        fun of(owner: String, at: Int, item: Playlist) = DirectoryEntity(owner, item.id, at, item.name,
            item.count, item.creatorId, item.cover, item.specialType, item.updatedAt)
    }
}

@Entity(tableName = "playlists", primaryKeys = ["owner", "id"])
internal data class IndexEntity(
    val owner: String, val id: String, val name: String, val count: Int,
    val creatorId: String?, val cover: String?, val specialType: Int, val updatedAt: Long,
    val ids: String, val fetchedAt: Long,
) {
    fun model(): PlaylistIndex {
        val ordered = decodeArray(ids)
        require(ordered.size <= 30_000 && ordered.all(::validId))
        return PlaylistIndex(Playlist(id, name, count, creatorId, cover, specialType, updatedAt), ordered, emptyList())
    }

    companion object {
        fun of(owner: String, value: PlaylistIndex) = with(value.playlist) {
            IndexEntity(owner, id, name, count, creatorId, cover, specialType, updatedAt, JSONArray(value.ids).toString(),
                System.currentTimeMillis())
        }
    }
}

@Entity(tableName = "songs", primaryKeys = ["owner", "id"])
internal data class SongEntity(
    val owner: String, val id: String, val title: String, val artist: String, val album: String,
    val cover: String?, val durationMs: Long, val fetchedAt: Long,
) {
    fun model() = Song(id, title, artist, album, cover, durationMs)
    companion object {
        fun of(owner: String, song: Song) = with(song) {
            SongEntity(owner, id, title, artist, album, cover, durationMs, System.currentTimeMillis())
        }
    }
}

@Entity(tableName = "song_tags", primaryKeys = ["id"])
internal data class TagEntity(
    val id: String, val styles: String, val moods: String, val checkedAt: Long, val failedAt: Long, val version: Int,
) {
    fun model() = SongTags(decodeArray(styles), decodeArray(moods), checkedAt, failedAt, version)
    companion object {
        fun of(id: String, tags: SongTags) = TagEntity(id, JSONArray(tags.styles).toString(),
            JSONArray(tags.moods).toString(), tags.checkedAt, tags.failedAt, tags.version)
    }
}

@Entity(tableName = "lyrics", primaryKeys = ["owner", "id"])
internal data class LyricsEntity(
    val owner: String, val id: String, val original: String, val translation: String,
    val instrumental: Boolean, val fetchedAt: Long,
)

@Entity(tableName = "recent", primaryKeys = ["owner", "id"])
internal data class RecentEntity(
    val owner: String, val id: String, val title: String, val artist: String, val album: String,
    val cover: String?, val durationMs: Long, val playedAt: Long,
) {
    fun model() = Song(id, title, artist, album, cover, durationMs)
}

private fun decodeArray(text: String) = JSONArray(text).let { array -> List(array.length()) { array.getString(it) } }

@Dao
internal abstract class LibraryDao {
    @Query("SELECT * FROM directories WHERE owner = :owner ORDER BY ordinal")
    abstract fun directory(owner: String): List<DirectoryEntity>

    @Query("DELETE FROM directories WHERE owner = :owner")
    abstract fun clearDirectory(owner: String)

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    abstract fun putDirectory(entries: List<DirectoryEntity>)

    @Transaction
    open fun replaceDirectory(owner: String, entries: List<DirectoryEntity>) {
        clearDirectory(owner)
        putDirectory(entries)
    }

    @Query("SELECT * FROM playlists WHERE owner = :owner AND id = :id")
    abstract fun index(owner: String, id: String): IndexEntity?

    @Query("SELECT * FROM playlists WHERE owner = :owner ORDER BY fetchedAt DESC LIMIT 12")
    abstract fun opened(owner: String): List<IndexEntity>

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    abstract fun putIndex(index: IndexEntity)

    @Query("SELECT * FROM songs WHERE owner = :owner AND id IN (:ids)")
    abstract fun songs(owner: String, ids: List<String>): List<SongEntity>

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    abstract fun putSongs(songs: List<SongEntity>)

    @Query("SELECT * FROM song_tags WHERE id IN (:ids)")
    abstract fun tags(ids: List<String>): List<TagEntity>

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    abstract fun putTags(entries: List<TagEntity>)

    @Query("SELECT * FROM lyrics WHERE owner = :owner AND id = :id")
    abstract fun lyrics(owner: String, id: String): LyricsEntity?

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    abstract fun putLyrics(entry: LyricsEntity)

    @Query("SELECT * FROM recent WHERE owner = :owner ORDER BY playedAt DESC LIMIT 200")
    abstract fun recent(owner: String): List<RecentEntity>

    @Query("SELECT * FROM recent WHERE owner = :owner ORDER BY playedAt DESC LIMIT 200")
    abstract fun observeRecent(owner: String): Flow<List<RecentEntity>>

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    abstract fun putRecent(song: RecentEntity)

    @Query("DELETE FROM recent WHERE owner = :owner AND id NOT IN (SELECT id FROM recent WHERE owner = :owner ORDER BY playedAt DESC LIMIT 200)")
    abstract fun pruneRecent(owner: String)

    @Transaction
    open fun recordPlayed(song: RecentEntity) {
        putRecent(song)
        pruneRecent(song.owner)
    }

    @Query("DELETE FROM recent WHERE owner = :owner")
    abstract fun clearRecent(owner: String)

    @Query("DELETE FROM playlists WHERE owner = :owner")
    abstract fun clearIndexes(owner: String)

    @Query("DELETE FROM songs WHERE owner = :owner")
    abstract fun clearSongs(owner: String)

    @Query("DELETE FROM song_tags")
    abstract fun clearTags()

    @Query("DELETE FROM lyrics WHERE owner = :owner")
    abstract fun clearLyrics(owner: String)

    @Transaction
    open fun clearMetadata(owner: String) {
        clearDirectory(owner)
        clearIndexes(owner)
        clearSongs(owner)
        clearLyrics(owner)
        clearTags()
    }
}

@Database(
    entities = [DirectoryEntity::class, IndexEntity::class, SongEntity::class, TagEntity::class,
        LyricsEntity::class, RecentEntity::class],
    version = 1, exportSchema = true,
)
internal abstract class LibraryDatabase : RoomDatabase() {
    abstract fun library(): LibraryDao

    companion object {
        @Volatile private var instance: LibraryDatabase? = null
        fun get(context: Context): LibraryDatabase = instance ?: synchronized(this) {
            instance ?: Room.databaseBuilder(context.applicationContext, LibraryDatabase::class.java, "hyplayer-library")
                .build().also { instance = it }
        }
    }
}
