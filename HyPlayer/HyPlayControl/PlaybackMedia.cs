using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Storage;
using Windows.Storage.Streams;

namespace HyPlayer.HyPlayControl;

// Own the preloaded stream for exactly as long as the source. All routes must open successfully
// before the player can see them. If an optional optimization fails, stream the same authorized URI.
internal sealed class PlaybackMedia : IDisposable
{
    internal MediaSource Source { get; private set; }
    private readonly InMemoryRandomAccessStream _buffer;

    private PlaybackMedia(MediaSource source, InMemoryRandomAccessStream buffer = null)
    {
        Source = source;
        _buffer = buffer;
    }

    internal static bool WithinLimit(long expected) =>
        expected > 0 && (ulong)expected <= PlaybackCache.MaxPreloadBytes;

    internal static async Task<PlaybackMedia> OpenAsync(Uri uri, StorageFile cache, long expected,
        Func<CancellationToken, Task<IRandomAccessStreamWithContentType>> preload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (cache != null || preload != null && WithinLimit(expected))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                if (cache != null)
                {
                    var cached = new PlaybackMedia(MediaSource.CreateFromStorageFile(cache));
                    return await cached.OpenSourceAsync(limit.Token);
                }
                using var input = await preload(limit.Token);
                if (input != null && input.Size == (ulong)expected)
                {
                    var prepared = await CopyAsync(input, (ulong)expected, limit.Token);
                    return await prepared.OpenSourceAsync(limit.Token);
                }
            }
            catch (Exception)
            {
                // A user selection supersedes *every* path, including direct streaming.
                token.ThrowIfCancellationRequested();
            }
        }

        token.ThrowIfCancellationRequested();
        var direct = new PlaybackMedia(MediaSource.CreateFromUri(uri));
        return await direct.OpenSourceAsync(token);
    }

    private static async Task<PlaybackMedia> CopyAsync(IRandomAccessStreamWithContentType input,
        ulong count, CancellationToken token)
    {
        var memory = new InMemoryRandomAccessStream();
        try
        {
            input.Seek(0);
            var copied = await RandomAccessStream.CopyAsync(input, memory, count).AsTask(token);
            token.ThrowIfCancellationRequested();
            if (copied != count || memory.Size != count) throw new InvalidOperationException("音频预加载不完整。");
            memory.Seek(0);
            return new PlaybackMedia(MediaSource.CreateFromStream(memory, input.ContentType), memory);
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

    private async Task<PlaybackMedia> OpenSourceAsync(CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            await Source.OpenAsync().AsTask(token);
            token.ThrowIfCancellationRequested();
            if (!Source.IsOpen) throw new InvalidOperationException("音频无法打开。");
            return this;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        var source = Source;
        if (source == null) return;
        Source = null;
        try { source.Dispose(); }
        finally { _buffer?.Dispose(); }
    }
}
