using HyPlayer.Pages;
using Windows.Data.Json;
using Windows.Storage;

internal static class StorageTests
{
    public static async Task RunAsync(MusicAtlasDocument seed, Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("HyPlayer-store-");
        var primary = Path.Combine(temp.FullName, MusicAtlasStore.Primary);
        var prior = Path.Combine(temp.FullName, MusicAtlasStore.Previous);
        var original = Path.Combine(temp.FullName, MusicAtlasStore.BeforeImport);
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(temp.FullName);
            MusicAtlasStore Fresh() => new(folder, () => Task.FromResult(MusicAtlasDocument.Parse(seed.Text)));
            MusicAtlasDocument Edit(int slot)
            {
                var value = seed.Value;
                value.GetNamedObject("overrides")["ncm-song-" + (9007199254740993L + slot)] =
                    JsonObject.Parse("{\"source\":[]}");
                return MusicAtlasDocument.FromJson(value);
            }
            async Task MustFail(Func<Task> action, string label)
            {
                var rejected = false;
                try { await action(); }
                catch { rejected = true; }
                check(rejected, label);
            }

            var store = Fresh();
            var initial = await store.ReadAsync();
            check(initial.Songs == 53 && !File.Exists(primary), "read-only seed on first use");
            var delivered = 0;
            store.Changed += (_, _) => throw new ObjectDisposedException("closed editor");
            store.Changed += (_, _) => Interlocked.Increment(ref delivered);
            var updates = Enumerable.Range(0,6).Select(Edit).ToList();
            var race = await Task.WhenAll(updates.Select(doc => store.CommitAsync(doc, initial.Revision, null, false)));
            var winner = await store.ReadAsync();
            check(race.Count(x => x == null) == 1 && race.Count(x => x?.Revision == winner.Revision) == 5,
                "only one writer owns the revision");
            check(delivered == 1 && winner.Songs == 54 && winner.Cleared == 3, "independent listeners");
            check(File.ReadAllText(primary) == winner.Text && File.ReadAllText(prior) == initial.Text,
                "verified primary and previous");
            var reloaded = await Fresh().ReadAsync();
            check(reloaded.Text == winner.Text && reloaded.Revision != winner.Revision, "fresh launch and new revision");

            // A directory collision in the sandbox simulates a failed backup. No document may be acknowledged.
            File.Move(prior, prior + ".kept");
            Directory.CreateDirectory(prior);
            File.WriteAllText(Path.Combine(prior, "marker"), "untouched");
            await MustFail(() => store.CommitAsync(Edit(11), winner.Revision, null, true), "failed backup aborts commit");
            check(File.ReadAllText(primary) == winner.Text && delivered == 1 && !File.Exists(original),
                "no file mutation or acknowledgement after backup failure");
            check(!Directory.EnumerateFiles(temp.FullName, "*.tmp").Any(), "failed staging file removed");
            Directory.Delete(prior, true);
            File.Move(prior + ".kept", prior);

            var external = Edit(25);
            await File.WriteAllTextAsync(primary, external.Text);
            var stale = await store.CommitAsync(Edit(26), winner.Revision, null, false);
            check(stale?.Text == external.Text && File.ReadAllText(primary) == external.Text,
                "external valid replacement wins over a stale view");
            check((await store.ReadAsync()).Revision == stale.Revision && delivered == 2, "external revision delivered once");

            var cleared = seed.Value;
            cleared["overrides"] = new JsonObject();
            var empty = MusicAtlasDocument.FromJson(cleared);
            check(await store.CommitAsync(empty, stale.Revision, null, false) == null, "intentional reset");
            check((await Fresh().ReadAsync()).Songs == 0, "empty stays empty on relaunch");
            check((await store.BackupsAsync()).Single().Document.Text == external.Text, "reset has durable backup");
            var later = Edit(30);
            check(await store.CommitAsync(later, empty.Revision, null, false) == null, "save after reset");
            var both = await store.BackupsAsync();
            check(both.Count == 2 && both[0].Document.Text == external.Text && both[1].Document.Songs == 0,
                "before reset and previous revision remain distinct");
            File.WriteAllText(original, "{broken-import-backup");
            check((await store.BackupsAsync()).Single().Document.Songs == 0, "discard damaged backup option");
            File.WriteAllText(primary, "{unfinished");
            await MustFail(() => store.CommitAsync(Edit(31), later.Revision, null, false), "reject corrupt external replacement");
            check(File.ReadAllText(primary) == "{unfinished", "damaged external source remains intact");
            var recovery = Fresh();
            var fallback = await recovery.ReadAsync();
            check(fallback.Songs == 0 && !string.IsNullOrEmpty(recovery.Notice), "restores last valid empty revision");
            var repaired = Edit(32);
            check(await recovery.CommitAsync(repaired, fallback.Revision, null, true) == null, "commit after recovery");
            check(File.ReadAllText(Directory.GetFiles(temp.FullName, "*.damaged").Single()) == "{unfinished",
                "keep unreadable original");
            check((await Fresh().ReadAsync()).Text == repaired.Text && recovery.Notice == null, "repaired document");
            File.WriteAllText(primary + ".tmp", "{partial");
            check((await Fresh().ReadAsync()).Text == repaired.Text, "ignore interrupted staging write");

            var badPath = Path.Combine(temp.FullName, "invalid.json");
            File.WriteAllBytes(badPath, new byte[] { 0x22, 0xc3, 0x22 });
            var bad = await StorageFile.GetFileFromPathAsync(badPath);
            await MustFail(() => MusicAtlasFiles.ReadTextAsync(bad, 64), "reject broken UTF-8");
            await MustFail(() => MusicAtlasFiles.ReadTextAsync(bad, 2), "bounded file input");
            await MustFail(() => MusicAtlasFiles.ReplaceAsync(folder, "invalid.json", "汉", 2), "bound encoded bytes");
            check(File.ReadAllBytes(badPath).Length == 3, "no replacement on size failure");
        }
        finally { temp.Delete(true); }
    }
}
