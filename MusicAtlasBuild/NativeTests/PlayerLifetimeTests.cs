using System.Diagnostics;
using System.Runtime.CompilerServices;
using HyPlayer.HyPlayControl;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

// Short, accelerated replacement stress. Forced collections belong only in this diagnostic
// process. Ordinary playback never calls this helper. Weak references detect retained sources.
internal static class PlayerLifetimeTests
{
    internal static async Task RunAsync(bool natural)
    {
        var root = Directory.CreateTempSubdirectory("HyPlayer-lifetime-");
        try
        {
            var media = MediaTests.MakeWave(44100, 2);
            Array.Clear(media, 44, media.Length - 44);
            var path = Path.Combine(root.FullName, "silent.wav");
            await File.WriteAllBytesAsync(path, media);
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var player = new MediaPlayer { IsMuted = true, AutoPlay = false, Volume = 0 };
            player.CommandManager.IsEnabled = false;
            using var process = Process.GetCurrentProcess();
            var refs = new List<WeakReference>();
            var failures = 0;
            player.MediaFailed += (_, _) => Interlocked.Increment(ref failures);
            int passes = natural ? 40 : 7;
            for (var pass = 1; pass <= passes; pass++)
            {
                for (var i = 0; i < 30; i++)
                    refs.Add(await ReplaceOneAsync(file, player, media.Length, i % 3));
                await Task.Delay(100);
                process.Refresh();
                var handles = process.HandleCount;
                var privateKiB = process.PrivateMemorySize64 / 1024;
                if (natural)
                {
                    Console.WriteLine($"sources={refs.Count} naturalHandles={handles} privateKiB={privateKiB} " +
                        $"weakAlive={refs.Count(w => w.IsAlive)} failures={failures} " +
                        $"gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)}");
                    if (failures != 0) throw new InvalidOperationException("Media failure");
                    if (pass < passes) continue;
                }
                // Natural mode does not intervene until the entire 1,200-source sample is recorded.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await Task.Delay(300);
                process.Refresh();
                var alive = refs.Count(w => w.IsAlive);
                Console.WriteLine($"sources={refs.Count} beforeHandles={handles} afterHandles={process.HandleCount} " +
                    $"beforeKiB={privateKiB} afterKiB={process.PrivateMemorySize64 / 1024} weakAlive={alive} failures={failures}");
                if (alive > 2 || failures != 0) throw new InvalidOperationException("Old media still retained or failed");
            }
        }
        finally { root.Delete(true); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> ReplaceOneAsync(StorageFile file, MediaPlayer player, int length, int route)
    {
        async Task<IRandomAccessStreamWithContentType> Read(CancellationToken token) => await file.OpenReadAsync().AsTask(token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var open = await PlaybackMedia.OpenAsync(new Uri(file.Path), route == 0 ? file : null,
            length, route == 1 ? Read : null, timeout.Token);
        var reference = new WeakReference(open.Source);
        try
        {
            player.Source = open.Source;
            player.Play();
            while (player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing ||
                   player.PlaybackSession.Position.TotalMilliseconds < 35)
                await Task.Delay(10, timeout.Token);
            return reference;
        }
        finally { player.Source = null; }
    }
}
