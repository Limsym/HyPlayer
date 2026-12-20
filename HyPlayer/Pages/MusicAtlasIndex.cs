using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HyPlayer.Pages;

internal static class MusicAtlasId
{
    public static bool IsValid(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
        value > 0 && id == value.ToString(CultureInfo.InvariantCulture);
}

// A detail page is sparse: the index determines membership and order, even when a response is reversed.
// Refreshing a stale entry retains its last readable details until a replacement actually arrives.
internal sealed class MusicAtlasIndex<T> where T : class
{
    private readonly Dictionary<string, T> _known = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pending;
    private readonly string[] _ids;
    private readonly Func<T, string> _id;
    public int Count => _ids.Length;
    public string[] Ids => (string[])_ids.Clone();
    public T Find(string key) => _known.TryGetValue(key, out var item) ? item : null;
    public int Known => _known.Count;
    public int Missing => _pending.Count;
    public string[] Pending => _ids.Where(_pending.Contains).ToArray();
    public List<T> Ordered => _ids.Where(_known.ContainsKey).Select(x => _known[x]).ToList();

    public MusicAtlasIndex(IList<string> ids, int advertisedCount, IEnumerable<T> previous, bool fresh,
        IEnumerable<string> stale, Func<T, string> id)
    {
        if (ids == null || advertisedCount < 0 || ids.Count > 30000 || ids.Count < advertisedCount || ids.Any(x => !MusicAtlasId.IsValid(x)))
            throw new InvalidOperationException("歌单目录未取全，请重试。已保留此前的缓存。");
        _id = id;
        _ids = ids.Distinct(StringComparer.Ordinal).ToArray();
        _pending = new HashSet<string>(_ids, StringComparer.Ordinal);
        var needsRefresh = new HashSet<string>(stale ?? Array.Empty<string>(), StringComparer.Ordinal);
        foreach (var item in previous ?? Array.Empty<T>())
        {
            if (item == null) continue;
            var key = _id(item);
            if (!_pending.Contains(key)) continue;
            _known[key] = item;
            if (fresh && !needsRefresh.Contains(key)) _pending.Remove(key);
        }
    }

    public string[] Merge(IEnumerable<string> requested, IEnumerable<T> received)
    {
        var changed = new List<string>();
        var allowed = new HashSet<string>(requested, StringComparer.Ordinal);
        foreach (var item in received ?? Array.Empty<T>())
        {
            if (item == null) continue;
            var key = _id(item);
            if (key == null || !allowed.Contains(key) || !_pending.Remove(key)) continue;
            _known[key] = item;
            changed.Add(key);
        }
        return changed.ToArray();
    }
}

internal static class MusicAtlasSelection
{
    public static void Validate(string expected, string token, IList<string> ids, string first, ICollection<string> known)
    {
        if (string.IsNullOrEmpty(expected) || expected != token)
            throw new InvalidOperationException("歌单已更新，请重新选择。");
        if (ids == null || ids.Count == 0 || ids.Count > known.Count)
            throw new InvalidOperationException("请选择当前歌单中的歌曲。");
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (id == null || !known.Contains(id) || !unique.Add(id))
                throw new InvalidOperationException("播放列表含重复或无效的歌曲。");
        }
        if (!unique.Contains(first)) throw new InvalidOperationException("起始歌曲不在所选分类中。");
    }
}
