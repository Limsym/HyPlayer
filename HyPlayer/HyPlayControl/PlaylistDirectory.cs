using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

internal static class PlaylistDirectory
{
    internal const int PageSize = 100;

    internal enum Role { Unknown, Created, Saved, Favorites }
    internal enum Command { None, MakePublic, Delete, Unsubscribe }

    internal static Command ActionFor(Role role, bool requestPublic, bool isPrivate)
    {
        if (requestPublic) return role == Role.Created && isPrivate ? Command.MakePublic : Command.None;
        return role == Role.Created ? Command.Delete : role == Role.Saved ? Command.Unsubscribe : Command.None;
    }

    internal static Role Classify(string owner, string creator, string user, bool subscribed, int specialType)
    {
        if (!MusicAtlasId.IsValid(owner)) return Role.Unknown;
        if (subscribed) return Role.Saved;
        if (MusicAtlasId.IsValid(creator) && MusicAtlasId.IsValid(user) && creator != user) return Role.Unknown;
        var author = MusicAtlasId.IsValid(creator) ? creator : user;
        if (owner != author) return Role.Unknown;
        return specialType == 5 ? Role.Favorites : Role.Created;
    }

    internal static string FavoriteId(IEnumerable<string> candidates)
    {
        var ids = candidates.Where(MusicAtlasId.IsValid).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return ids.Length == 1 ? ids[0] : null;
    }

    internal static async Task<List<T>> LoadAsync<T>(Func<int, int, CancellationToken, Task<T[]>> fetch,
        Func<T, string> id, CancellationToken token) where T : class
    {
        var rows = new List<T>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var offset = 0; offset < PlaybackQueueSnapshot.Maximum;)
        {
            token.ThrowIfCancellationRequested();
            var page = await fetch(offset, PageSize, token);
            token.ThrowIfCancellationRequested();
            if (page == null || page.Length > PageSize) throw new InvalidOperationException("歌单目录不完整。");
            var count = rows.Count;
            foreach (var item in page)
            {
                var key = item == null ? null : id(item);
                if (MusicAtlasId.IsValid(key) && seen.Add(key)) rows.Add(item);
            }
            if (page.Length > 0 && count == rows.Count) throw new InvalidOperationException("歌单目录没有新的条目。");
            if (page.Length < PageSize) return rows;
            offset += page.Length;
        }
        throw new InvalidOperationException("歌单数量超过可加载范围。");
    }
}
