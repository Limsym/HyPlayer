using HyPlayer.HyPlayControl;
using Windows.Storage;
using Windows.Storage.Search;

internal static class LocalAudioCatalogTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("HyPlayer-local-");
        try
        {
            var bytes = MediaTests.MakeWave(44100, 1);
            var first = Path.Combine(temp.FullName, "一.wav");
            var second = Path.Combine(temp.CreateSubdirectory("next").FullName, "一.wav");
            await File.WriteAllBytesAsync(first, bytes);
            await File.WriteAllBytesAsync(second, bytes);
            var a = await StorageFile.GetFileFromPathAsync(first);
            var b = await StorageFile.GetFileFromPathAsync(second);
            using (var denyWrites = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var duration = await LocalAudioCatalog.ReadAsync(a, tag => tag.Properties.Duration, CancellationToken.None);
                check(Math.Abs(duration.TotalMilliseconds - 1000) < 10, "read-only WAV metadata without write access");
            }
            check(File.ReadAllBytes(first).SequenceEqual(bytes), "read-only tag scan preserves the file");
            var items = new List<string>();
            var calls = new List<uint>();
            var skipped = await LocalAudioCatalog.ScanAsync((offset, count, token) =>
            {
                calls.Add(offset);
                return Task.FromResult<IReadOnlyList<StorageFile>>(offset switch
                {
                    0 => new[] { a },
                    1 => new[] { a, b },
                    _ => Array.Empty<StorageFile>()
                });
            }, (file, _) => Task.FromResult(file.Path), items.Add, CancellationToken.None);
            check(calls.SequenceEqual(new uint[] { 0, 1, 3 }) && items.SequenceEqual(new[] { first, second }) && skipped == 0,
                "short page, duplicate path, two folders with the same title");

            var folder = await StorageFolder.GetFolderFromPathAsync(temp.FullName);
            var query = folder.CreateFileQueryWithOptions(new QueryOptions(CommonFileQuery.DefaultQuery, new[] { ".wav" })
                { FolderDepth = FolderDepth.Deep, IndexerOption = IndexerOption.DoNotUseIndexer });
            items.Clear();
            var realCalls = 0;
            var actual = new List<StorageFile>();
            skipped = await LocalAudioCatalog.ScanAsync(async (offset, count, token) =>
            {
                realCalls++;
                return await query.GetFilesAsync(offset, 1).AsTask(token);
            }, (file, _) => Task.FromResult(file), actual.Add, CancellationToken.None);
            Console.WriteLine($"Local WinRT files={actual.Count} pages={realCalls} skipped={skipped}");
            check(skipped == 0 && actual.Count == 2 && actual.Any(f => f.IsEqual(a)) &&
                  actual.Any(f => f.IsEqual(b)) && realCalls == 3,
                "real WinRT paging loads both folders without an index");

            items.Clear();
            skipped = await LocalAudioCatalog.ScanAsync((offset, _, _) =>
                Task.FromResult<IReadOnlyList<StorageFile>>(offset == 0 ? new[] { a, b } : Array.Empty<StorageFile>()),
                (file, _) => file == a ? throw new IOException() : Task.FromResult(file.Path), items.Add, CancellationToken.None);
            check(skipped == 1 && items.SequenceEqual(new[] { second }), "one unreadable file does not stop a page");
            using var stop = new CancellationTokenSource();
            items.Clear();
            try
            {
                await LocalAudioCatalog.ScanAsync((offset, _, _) =>
                    Task.FromResult<IReadOnlyList<StorageFile>>(new[] { a, b }), (file, _) =>
                    {
                        if (file == b) stop.Cancel();
                        return Task.FromResult(file.Path);
                    }, items.Add, stop.Token);
                check(false, "late result must not publish");
            }
            catch (OperationCanceledException) { check(items.SequenceEqual(new[] { first }), "local scan canceled before second result"); }
            items.Clear();
            try
            {
                await LocalAudioCatalog.ScanAsync((offset, _, _) =>
                    Task.FromResult<IReadOnlyList<StorageFile>>(new[] { a }),
                    (file, _) => Task.FromResult(file.Path), items.Add, CancellationToken.None);
                check(false, "repeating page must stop");
            }
            catch (IOException) { check(items.Count == 1, "stalled local provider guarded"); }
        }
        finally { temp.Delete(true); }
    }
}
