using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using static HyPlayer.Pages.MusicAtlasTrack;

namespace HyPlayer.Pages;

internal sealed class MusicAtlasPlaylistCache
{
    internal const int Limit = 32 * 1024 * 1024;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly StorageFolder _folder;
    internal MusicAtlasPlaylistCache(StorageFolder folder = null) => _folder = folder ?? ApplicationData.Current.LocalFolder;

    internal sealed class Entry
    {
        public List<MusicAtlasTrack> Songs = new();
        public string[] Ids = Array.Empty<string>();
        public string[] Pending = Array.Empty<string>();
        public bool Legacy;
        public bool VersionTwo;
        public DateTimeOffset SavedAt;
        public bool Fresh
        {
            get
            {
                var age = DateTimeOffset.UtcNow - SavedAt;
                return !Legacy && age >= TimeSpan.Zero && age < TimeSpan.FromDays(7);
            }
        }
    }

    internal static string Name(string id, string owner = null)
    {
        if (!MusicAtlasId.IsValid(id) || (owner != null && owner != "guest" && !MusicAtlasId.IsValid(owner)))
            throw new ArgumentException("无效的歌单或账号。");
        return "music-atlas-playlist-" + (owner == null ? "" : owner + "-") + id + ".json";
    }

    private static JsonArray Values(IEnumerable<string> ids)
    {
        var array = new JsonArray();
        foreach (var id in ids) array.Add(S(id));
        return array;
    }

    private static Entry Decode(string text, string id, string owner, bool legacy)
    {
        var root = JsonObject.Parse(text);
        var version = root.GetNamedNumber("version", 0);
        if (version != 1 && version != 2) return new Entry();
        if (version == 2 && (legacy || root.GetNamedString("owner") != owner || root.GetNamedString("playlistId") != id))
            return new Entry();
        var songs = new Dictionary<string, MusicAtlasTrack>(StringComparer.Ordinal);
        var order = new List<string>();
        var rows = root.GetNamedArray("songs");
        if (rows.Count > 30000) return new Entry();
        foreach (var row in rows)
        {
            try
            {
                var song = MusicAtlasTrack.Read(row.GetObject());
                if ((legacy && song.Cloud) || songs.ContainsKey(song.Id)) continue;
                songs[song.Id] = song;
                order.Add(song.Id);
            }
            catch (Exception) { /* One malformed row becomes pending, other rows survive. */ }
        }
        // Version 1 only preserved known songs. Never invent positions for gaps in such files.
        var ids = version == 2 ? root.GetNamedArray("ids").Select(v => v.GetString()).ToArray() : order.ToArray();
        if (ids.Length > 30000 || ids.Any(x => !MusicAtlasId.IsValid(x)) ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) return new Entry();

        var pending = new HashSet<string>(root.GetNamedArray("pending", new JsonArray()).Select(v => v.GetString()), StringComparer.Ordinal);
        var timestamp = DateTimeOffset.TryParse(root.GetNamedString("savedAt", ""), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var value) && value <= DateTimeOffset.UtcNow ? value : DateTimeOffset.MinValue;
        return new Entry
        {
            Ids = ids,
            Songs = ids.Where(songs.ContainsKey).Select(x => songs[x]).ToList(),
            Pending = ids.Where(x => pending.Contains(x) || !songs.ContainsKey(x)).ToArray(),
            Legacy = legacy, VersionTwo = version == 2, SavedAt = timestamp
        };
    }

    public async Task<Entry> ReadAsync(string id, string owner)
    {
        if (owner == null) return new Entry();
        try
        {
            var file = await _folder.TryGetItemAsync(Name(id, owner)) as StorageFile;
            var legacy = file == null;
            // Only a successful live index can authorize reuse of unscoped, public v1 rows.
            file ??= await _folder.TryGetItemAsync(Name(id)) as StorageFile;
            if (file == null) return new Entry();
            var text = await MusicAtlasFiles.ReadTextAsync(file, Limit);
            return await Task.Run(() => Decode(text, id, owner, legacy));
        }
        catch { return new Entry(); }
    }

    private static string Encode(string id, string owner, string[] ids, List<MusicAtlasTrack> songs,
        string[] pending, DateTimeOffset savedAt)
    {
        var array = new JsonArray();
        foreach (var song in songs) array.Add(song.ToJson());
        var root = new JsonObject
        {
            ["version"] = JsonValue.CreateNumberValue(2), ["owner"] = S(owner), ["playlistId"] = S(id),
            ["savedAt"] = S(savedAt.ToString("O", CultureInfo.InvariantCulture)),
            ["ids"] = Values(ids), ["songs"] = array, ["pending"] = Values(pending)
        };
        return root.Stringify();
    }

    public async Task<bool> SaveAsync(string id, string owner, MusicAtlasIndex<MusicAtlasTrack> index, DateTimeOffset checkedAt)
    {
        if (owner == null || index == null) return false;
        await Gate.WaitAsync();
        try
        {
            var name = Name(id, owner);
            // Freeze the membership separately from readable details, including all holes and stale rows.
            var ids = index.Ids;
            var ordered = index.Ordered;
            var pending = index.Pending;
            var json = await Task.Run(() => Encode(id, owner, ids, ordered, pending, checkedAt));
            await MusicAtlasFiles.ReplaceAsync(_folder, name, json, Limit);
            return true;
        }
        catch { return false; }
        finally { Gate.Release(); }
    }
}
