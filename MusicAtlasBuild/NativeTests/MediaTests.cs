using HyPlayer.HyPlayControl;
using Windows.Storage;
using Windows.Storage.Streams;

internal static class MediaTests
{
    // No network, UI, package registration, or audible output. Exercise Windows' actual source demuxer.
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("HyPlayer-decode-");
        try
        {
            var root = await StorageFolder.GetFolderFromPathAsync(temp.FullName);
            var path = Path.Combine(temp.FullName, "test.wav");
            var pcm = MakeWave(44100, 2);
            await File.WriteAllBytesAsync(path, pcm);
            var wav = await root.GetFileAsync("test.wav");
            var direct = new Uri(path);
            var token = CancellationToken.None;
            var loads = 0;
            async Task<IRandomAccessStreamWithContentType> Read(CancellationToken ct)
            {
                loads++;
                return await wav.OpenReadAsync().AsTask(ct);
            }

            void AssertAudio(PlaybackMedia media, string source)
            {
                var length = media.Source.Duration?.TotalMilliseconds;
                Console.WriteLine($"WinRT MediaSource {source} duration={length} ms");
                check(media.Source.IsOpen &&
                      length >= 1990 && length <= 2010, source + " exposes two-second duration");
                media.Dispose();
                check(media.Source == null, source + " releases its source");
            }

            check(PlaybackMedia.WithinLimit((long)PlaybackCache.MaxPreloadBytes) &&
                !PlaybackMedia.WithinLimit((long)PlaybackCache.MaxPreloadBytes + 1) &&
                !PlaybackMedia.WithinLimit(long.MaxValue) && !PlaybackMedia.WithinLimit(-1) &&
                !PlaybackMedia.WithinLimit(0), "memory bound includes exactly 48 MiB");
            var file = await PlaybackCache.GetAsync(root, "guest", "100", "standard", pcm.Length, false,
                (destination, ct) => File.WriteAllBytesAsync(destination.Path, pcm, ct), token);
            check(file?.FileType == ".cache", "real cache with non-media extension");
            // A nonexistent fallback proves that the bytes actually open directly from cache / memory.
            var missing = new Uri(Path.Combine(temp.FullName, "missing.wav"));
            using (var cached = await PlaybackMedia.OpenAsync(missing, file, pcm.Length, Read, token))
                AssertAudio(cached, "disk");
            check(loads == 0, "no preload on cache hit");
            using (var memory = await PlaybackMedia.OpenAsync(missing, null, pcm.Length, Read, token))
                AssertAudio(memory, "memory");
            check(loads == 1, "memory stream loaded once");
            using (var skip = await PlaybackMedia.OpenAsync(direct, null, long.MaxValue, Read, token))
                AssertAudio(skip, "oversize-direct");
            check(loads == 1, "oversized never opened for preload");
            using (var mismatch = await PlaybackMedia.OpenAsync(direct, null, pcm.Length + 1, Read, token))
                AssertAudio(mismatch, "length-mismatch-direct");
            check(loads == 2, "declared length checked once");
            await File.WriteAllBytesAsync(file.Path, new byte[pcm.Length]);
            using (var broken = await PlaybackMedia.OpenAsync(direct, file, pcm.Length, null, token))
                AssertAudio(broken, "invalid-cache-direct");
            using var cancel = new CancellationTokenSource();
            bool canceled = false;
            try
            {
                using var stale = await PlaybackMedia.OpenAsync(direct, null, pcm.Length, ct =>
                {
                    cancel.Cancel();
                    throw new IOException();
                }, cancel.Token);
            }
            catch (OperationCanceledException) { canceled = true; }
            check(canceled, "cancellation suppresses stream fallback");
        }
        finally { temp.Delete(true); }
    }

    internal static byte[] MakeWave(int rate, int seconds)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var count = rate * seconds;
        writer.Write("RIFF"u8);
        writer.Write(36 + count * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(2 * rate);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(count * 2);
        for (var i = 0; i < count; i++) writer.Write((short)(300 * Math.Sin(2 * Math.PI * i * 220 / rate)));
        writer.Flush();
        return stream.ToArray();
    }
}
