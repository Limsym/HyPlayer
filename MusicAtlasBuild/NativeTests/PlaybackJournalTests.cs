using HyPlayer.HyPlayControl;
using HyPlayer.Pages;
using Windows.Data.Json;
using Windows.Storage;

internal static class PlaybackJournalTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("HyPlayer-queue-");
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(temp.FullName);
            var disk = new PlaybackJournal(folder);
            const string owner = "9007199254740993";
            var ids = Enumerable.Range(1, 2240).Select(i => (9007199254740993L + i).ToString()).ToArray();
            var order = PlaybackOrder.Shuffle(ids.Length, 1764, new Random(43));
            var songs = ids.Select(PlaylistTests.Track).ToList();
            var primary = Path.Combine(temp.FullName, PlaybackJournal.FileName(owner, false));
            var progress = Path.Combine(temp.FullName, PlaybackJournal.FileName(owner, true));
            var baseline = PlaybackQueueSnapshot.Create(owner, "atlas", ids, songs, order, 1764, 19123, true);
            check(baseline.Ids.Length == 2240 && baseline.Ids[baseline.Index] == ids[1764] &&
                baseline.Shuffle.SequenceEqual(order) && baseline.FirstSlot == 0, "full map selection and shuffle");
            check(await disk.SaveAsync(baseline), "save playback selection");
            var complete = await File.ReadAllTextAsync(primary);
            check(!complete.Contains("not-for-disk") && !complete.Contains("temporary=") && !complete.Contains("playUrl"),
                "exclude ephemeral fields from queue");
            check(!await disk.SaveCursorAsync(baseline, 42, ids[17], 1) && !File.Exists(progress), "mismatched progress ID");
            const int next = 1751;
            check(await disk.SaveCursorAsync(baseline, next, ids[next], 70213), "new position");
            var cursor = await File.ReadAllTextAsync(progress);
            check(cursor.Length < 512 && await File.ReadAllTextAsync(primary) == complete, "small update leaves full snapshot unchanged");
            var fresh = new PlaybackJournal(folder);
            var restored = await fresh.LoadAsync(owner, true);
            check(restored.Ids.SequenceEqual(ids) && restored.Index == next && restored.PositionMs == 70213 &&
                restored.Origin == "atlas" && restored.Shuffle.SequenceEqual(order) &&
                restored.Find(ids[next]).Name == songs[next].Name, "exact restart 64-bit IDs, track, mode and position");
            check(await fresh.LoadAsync("guest", true) == null && await fresh.LoadAsync("33", true) == null,
                "no cross-profile restore");
            File.Copy(primary, Path.Combine(temp.FullName, PlaybackJournal.FileName("33", false)));
            check(await fresh.LoadAsync("33", true) == null, "copied queue owner checked");
            var reduced = await fresh.LoadAsync(owner, false);
            check(reduced.Ids.Length == 100 && reduced.Ids[reduced.Index] == ids[next] && reduced.PositionMs == 70213 &&
                reduced.Shuffle.Select(i => reduced.Ids[i]).SequenceEqual(order.Select(i => ids[i]).Where(reduced.Ids.Contains)),
                "basic preference keeps current track and shuffle permutation");
            check(reduced.RequiresRewrite && !await fresh.SaveCursorAsync(reduced, reduced.Index, ids[next], 555),
                "trimmed selection needs full checkpoint before small update");
            var small = new[] { "9", "5", "11", "27" };
            var missing = PlaybackQueueSnapshot.Create(owner, "atlas", small, new[] { PlaylistTests.Track("9") },
                new[] { 1, 3, 2, 0 }, 1, 41053, true);
            check(await fresh.SaveAsync(missing) && !await fresh.SaveCursorAsync(baseline, next, ids[next], 123),
                "ignore stale writer after replacement");
            var reloaded = await fresh.LoadAsync(owner, true);
            check(reloaded.Ids.SequenceEqual(small) && reloaded.Find("5") == null && reloaded.Index == 1 &&
                reloaded.PositionMs == 41053, "partial metadata and unrelated cursor ignored");
            var file = await File.ReadAllTextAsync(primary);
            foreach (var bad in new[] { "{", "null", "[]", "{\"version\":2}", new string('x', 3000),
                missing.Cursor(1, "5", 20012).Stringify().Replace("\"5\"", "\"11\""),
                missing.Cursor(0, "9", 234).Stringify().Replace("\"index\":0", "\"index\":0.5") })
            {
                await File.WriteAllTextAsync(progress, bad);
                var fallback = await fresh.LoadAsync(owner, true);
                check(fallback.Index == 1 && fallback.PositionMs == 41053, "invalid cursor uses complete document");
            }
            check(await fresh.SaveCursorAsync(missing, 0, "9", 103100) &&
                (await fresh.LoadAsync(owner, true)).PositionMs == 0, "do not resume at end");
            foreach (var key in new[] { "id", "owner", "version", "origin", "shuffle", "ids", "index", "revision" })
            {
                var broken = JsonObject.Parse(file);
                broken[key] = key switch
                {
                    "shuffle" => JsonArray.Parse("[0,0,1,2]"),
                    "ids" => JsonArray.Parse("""["1","5","5","0"]"""),
                    "version" => JsonValue.CreateNumberValue(2),
                    "index" => JsonValue.CreateNumberValue(1.5),
                    _ => JsonValue.CreateStringValue("999")
                };
                await File.WriteAllTextAsync(primary, broken.Stringify());
                check(await fresh.LoadAsync(owner, true) == null, "reject bad queue field " + key);
            }
            check(await fresh.ClearAsync(owner) && !File.Exists(primary) && !File.Exists(progress) &&
                !await fresh.SaveCursorAsync(missing, 0, "9", 3210), "clear queue also invalidates pending progress");
            var repeats = new[] { "2", "12", "2" };
            var duplicate = PlaybackQueueSnapshot.Create("guest", "online", repeats, null, null, 2, 2100, true);
            check(await fresh.SaveAsync(duplicate) && (await fresh.LoadAsync("guest", true)).Index == 2,
                "different slots for repeated ID in an ordinary queue");
            check(await fresh.ClearAsync(owner) && await fresh.LoadAsync("guest", true) != null,
                "clear one owner only");
            var rejected = false;
            try { PlaybackQueueSnapshot.Create(owner, "atlas", repeats, null, null, 0, 0, true); }
            catch (InvalidOperationException) { rejected = true; }
            check(rejected, "repeated ID in map queue rejected");

            for (var i = 0; i < ids.Length; i += 13)
            {
                var window = PlaybackQueueSnapshot.Create(owner, "atlas", ids, null, order, i, 5432, false);
                check(window.Index >= 0 && window.Index < 100 && window.Ids[window.Index] == ids[i] &&
                    window.FirstSlot + window.Index == i && PlaybackQueueSnapshot.Permutation(window.Shuffle, 100),
                    "centred 100 slots including edges");
            }
        }
        finally { temp.Delete(true); }
    }
}
