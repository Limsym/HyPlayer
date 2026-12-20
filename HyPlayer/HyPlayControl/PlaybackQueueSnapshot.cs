using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Data.Json;
using HyPlayer.Pages;
using static HyPlayer.Pages.MusicAtlasTrack;

namespace HyPlayer.HyPlayControl;

// An online queue has two orders. Slots belong to the original selection. Shuffle lists contain slots,
// never provider IDs. A cursor can only be applied to the exact revision and slot that produced it.
internal sealed class PlaybackQueueSnapshot
{
    internal const int Maximum = 30000;
    internal const int BasicLimit = 100;
    private const long MaximumMs = 7L * 24 * 60 * 60 * 1000;
    internal string Owner { get; private set; }
    internal string Origin { get; private set; }
    internal string Revision { get; private set; }
    internal string[] Ids { get; private set; }
    internal int[] Shuffle { get; private set; }
    internal int Index { get; private set; }
    internal long PositionMs { get; private set; }
    internal int FirstSlot { get; private set; }
    internal bool RequiresRewrite { get; private set; }
    private readonly Dictionary<string, MusicAtlasTrack> _songs = new(StringComparer.Ordinal);
    internal MusicAtlasTrack Find(string id) => _songs.TryGetValue(id, out var row) ? row : null;

    internal static bool ValidOwner(string owner) => owner == "guest" || MusicAtlasId.IsValid(owner);
    internal static bool Permutation(int[] order, int count)
    {
        if (order == null || order.Length != count) return false;
        var seen = new bool[count];
        foreach (var slot in order)
        {
            if (slot < 0 || slot >= count || seen[slot]) return false;
            seen[slot] = true;
        }
        return true;
    }

    internal static PlaybackQueueSnapshot Create(string owner, string origin, IList<string> ids,
        IEnumerable<MusicAtlasTrack> songs, int[] order, int index, long positionMs, bool advanced)
    {
        if (!ValidOwner(owner) || (origin != "atlas" && origin != "online") ||
            ids == null || ids.Count == 0 || ids.Count > Maximum || index < 0 || index >= ids.Count ||
            ids.Any(id => !MusicAtlasId.IsValid(id)) || (origin == "atlas" && ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) ||
            (order != null && order.Length != 0 && !Permutation(order, ids.Count)))
            throw new InvalidOperationException("播放队列无效。");
        var size = advanced ? ids.Count : Math.Min(BasicLimit, ids.Count);
        // Respect the 100-song setting while keeping the actual current item even beyond slot 100.
        var first = Math.Min(Math.Max(0, index - size / 2), ids.Count - size);
        var result = new PlaybackQueueSnapshot
        {
            Owner = owner, Origin = origin, Revision = Guid.NewGuid().ToString("N"),
            Ids = ids.Skip(first).Take(size).ToArray(), FirstSlot = first, Index = index - first,
            Shuffle = (order ?? Array.Empty<int>()).Where(i => i >= first && i < first + size).Select(i => i - first).ToArray()
        };
        var members = new HashSet<string>(result.Ids, StringComparer.Ordinal);
        foreach (var song in songs ?? Array.Empty<MusicAtlasTrack>())
            if (song != null && song.Valid && members.Contains(song.Id)) result._songs[song.Id] = song;
        result.PositionMs = result.Position(result.Index, positionMs);
        return result;
    }

    private long Position(int slot, long milliseconds)
    {
        if (milliseconds < 0 || milliseconds > MaximumMs) return 0;
        var song = Find(Ids[slot]);
        if (song != null && song.Duration > 0 && milliseconds >= song.Duration) return 0;
        return milliseconds;
    }

    private static int Slot(IJsonValue number)
    {
        var value = number.GetNumber();
        if (value < 0 || value >= Maximum || value != Math.Truncate(value)) throw new InvalidOperationException("曲目位置无效。");
        return (int)value;
    }

    private static JsonValue N(long n) => JsonValue.CreateNumberValue(n);

    internal JsonObject Cursor(int slot, string id, long positionMs)
    {
        if (slot < 0 || slot >= Ids.Length || Ids[slot] != id) throw new InvalidOperationException("当前歌曲不在已保存的队列中。");
        return new JsonObject
        {
            ["version"] = N(1), ["owner"] = S(Owner), ["revision"] = S(Revision),
            ["index"] = N(slot), ["id"] = S(id), ["positionMs"] = N(Position(slot, positionMs))
        };
    }

    internal string Encode()
    {
        var ids = new JsonArray();
        var order = new JsonArray();
        var rows = new JsonArray();
        foreach (var id in Ids) ids.Add(S(id));
        foreach (var slot in Shuffle) order.Add(N(slot));
        foreach (var song in _songs.Values) rows.Add(song.ToJson());
        var root = Cursor(Index, Ids[Index], PositionMs);
        root["origin"] = S(Origin);
        root["ids"] = ids;
        root["shuffle"] = order;
        root["songs"] = rows;
        return root.Stringify();
    }

    private bool ApplyCursor(JsonObject value)
    {
        if (value.GetNamedNumber("version") != 1 || value.GetNamedString("owner") != Owner ||
            value.GetNamedString("revision") != Revision) return false;
        var index = Slot(value["index"]);
        if (index >= Ids.Length || value.GetNamedString("id") != Ids[index]) return false;
        var time = value.GetNamedNumber("positionMs");
        if (time < 0 || time > MaximumMs || time != Math.Truncate(time)) return false;
        Index = index;
        PositionMs = Position(index, (long)time);
        return true;
    }

    internal static PlaybackQueueSnapshot Decode(string owner, string text, string cursor, bool advanced)
    {
        var root = JsonObject.Parse(text);
        var revision = root.GetNamedString("revision");
        if (!ValidOwner(owner) || root.GetNamedString("owner") != owner ||
            root.GetNamedNumber("version") != 1 || !Guid.TryParseExact(revision, "N", out _))
            throw new InvalidOperationException("此播放队列不适用于当前账号。");
        var keys = root.GetNamedArray("ids");
        var rows = root.GetNamedArray("songs");
        var ordering = root.GetNamedArray("shuffle");
        if (keys.Count > Maximum || rows.Count > Maximum || ordering.Count > Maximum)
            throw new InvalidOperationException("播放队列过长。");
        var ids = keys.Select(v => v.GetString()).ToArray();
        var order = ordering.Select(Slot).ToArray();
        var songs = new List<MusicAtlasTrack>();
        foreach (var value in rows)
        {
            try { songs.Add(MusicAtlasTrack.Read(value.GetObject())); }
            catch (Exception) { /* The position and identity of a missing row remain known. */ }
        }
        var snapshot = Create(owner, root.GetNamedString("origin"), ids, songs, order, Slot(root["index"]), 0, true);
        snapshot.Revision = revision;
        if (!snapshot.ApplyCursor(root)) throw new InvalidOperationException("播放位置与歌曲不匹配。");
        try
        {
            if (!string.IsNullOrEmpty(cursor)) snapshot.ApplyCursor(JsonObject.Parse(cursor));
        }
        catch (Exception) { /* Keep the cursor stored with the last complete queue. */ }
        if (!advanced && ids.Length > BasicLimit)
        {
            var smaller = Create(owner, snapshot.Origin, ids, songs, order, snapshot.Index, snapshot.PositionMs, false);
            smaller.RequiresRewrite = true;
            return smaller;
        }
        return snapshot;
    }
}
