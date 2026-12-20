using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace HyPlayer.HyPlayControl;

// A playback scan must work with a read-only file grant. Use a separate read-only TagLib
// adapter so a scan cannot open a write handle or change sharing on the user's audio file.
internal static class LocalAudioCatalog
{
    internal const uint PageSize = 64;

    private sealed class Reader : TagLib.File.IFileAbstraction
    {
        internal Reader(string name, Stream stream) { Name = name; ReadStream = stream; }
        public string Name { get; }
        public Stream ReadStream { get; }
        public Stream WriteStream => throw new NotSupportedException("读取标签时不写入音频文件。");
        public void CloseStream(Stream stream) { } // Lifetime belongs to ReadAsync, including exceptions.
    }

    internal static async Task<T> ReadAsync<T>(StorageFile file, Func<TagLib.File, T> project, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = await file.OpenStreamForReadAsync();
        token.ThrowIfCancellationRequested();
        return await Task.Run(() =>
        {
            using var tags = TagLib.File.Create(new Reader(file.Name, stream));
            token.ThrowIfCancellationRequested();
            return project(tags);
        }, token);
    }

    // Short pages and duplicate rows are permitted. Advance by consumed files and stop
    // if a provider repeats a page. Do not coalesce files from separate folders by title.
    internal static async Task<int> ScanAsync<T>(
        Func<uint, uint, CancellationToken, Task<IReadOnlyList<StorageFile>>> fetch,
        Func<StorageFile, CancellationToken, Task<T>> read,
        Action<T> publish, CancellationToken token) where T : class
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failed = 0;
        uint offset = 0;
        for (;;)
        {
            token.ThrowIfCancellationRequested();
            var files = await fetch(offset, PageSize, token);
            token.ThrowIfCancellationRequested();
            if (files == null || files.Count > PageSize) throw new IOException("无法取得文件清单。");
            if (files.Count == 0) return failed;
            var progressed = false;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                T row;
                try
                {
                    if (file == null) { failed++; continue; }
                    var path = file.Path;
                    if (!string.IsNullOrEmpty(path) && !seen.Add(path)) continue;
                    progressed = true;
                    row = await read(file, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception) { failed++; continue; }
                token.ThrowIfCancellationRequested();
                if (row == null) failed++;
                else publish(row);
            }
            if (!progressed) throw new IOException("文件列表没有更新。");
            offset = checked(offset + (uint)files.Count);
            await Task.Yield();
        }
    }
}
