using HyPlayer.Pages;
using System.Diagnostics;
using Windows.Data.Json;
using Windows.Storage;

internal static class PlaylistTests
{
    internal static MusicAtlasTrack Track(string id)
    {
        return new MusicAtlasTrack
        {
            Id = id, Name = "示例歌曲 " + id, Alias = "演示", Translation = "", Number = 1, Disc = "01",
            AlbumId = "38", Album = "本地模拟专辑", Duration = 103100, Vip = true, Available = true,
            Cover = "http://p2.music.126.net/album/cov.jpg?param=120y120&temporary=not-for-disk",
            Artists = new List<KeyValuePair<string, string>> { new("2", "演唱者") }
        };
    }

    private static MusicAtlasIndex<MusicAtlasTrack> Index(string[] ids, MusicAtlasPlaylistCache.Entry cache) =>
        new(ids, ids.Length, cache.Songs, cache.Fresh, cache.Pending, x => x.Id);

    public static async Task RunAsync(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("HyPlayer-playlist-");
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(temp.FullName);
            var cache = new MusicAtlasPlaylistCache(folder);
            var ids = Enumerable.Range(1, 2240).Select(i => i.ToString()).ToArray();
            var path = Path.Combine(temp.FullName, MusicAtlasPlaylistCache.Name("33", "11"));
            var index = Index(ids, await cache.ReadAsync("33", "11"));
            var when = DateTimeOffset.UtcNow.AddDays(-1);
            foreach (var batch in ids.Chunk(500))
            {
                var incoming = batch.AsEnumerable().Reverse().Where(id => id != "46" && id != "2001").Select(Track)
                    .Append(Track("30000")).Append(Track(batch[^1])).ToList();
                var accepted = index.Merge(batch, incoming);
                check(accepted.Length == batch.Except(new[] { "46", "2001" }).Count(), "count accepted IDs only");
            }
            check(index.Merge(new[] { "46" }, new[] { Track("2001") }).Length == 0, "reject detail from another page");
            var order = index.Ids;
            order[0] = "9999";
            check(index.Ids[0] == "1" && index.Find("46") == null && index.Known == 2238, "membership frozen");
            check(await cache.SaveAsync("33", "11", index, when), "store sparse index");
            var disk = await File.ReadAllTextAsync(path);
            check(!disk.Contains("not-for-disk") && !disk.Contains("param="), "strip temporary artwork query");
            var read = await cache.ReadAsync("33", "11");
            check(read.Fresh && read.VersionTwo && !read.Legacy && read.SavedAt == when && read.Ids.SequenceEqual(ids) &&
                read.Pending.SequenceEqual(new[] { "46", "2001" }) && read.Songs.Count == 2238, "offline full order and missing IDs");
            var reopened = Index(read.Ids, read);
            check(reopened.Find("3").Cover == "https://p2.music.126.net/album/cov.jpg" &&
                reopened.Find("3").Artists[0].Value == "演唱者" && reopened.Find("3").Vip, "metadata round trip");
            check((await cache.ReadAsync("33", "guest")).Ids.Length == 0 &&
                (await cache.ReadAsync("33", "12")).Ids.Length == 0, "independent profiles");
            File.Copy(path, Path.Combine(temp.FullName, MusicAtlasPlaylistCache.Name("33", "12")));
            File.Copy(path, Path.Combine(temp.FullName, MusicAtlasPlaylistCache.Name("34", "11")));
            check((await cache.ReadAsync("33", "12")).Ids.Length == 0 &&
                (await cache.ReadAsync("34", "11")).Ids.Length == 0, "reject wrong envelope");
            using var tags = new MusicAtlasGenres(folder, new HttpClientHandler { UseCookies = false }, () => Task.FromResult("{}"));
            var visible = new MusicAtlasSnapshot("33", "测试", reopened, tags);
            var token = visible.Token;
            var screen = visible.Message().GetNamedArray("tracks");
            check(screen.Count == 2240 && screen[45].GetObject().GetNamedBoolean("detailPending") &&
                screen[45].GetObject().GetNamedString("id") == "ncm-song-46", "placeholder at exact index");
            var command = new JsonObject
            {
                ["playlistId"] = JsonValue.CreateStringValue("33"), ["snapshotId"] = JsonValue.CreateStringValue(token),
                ["ids"] = JsonArray.Parse("""["ncm-song-4","ncm-song-46","ncm-song-70"]"""),
                ["startId"] = JsonValue.CreateStringValue("46")
            };
            var missingPrefix = false;
            try { visible.Select(command, out _); } catch (InvalidOperationException) { missingPrefix = true; }
            check(missingPrefix, "reject raw ID mixed with mapped IDs");
            command["startId"] = JsonValue.CreateStringValue("ncm-song-46");
            var selected = visible.Select(command, out var firstId);
            check(firstId == "46" && selected.SequenceEqual(new[] { "4", "46", "70" }), "queue based on membership");
            reopened.Merge(reopened.Pending, new[] { Track("2001"), Track("46") });
            visible.ApplyDetails("46", reopened.Find("46"));
            visible.ApplyDetails("2001", reopened.Find("2001"));
            visible.ApplyTags("46", true);
            var changes = visible.Message(new[] { "46", "2001" });
            var updated = changes.GetNamedArray("tracks")[0].GetObject();
            check(visible.Matches(reopened) && token == visible.Token && changes.GetNamedString("type") == "genres" &&
                changes.GetNamedArray("tracks").Count == 2 && !updated.GetNamedBoolean("detailPending") &&
                updated.GetNamedString("title") == "示例歌曲 46" && visible.TagFailures == 1 &&
                updated.GetNamedString("genreState") == "failed", "sparse update preserves token, failure explicit");
            visible.ApplyTags("46", false);
            check(visible.TagFailures == 0 && visible.Message().GetNamedArray("tracks")[45].GetObject()
                .GetNamedString("title") == "示例歌曲 46" && selected.SequenceEqual(visible.Select(command, out _)), "full snapshot updated too");
            var alternative = new MusicAtlasSnapshot("33", "缩小", Index(new[] { "4", "46", "70" }, read), tags);
            var rejected = false;
            try { alternative.Select(command, out _); } catch (InvalidOperationException) { rejected = true; }
            check(rejected && !alternative.Matches(reopened), "changed playlist invalidates matching subset");
            check(reopened.Missing == 0 && reopened.Ordered.Select(s => s.Id).SequenceEqual(ids), "fill holes at both positions");
            var reordered = Index(new[] { "10", "1", "2240", "4500", "46" }, read);
            check(reordered.Pending.SequenceEqual(new[] { "4500", "46" }) && reordered.Known == 3 && reordered.Find("2") == null,
                "changed membership drops removed songs, keeps requested new order");
            var broken = JsonObject.Parse(disk);
            broken.GetNamedArray("songs")[4] = JsonValue.CreateNullValue();
            broken.GetNamedArray("songs")[8].GetObject()["id"] = JsonValue.CreateStringValue("898989");
            await File.WriteAllTextAsync(path, broken.Stringify());
            var rescued = await cache.ReadAsync("33", "11");
            check(rescued.Ids.Length == 2240 && rescued.Songs.Count == 2236 &&
                rescued.Pending.SequenceEqual(new[] { "5", "9", "46", "2001" }), "repair just malformed rows");
            broken.GetNamedArray("ids")[3] = broken.GetNamedArray("ids")[2];
            await File.WriteAllTextAsync(path, broken.Stringify());
            check((await cache.ReadAsync("33", "11")).Ids.Length == 0, "invalid membership rejected");
            check(await cache.SaveAsync("33", "11", reopened, when.AddDays(-8)), "save expired snapshot");
            var old = await cache.ReadAsync("33", "11");
            var stale = Index(ids, old);
            check(!old.Fresh && stale.Known == 2240 && stale.Missing == 2240, "stale visible while checking");
            stale.Merge(ids, ids.Skip(1).Select(Track));
            check(await cache.SaveAsync("33", "11", stale, when), "save one stale row");
            var retried = Index(ids, await cache.ReadAsync("33", "11"));
            check(retried.Known == 2240 && retried.Pending.SequenceEqual(new[] { "1" }), "stale omissions retried on restart");
            check(await cache.SaveAsync("33", "11", retried, when.AddDays(2)) &&
                !(await cache.ReadAsync("33", "11")).Fresh, "future timestamp expires");
            var before = await File.ReadAllTextAsync(path);
            retried.Find("1").Duration = double.NaN;
            check(!await cache.SaveAsync("33", "11", retried, when) && await File.ReadAllTextAsync(path) == before,
                "malformed metadata cannot truncate previous snapshot");
            check(!await cache.SaveAsync("../", "11", index, when) && !await cache.SaveAsync("33", "01", index, when),
                "reject invalid cache scope");
            var legacy = Path.Combine(temp.FullName, MusicAtlasPlaylistCache.Name("99"));
            var publicTrack = Track("1");
            var privateTrack = Track("2");
            privateTrack.Cloud = true;
            var v1 = new JsonObject
            {
                ["version"] = JsonValue.CreateNumberValue(1), ["savedAt"] = JsonValue.CreateStringValue(when.ToString("O")),
                ["songs"] = new JsonArray { publicTrack.ToJson(), privateTrack.ToJson() }
            };
            await File.WriteAllTextAsync(legacy, v1.Stringify());
            var unscoped = await cache.ReadAsync("99", "11");
            check(unscoped.Legacy && !unscoped.Fresh && unscoped.Songs.Count == 1 && unscoped.Songs[0].Id == "1",
                "do not present unscoped cloud rows");
            await File.WriteAllTextAsync(path, v1.Stringify());
            var scopedV1 = await cache.ReadAsync("33", "11");
            check(!scopedV1.Legacy && !scopedV1.VersionTwo && scopedV1.Fresh && scopedV1.Ids.Length == 2,
                "migrate prior scoped files after live index");
            foreach (var cover in new[] { "", "file:///secret", "https://p2.music.126.net.example.invalid/a",
                "https://demo:secret@p2.music.126.net/a", "https://p2.music.126.net:8443/a" })
                check(MusicAtlasTrack.Artwork(cover) == null, "unsupported artwork");
            var more = Enumerable.Range(1, 5000).Select(x => x.ToString()).ToArray();
            var bulk = new MusicAtlasIndex<MusicAtlasTrack>(more, more.Length, more.Select(Track), true, null, x => x.Id);
            var timer = Stopwatch.StartNew();
            check(await cache.SaveAsync("33", "guest", bulk, when), "5000 write");
            var save = timer.ElapsedMilliseconds;
            timer.Restart();
            var loaded = await cache.ReadAsync("33", "guest");
            var elapsed = timer.ElapsedMilliseconds;
            check(loaded.Ids.SequenceEqual(more) && loaded.Songs.Count == 5000 && loaded.Pending.Length == 0, "5000 read");
            Console.WriteLine($"WinRT disk, 5000 synthetic tracks, single run: write+verify {save} ms, read {elapsed} ms");
        }
        finally { temp.Delete(true); }
    }
}
