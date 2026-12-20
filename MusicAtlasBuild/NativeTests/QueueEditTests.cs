using System.Collections.Specialized;
using HyPlayer.HyPlayControl;

internal static class QueueEditTests
{
    public static void Run(Action<bool, string> check)
    {
        var random = new Random(19);
        foreach (var count in new[] { 1, 2, 3, 4, 17, 101, 2240, 5000 })
        {
            var items = Enumerable.Range(0, count).Select(i => "S" + i).ToArray();
            for (var i = 0; i < 100; i++)
            {
                var shuffled = i % 2 == 0;
                var current = random.Next(count);
                var order = shuffled ? PlaybackOrder.Shuffle(count, -1, random) : null;
                var play = order ?? Enumerable.Range(0, count).ToArray();
                var at = Array.IndexOf(play, current);
                var original = play.Select(k => items[k]).ToList();
                var removed = i % 3 == 0 ? current : random.Next(count);
                var plan = QueueEdit<string>.Remove(items, order, current, removed);
                var actual = plan.Shuffle?.Select(k => plan.Items[k]).ToList() ?? plan.Items;
                check(actual.SequenceEqual(original.Where(s => s != items[removed])), "removal preserves other slots");
                var keep = count < 2 ? null : removed == current ? original[(at + 1) % count] : items[current];
                check(keep == (plan.Current == -1 ? null : plan.Items[plan.Current]), "remove exact successor or retain playing item");
                if (shuffled && count > 1) check(plan.Shuffle[plan.ShuffledCurrent] == plan.Current, "removal cursor maps back");
                var reversed = QueueEdit<string>.Reverse(items, order, current);
                var actualReverse = reversed.Shuffle?.Select(k => reversed.Items[k]).ToList() ?? reversed.Items;
                check(reversed.Items[reversed.Current] == items[current] && actualReverse.SequenceEqual(original.AsEnumerable().Reverse()),
                    "queue reversal follows visible order and keeps playing song");
                var round = QueueEdit<string>.Reverse(reversed.Items, reversed.Shuffle, reversed.Current);
                check(round.Items.SequenceEqual(items) && round.Current == current &&
                    (!shuffled || round.Shuffle.SequenceEqual(order)), "reverse twice identity");

                var prior = items[random.Next(count)];
                var choices = new[] { "new-1", items[current], prior, "new-2", "new-1" };
                var next = QueueEdit<string>.PlayNext(items, order, current, choices, s => s);
                var actualNext = next.Shuffle?.Select(k => next.Items[k]).ToList() ?? next.Items;
                var desired = choices.Distinct().Where(s => s != items[current]).ToList();
                var expected = original.Where(s => !desired.Contains(s)).ToList();
                expected.InsertRange(expected.IndexOf(items[current]) + 1, desired);
                check(actualNext.SequenceEqual(expected) && next.Items[next.Current] == items[current], "play next stable with duplicates");
                check(next.Items.Count == items.Length + 2 && next.Items.Distinct().Count() == next.Items.Count &&
                    (!shuffled || PlaybackQueueSnapshot.Permutation(next.Shuffle, next.Items.Count)), "no duplicates or lost slots");
            }
        }

        var empty = QueueEdit<string>.PlayNext(Array.Empty<string>(), Array.Empty<int>(), -1, new[] { "1", "2" }, x => x);
        check(empty.Items.SequenceEqual(new[] { "1", "2" }) && empty.Shuffle.SequenceEqual(new[] { 0, 1 }), "empty queue insertion");
        var rows = new PlaybackRows<int>();
        var changed = 0;
        rows.CollectionChanged += (_, args) => { if (args.Action == NotifyCollectionChangedAction.Reset) changed++; else changed += 100; };
        rows.Replace(Enumerable.Range(0, 5000).ToArray());
        check(changed == 1 && rows[4999] == 4999, "5000 displayed in one reset notification");
        rows.Replace(new[] { 47 });
        check(changed == 2 && rows.Count == 1 && rows[0] == 47, "shrinking list refresh");
    }
}
