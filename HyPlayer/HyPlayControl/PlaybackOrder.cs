using System;
using System.Collections.Generic;

namespace HyPlayer.HyPlayControl;

// Slot indices are independent of song titles and IDs. Keep display order and source order explicit.
internal static class PlaybackOrder
{
    public static int[] Shuffle(int count, int pinned, Random random)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        var order = new int[count];
        for (var i = 0; i < count; i++) order[i] = i;
        var start = 0;
        if (pinned >= 0 && pinned < count)
        {
            order[pinned] = 0;
            order[0] = pinned;
            start = 1;
        }

        for (var i = count - 1; i > start; i--)
        {
            var j = random.Next(start, i + 1);
            var value = order[i];
            order[i] = order[j];
            order[j] = value;
        }
        return order;
    }

    public static int ResolveRow(int row, int count, IList<int> shuffled)
    {
        if (row < 0 || row >= count) return -1;
        if (shuffled == null) return row;
        if (shuffled.Count != count) return -1;
        var index = shuffled[row];
        return index >= 0 && index < count ? index : -1;
    }

    public static int AfterRemoval(int current, int removed, int oldCount)
    {
        if (removed < 0 || removed >= oldCount) return current;
        if (oldCount <= 1 || current < 0) return -1;
        if (removed < current) return current - 1;
        if (removed == current && removed == oldCount - 1) return 0;
        return current;
    }

    public static string MediaAddress(string value, bool legacyHttp)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
            (uri.Scheme != "https" && uri.Scheme != "http"))
            throw new InvalidOperationException("平台未返回有效的播放地址。");
        if (uri.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort)
        {
            // Preserve the path and query as issued. An explicit legacy preference is the only opt-in to HTTP.
            if (legacyHttp && uri.Scheme == "https") return "http://" + value.Substring(8);
            if (!legacyHttp && uri.Scheme == "http") return "https://" + value.Substring(7);
        }
        if (uri.Scheme == "http" && !legacyHttp)
            throw new InvalidOperationException("平台未提供安全的播放地址。");
        return value;
    }

    public static TimeSpan ClampSeek(TimeSpan requested, TimeSpan duration)
    {
        if (requested < TimeSpan.Zero) return TimeSpan.Zero;
        if (duration <= TimeSpan.Zero || requested < duration) return requested;
        return TimeSpan.FromTicks(Math.Max(0, duration.Ticks - TimeSpan.TicksPerMillisecond));
    }
}

internal sealed class PlaybackFailures
{
    private readonly HashSet<int> _attempted = new();
    private readonly int _limit;

    public PlaybackFailures(int limit = 4) => _limit = Math.Max(1, limit);

    public void Reset()
    {
        lock (_attempted) _attempted.Clear();
    }

    public bool MayAdvance(int current, int next, int count)
    {
        lock (_attempted)
        {
            if (current < 0 || current >= count || next < 0 || next >= count || current == next) return false;
            return _attempted.Add(current) && _attempted.Count <= _limit && !_attempted.Contains(next);
        }
    }
}
