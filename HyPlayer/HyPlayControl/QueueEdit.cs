using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace HyPlayer.HyPlayControl;

// Each queue entry has a slot, even if two slots happen to hold the same provider ID.
// Plan both orders before publishing one coherent UI notification.
internal sealed class QueueEdit<T> where T : class
{
    public readonly List<T> Items;
    public readonly int[] Shuffle;
    public readonly int Current;
    public readonly int ShuffledCurrent;

    private QueueEdit(List<T> items, int[] shuffle, int current)
    {
        Items = items;
        Current = current;
        Shuffle = shuffle;
        ShuffledCurrent = shuffle == null ? -1 : Array.IndexOf(shuffle, current);
    }

    private static void Validate(IList<T> items, int[] order, int current)
    {
        if (items == null || current < -1 || current >= items.Count ||
            (order != null && !PlaybackQueueSnapshot.Permutation(order, items.Count)))
            throw new InvalidOperationException("播放列表已变化，请重试。");
    }

    public static QueueEdit<T> Reverse(IList<T> items, int[] order, int current)
    {
        Validate(items, order, current);
        var last = items.Count - 1;
        return new QueueEdit<T>(items.Reverse().ToList(), order?.AsEnumerable().Reverse().Select(slot => last - slot).ToArray(),
            current < 0 ? -1 : last - current);
    }

    public static QueueEdit<T> Remove(IList<T> items, int[] order, int current, int removed)
    {
        Validate(items, order, current);
        if (removed < 0 || removed >= items.Count) throw new ArgumentOutOfRangeException(nameof(removed));
        var next = PlaybackOrder.AfterRemoval(current, removed, items.Count);
        if (order != null && removed == current && order.Length > 1)
        {
            var following = order[(Array.IndexOf(order, current) + 1) % order.Length];
            next = following > removed ? following - 1 : following;
        }
        return new QueueEdit<T>(items.Where((_, i) => i != removed).ToList(),
            order?.Where(i => i != removed).Select(i => i > removed ? i - 1 : i).ToArray(), next);
    }

    public static QueueEdit<T> PlayNext(IList<T> items, int[] order, int current,
        IEnumerable<T> requested, Func<T, string> key)
    {
        Validate(items, order, current);
        var source = items.ToList();
        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var id = key(items[i]);
            if (!string.IsNullOrEmpty(id) && !byKey.ContainsKey(id)) byKey.Add(id, i);
        }
        var selected = new List<int>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (current >= 0) seen.Add(key(items[current]));
        foreach (var item in requested)
        {
            if (item == null) continue;
            var id = key(item);
            if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
            if (!byKey.TryGetValue(id, out var slot))
            {
                slot = source.Count;
                source.Add(item);
            }
            selected.Add(slot);
        }

        var moved = new HashSet<int>(selected);
        List<int> Place(IEnumerable<int> slots)
        {
            var result = slots.Where(slot => !moved.Contains(slot)).ToList();
            result.InsertRange(result.IndexOf(current) + 1, selected);
            return result;
        }
        var normal = Place(Enumerable.Range(0, items.Count));
        var remapped = new int[source.Count];
        for (var i = 0; i < normal.Count; i++) remapped[normal[i]] = i;
        var shuffled = order == null ? null : Place(order).Select(slot => remapped[slot]).ToArray();
        return new QueueEdit<T>(normal.Select(i => source[i]).ToList(), shuffled, current < 0 ? -1 : remapped[current]);
    }
}

internal sealed class PlaybackRows<T> : ObservableCollection<T>
{
    public void Replace(IList<T> rows)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in rows) Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
