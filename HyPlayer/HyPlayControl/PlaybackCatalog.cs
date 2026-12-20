using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

// An API may return details and privileges in different orders or omit either. Never infer
// track identity from a response index. Preserve the source directory order, including holes.
internal static class PlaybackCatalog
{
    internal const int PageSize = 500;
    internal const int RadioPageSize = 100;

    internal static List<string> Directory(IEnumerable<string> ids)
    {
        var result = ids.Where(MusicAtlasId.IsValid).Distinct(StringComparer.Ordinal)
            .Take(PlaybackQueueSnapshot.Maximum + 1).ToList();
        if (result.Count > PlaybackQueueSnapshot.Maximum)
            throw new InvalidOperationException("歌曲数量超过可加载范围。");
        return result;
    }

    internal static List<T> Align<T>(IReadOnlyList<string> ids, IEnumerable<T> details,
        Func<T, string> id, IEnumerable<KeyValuePair<string, int>> permissions,
        Func<string, T> missing, Action<T, int, bool?> assign) where T : class
    {
        var live = new Dictionary<string, T>(StringComparer.Ordinal);
        var allowed = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var item in details)
        {
            if (item == null) continue;
            var key = id(item);
            if (MusicAtlasId.IsValid(key) && !live.ContainsKey(key)) live.Add(key, item);
        }
        foreach (var permission in permissions)
        {
            var key = permission.Key;
            if (!MusicAtlasId.IsValid(key)) continue;
            // Conflicting entries must not turn a rejection into approval.
            allowed[key] = permission.Value == 0 && (!allowed.TryGetValue(key, out var prior) || prior);
        }
        var result = new List<T>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            var key = ids[i];
            if (!MusicAtlasId.IsValid(key)) throw new InvalidOperationException("歌曲编号无效。");
            var row = live.TryGetValue(key, out var known) ? known : missing(key);
            if (row == null || id(row) != key) throw new InvalidOperationException("歌曲与目录不符。");
            assign(row, i, allowed.TryGetValue(key, out var ok) ? ok : (bool?)null);
            result.Add(row);
        }
        return result;
    }

    internal sealed class Page<T>
    {
        public T[] Items;
        public bool More;
    }

    internal static async Task<List<T>> RadioAsync<T>(Func<int, CancellationToken, Task<Page<T>>> fetch,
        Func<T, string> id, CancellationToken token) where T : class
    {
        var result = new List<T>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        for (var n = 0; n < PlaybackQueueSnapshot.Maximum / RadioPageSize; n++)
        {
            token.ThrowIfCancellationRequested();
            var page = await fetch(offset, token);
            token.ThrowIfCancellationRequested();
            if (page?.Items == null || page.Items.Length > RadioPageSize)
                throw new InvalidOperationException("电台节目分页无效。");
            var before = result.Count;
            foreach (var track in page.Items)
            {
                if (track == null) continue;
                var key = id(track);
                if (MusicAtlasId.IsValid(key) && seen.Add(key)) result.Add(track);
            }
            if (!page.More) return result;
            if (result.Count == before) throw new InvalidOperationException("电台没有返回新的节目。");
            // Offset is the number of source rows consumed, including omissions and duplicates.
            offset += page.Items.Length;
        }
        throw new InvalidOperationException("电台节目数量超过可加载范围。");
    }
}
