using System;
using System.Collections.Generic;
using System.Linq;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

// A temporary recommendation feed is never serialized over the user's ordinary queue.
// Keep the original instances, including local file capabilities and duplicate slots.
internal sealed class PlaybackFeed<T> where T : class
{
    internal readonly T[] Previous;
    internal readonly int[] Order;
    internal readonly int Index;
    internal readonly TimeSpan Position;
    internal readonly string Origin;
    internal readonly long Account;
    internal readonly bool HistorySuppressed;

    internal PlaybackFeed(IEnumerable<T> rows, IEnumerable<int> shuffled, int index, TimeSpan position,
        string origin, long account, bool historySuppressed)
    {
        Previous = rows.ToArray();
        var order = shuffled.ToArray();
        Order = PlaybackQueueSnapshot.Permutation(order, Previous.Length) ? order : Array.Empty<int>();
        Index = index >= 0 && index < Previous.Length ? index : -1;
        Position = Index >= 0 && position > TimeSpan.Zero ? position : TimeSpan.Zero;
        Origin = origin;
        Account = account;
        HistorySuppressed = historySuppressed;
    }

    internal static List<T> Prepare(IEnumerable<T> input, Func<T, string> id, string current)
    {
        var result = new List<T>();
        var introductions = new List<T>();
        var songs = new HashSet<string>(StringComparer.Ordinal);
        if (MusicAtlasId.IsValid(current)) songs.Add(current);
        foreach (var row in input)
        {
            if (row == null) { introductions.Clear(); continue; }
            var key = id(row);
            if (key == "-1") { introductions.Add(row); continue; }
            if (MusicAtlasId.IsValid(key) && songs.Add(key))
            {
                result.AddRange(introductions);
                result.Add(row);
            }
            introductions.Clear();
        }
        return result;
    }

    // Keep a short history for the queue panel. Only trim when starting a new batch.
    internal static int Append(List<T> queue, List<T> next)
    {
        if (next == null || next.Count == 0) return -1;
        if (queue.Count > 100) queue.RemoveRange(0, queue.Count - 100);
        var start = queue.Count;
        queue.AddRange(next);
        return start;
    }
}
