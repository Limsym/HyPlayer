using HyPlayer.Pages;
using HyPlayer.HyPlayControl;

internal static class PlaybackHistoryTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var keys = Enumerable.Range(1, 305).Select(i => (900719925474099300L + i).ToString()).ToList();
        var recent = PlaybackHistory.Clean(keys, true);
        check(recent.Count == 300 && recent.SequenceEqual(keys.Take(300)), "evict oldest only");
        recent.Insert(0, keys[120]);
        recent.Insert(1, "00");
        var pages = PlaybackHistory.EncodeRecent(recent, true);
        var decoded = pages.SelectMany(text => PlaybackHistory.ReadRecent(text, true)).ToArray();
        check(pages.Length > 1 && pages.All(text => text.Length <= 3600) && decoded.Length == 300 &&
            decoded[0] == keys[120] && decoded[10] == keys[9] && decoded.Distinct().Count() == 300, "split long unrounded IDs");
        check(PlaybackHistory.ReadRecent("malformed", false).Count == 0 &&
            PlaybackHistory.ReadRecent("""["  夜行 ","夜行","旅行",null,2,""]""", false).SequenceEqual(new[] { "夜行", "旅行" }),
            "trim, deduplicate and reject non-text history");
        var queries = Enumerable.Range(0, 60).Select(i => new string('"', 250) + i).ToArray();
        var packed = PlaybackHistory.EncodeRecent(queries, false);
        check(packed.All(text => text.Length <= 3600) && packed.SelectMany(text => PlaybackHistory.ReadRecent(text, false))
            .SequenceEqual(queries.Take(50)), "escaped text bounds");
        check(PlaybackHistory.ReadLegacyIds("23\r\n4\r\n23\r\n", """["45"]""", true).SequenceEqual(new[] { "23", "4", "23" }),
            "legacy slots and CRLF");
        check(PlaybackHistory.ReadLegacyIds("23\n4", """["45"]""", false).SequenceEqual(new[] { "45" }) &&
            PlaybackHistory.ReadLegacyIds("", """["4","6"]""", true).SequenceEqual(new[] { "4", "6" }), "legacy preference and fallback");
        check(PlaybackHistory.ReadLegacyIds("1\n0\n2", "", true).Length == 0 &&
            PlaybackHistory.ReadLegacyIds(null, """["03","4"]""", false).Length == 0, "reject ambiguous legacy ID");

        var ids = Enumerable.Range(1, 2240).Select(i => i.ToString()).ToArray();
        var calls = new List<string>();
        var rows = await PlaybackHistory.ResolveAsync(ids.Append("2"), (batch, _) =>
        {
            calls.Add(batch[0]);
            if (batch[0] == "501") throw new IOException();
            return Task.FromResult(batch.Where(id => id != "12").Reverse().Select(PlaylistTests.Track)
                .Append(PlaylistTests.Track("99999")).ToList());
        }, default);
        check(rows.Count == 1739 && !rows.ContainsKey("501") && !rows.ContainsKey("12") && !rows.ContainsKey("99999") &&
            calls.SequenceEqual(new[] { "1", "501", "1001", "1501", "2001" }), "exception cannot pin page cursor");
        var failed = 0;
        var empty = await PlaybackHistory.ResolveAsync(ids, (_, _) => { failed++; throw new InvalidOperationException(); }, default);
        check(failed == 3 && empty.Count == 0, "stop after three consecutive page failures");
        var cancellation = new CancellationTokenSource();
        var cancelled = false;
        try
        {
            await PlaybackHistory.ResolveAsync(ids, (batch, _) =>
            {
                cancellation.Cancel();
                return Task.FromResult(batch.Select(PlaylistTests.Track).ToList());
            }, cancellation.Token);
        }
        catch (OperationCanceledException) { cancelled = true; }
        check(cancelled, "late result ignored after navigation");
    }
}
