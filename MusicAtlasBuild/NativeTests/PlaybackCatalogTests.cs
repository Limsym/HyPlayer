using HyPlayer.HyPlayControl;
using System.Collections.ObjectModel;
using System.Collections.Specialized;

internal static class PlaybackCatalogTests
{
    private sealed record Song(string Id, bool Pending = false)
    {
        public int Slot;
        public bool? Allowed;
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        var original = new ObservableCollection<string> { "Blue Moon", null, "冷", "blur", "蓝" };
        var filter = new PlaybackFilter<string>((name, query) =>
            name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        var resets = 0;
        filter.Rows.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset) resets++;
        };
        filter.Bind(original);
        check(filter.Rows.SequenceEqual(new[] { "Blue Moon", "冷", "blur", "蓝" }) && resets == 1,
            "a prefilled source appears immediately without nulls");
        filter.Submit("  BLu  ");
        filter.Submit("blU");
        original.Add("purple");
        original.Add("蓝 BLUE");
        check(filter.Rows.SequenceEqual(new[] { "Blue Moon", "blur", "蓝 BLUE" }) && resets == 2,
            "append honors an active filter without rebuilding");
        original.RemoveAt(3);
        check(filter.Rows.SequenceEqual(new[] { "Blue Moon", "蓝 BLUE" }), "removing a song keeps other visible rows");
        original.Move(original.Count - 1, 0);
        original[1] = "星";
        original.Insert(1, "另一曲 blue");
        check(filter.Rows.SequenceEqual(new[] { "蓝 BLUE", "另一曲 blue" }), "reorder, insertion and replacement follow source");
        var replacement = new ObservableCollection<string> { "BLUE", "蓝", "Blue" };
        filter.Bind(replacement);
        original.Clear();
        check(filter.Rows.SequenceEqual(new[] { "BLUE", "Blue" }), "old source no longer sends events");
        filter.Submit("蓝");
        check(filter.Rows.SequenceEqual(new[] { "蓝" }), "Chinese titles match exactly");
        filter.Submit(" ");
        check(filter.Rows.SequenceEqual(replacement), "empty filter restores exact order");
        var random = new Random(6045);
        var queries = new[] { "", "b", "雨", "100", "BLU", "  蓝 ", null };
        for (var step = 0; step < 2500; step++)
        {
            var row = new[] { "蓝", "雨季", "Blue", "10021", "雪", "blue rain", null }[random.Next(7)];
            switch (random.Next(7))
            {
                case 0 when replacement.Count > 0: replacement.RemoveAt(random.Next(replacement.Count)); break;
                case 1 when replacement.Count > 0: replacement.Move(random.Next(replacement.Count), random.Next(replacement.Count)); break;
                case 2: replacement.Insert(random.Next(replacement.Count + 1), row); break;
                case 3 when replacement.Count > 0: replacement[random.Next(replacement.Count)] = row; break;
                case 4: filter.Submit(queries[random.Next(queries.Length)]); break;
                case 5 when replacement.Count > 20: replacement.Clear(); break;
                default: replacement.Add(row); break;
            }
            check(filter.Rows.SequenceEqual(replacement.Where(name =>
                    name != null && name.Contains(filter.Query, StringComparison.OrdinalIgnoreCase))),
                "live filtered order after random edit " + step);
        }
        filter.Dispose();
        replacement.Add("blue");
        filter.Bind(original);
        check(filter.Rows.Count == 0, "disposed list detaches all events");

        var ids = PlaybackCatalog.Directory(new[] { "42", "9007199254740993", "42", "-1", "", "0", "74", "864" });
        check(ids.SequenceEqual(new[] { "42", "9007199254740993", "74", "864" }), "stable directory deduplication");
        var details = new[] { new Song("74"), new Song("42"), new Song("74"), new Song("111"), new Song("864") };
        var rules = new KeyValuePair<string, int>[] { new("74", 0), new("42", -1), new("74", -5), new("864", 0) };
        var ordered = PlaybackCatalog.Align(ids, details, s => s.Id, Enumerable.Reverse(rules), id => new Song(id, true),
            (row, slot, allowed) => { row.Slot = slot; row.Allowed = allowed; });
        check(ordered.Select(x => x.Id).SequenceEqual(ids) && ordered.Select(x => x.Slot).SequenceEqual(Enumerable.Range(0, 4)),
            "sparse details follow directory");
        check(ordered[1].Pending && ordered[1].Allowed == null && ordered[0].Allowed == false &&
              ordered[2].Allowed == false && ordered[3].Allowed == true, "permissions by ID, restrictive entry wins");
        var pages = new List<int>();
        var radio = await PlaybackCatalog.RadioAsync((int offset, CancellationToken token) =>
        {
            pages.Add(offset);
            return Task.FromResult(new PlaybackCatalog.Page<string>
            {
                More = offset < 200,
                Items = Enumerable.Range(offset + 1, offset < 200 ? 100 : 19)
                    .Select(i => i == 103 ? "1" : i == 151 ? null : i.ToString()).ToArray()
            });
        }, x => x, CancellationToken.None);
        check(pages.SequenceEqual(new[] { 0, 100, 200 }) && radio.Count == 217 && radio.Last() == "219",
            "radio advances by raw count and deduplicates");
        int requests = 0;
        try
        {
            await PlaybackCatalog.RadioAsync((int offset, CancellationToken token) =>
            {
                requests++;
                return Task.FromResult(new PlaybackCatalog.Page<string> { More = true, Items = new[] { "111", "222" } });
            }, x => x, CancellationToken.None);
            check(false, "repeating page must stop");
        }
        catch (InvalidOperationException) { check(requests == 2, "no-progress guard stops repeated first page"); }
        using var source = new CancellationTokenSource();
        var calls = 0;
        try
        {
            await PlaybackCatalog.RadioAsync((int offset, CancellationToken token) =>
            {
                calls++;
                source.Cancel();
                return Task.FromResult(new PlaybackCatalog.Page<string> { More = true, Items = new[] { "99" } });
            }, x => x, source.Token);
            check(false, "canceled page not published");
        }
        catch (OperationCanceledException) { check(calls == 1, "no extra pages after cancellation"); }
    }
}
