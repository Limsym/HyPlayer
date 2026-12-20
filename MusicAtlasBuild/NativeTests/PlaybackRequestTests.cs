using HyPlayer.HyPlayControl;
using Windows.Storage;

internal static class PlaybackRequestTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var requests = new PlaybackRequests();
        var a = requests.Begin();
        var b = requests.Begin();
        check(a.Token.IsCancellationRequested && b.Version == requests.Version && !b.Token.IsCancellationRequested, "new request cancels old");
        var callback = false;
        using var sub = b.Token.Register(() => { callback = true; throw new IOException(); });
        var c = requests.Begin();
        check(callback && b.Token.IsCancellationRequested && !c.Token.IsCancellationRequested, "listener failure isolated");
        var unseen = default(PlaybackRequests.Request);
        using var nested = c.Token.Register(() => unseen = requests.Begin());
        var obsolete = requests.Begin();
        check(obsolete.Token.IsCancellationRequested && requests.Version == unseen.Version, "reentrant selection wins");
        var batch = await Task.WhenAll(Enumerable.Range(0, 80).Select(_ => Task.Run(requests.Begin)));
        check(batch.Select(x => x.Version).Distinct().Count() == 80 && batch.Count(x => !x.Token.IsCancellationRequested) == 1 &&
            batch.Max(x => x.Version) == requests.Version, "exactly one surviving concurrent load");
        requests.Invalidate();
        check(batch.All(x => x.Token.IsCancellationRequested), "clear cancels every load");

        var temp = Directory.CreateTempSubdirectory("HyPlayer-audio-");
        try
        {
            const string id = "9007199254740993";
            const string uid = "703";
            var root = await StorageFolder.GetFolderFromPathAsync(temp.FullName);
            var bytes = Enumerable.Range(0, 8192).Select(i => (byte)(i % 233)).ToArray();
            var legacy = Path.Combine(temp.FullName, id + ".cache");
            await File.WriteAllBytesAsync(legacy, new byte[] { 3, 5 });
            var writes = 0;
            async Task Write(StorageFile file, CancellationToken cancel)
            {
                writes++;
                check(file.Name.EndsWith(".part"), "writes to private temporary file");
                await File.WriteAllBytesAsync(file.Path, bytes, cancel);
            }
            var token = requests.Begin().Token;
            Task<StorageFile> Open(string owner = uid, string quality = "standard") =>
                PlaybackCache.GetAsync(root, owner, id, quality, bytes.Length, false, Write, token);
            var first = await Open();
            var hit = await Open();
            // A WinRT rename can return the same path with a different drive-letter casing.
            check(first != null && hit != null && hit.IsEqual(first) && writes == 1 &&
                (await File.ReadAllBytesAsync(first.Path)).SequenceEqual(bytes), "cache publishes once after validation");
            check(new FileInfo(legacy).Length == 2, "legacy file untouched");
            var other = await Open("guest");
            var alternate = await Open(uid, "lossless");
            check(writes == 3 && other != null && alternate != null && !other.IsEqual(first) && !alternate.IsEqual(first), "quality and owner isolated");
            foreach (var invalid in new[] { "", "../outside", "hi/res", "a.b", new string('x', 25), "1:2" })
                check(await Open(uid, invalid) == null && writes == 3, "invalid quality rejected");
            check(await Open("../guest") == null, "invalid account rejected");
            check(!PlaybackCache.Eligible(uid, "../1", "standard", 10, false) &&
                !PlaybackCache.Eligible(uid, id, "standard", 0, false) &&
                !PlaybackCache.Eligible(uid, id, "standard", PlaybackCache.MaxBytes + 1, false), "invalid cache keys and size");
            check(await PlaybackCache.GetAsync(root, uid, id, "standard", bytes.Length, true, Write, token) == null,
                "trial never uses full cache");
            var partial = await PlaybackCache.GetAsync(root, uid, id, "higher", bytes.Length, false,
                (file, ct) => File.WriteAllBytesAsync(file.Path, new byte[] { 5 }, ct), token);
            check(partial == null, "short file cannot become playable");
            var failure = await PlaybackCache.GetAsync(root, uid, id, "higher", bytes.Length, false,
                (_, _) => throw new IOException("disk unavailable"), token);
            check(failure == null && writes == 3, "failed cache falls back without second resolve");
            var began = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var loading = PlaybackCache.GetAsync(root, uid, id, "higher", bytes.Length, false, async (file, ct) =>
            {
                await File.WriteAllBytesAsync(file.Path, bytes, ct);
                began.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
            }, token);
            await began.Task.WaitAsync(TimeSpan.FromSeconds(4));
            requests.Invalidate();
            var canceled = false;
            try { await loading; }
            catch (OperationCanceledException) { canceled = true; }
            check(canceled && !Directory.EnumerateFiles(temp.FullName, "*.part", SearchOption.AllDirectories).Any(),
                "selection change cancels download and removes partial file");
            check(Directory.EnumerateFiles(temp.FullName, "*.cache", SearchOption.AllDirectories).Count() == 4,
                "only successful, complete files remain");
        }
        finally { temp.Delete(true); }
    }
}
