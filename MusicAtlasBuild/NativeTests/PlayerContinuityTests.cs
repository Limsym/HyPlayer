using System.Diagnostics;
using System.Text.Json;
using HyPlayer.HyPlayControl;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

// Opt in with --continuity=SECONDS. Exercise the real Windows transport, media owners and
// dispatch guards without package registration, SMTC takeover, network, or user audio.
internal static class PlayerContinuityTests
{
    private static void Expect(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    private static void Record(object value) => Console.WriteLine(JsonSerializer.Serialize(value));

    public static async Task RunAsync(int seconds)
    {
        var root = Directory.CreateTempSubdirectory("HyPlayer-continuity-");
        try
        {
            var rates = new[] { 44100, 48000, 44100, 48000, 44100 };
            var durations = new[] { 4, 7, 9, 6, 11 };
            var files = new StorageFile[rates.Length];
            var lengths = new int[rates.Length];
            for (var i = 0; i < rates.Length; i++)
            {
                var bytes = MediaTests.MakeWave(rates[i], durations[i]);
                Array.Clear(bytes, 44, bytes.Length - 44);
                var path = Path.Combine(root.FullName, $"silent-{i}.wav");
                await File.WriteAllBytesAsync(path, bytes);
                files[i] = await StorageFile.GetFileFromPathAsync(path);
                lengths[i] = bytes.Length;
            }

            using var process = Process.GetCurrentProcess();
            using var player = new MediaPlayer { IsMuted = true, Volume = 0, AutoPlay = false, IsLoopingEnabled = false };
            player.CommandManager.IsEnabled = false;
            var clock = player.PlaybackSession;
            var loads = new PlaybackRequests();
            var transport = new PlaybackControls(player, loads, () => 0);
            var watch = Stopwatch.StartNew();
            var accepted = 0;
            var starts = 0;
            var ends = 0;
            var totalMedia = 0;
            var ignored = 0;
            var generation = 0;
            MediaSource source = null;
            TaskCompletionSource<bool> signal = null;
            Exception error = null;
            void Fail(Exception ex)
            {
                Interlocked.CompareExchange(ref error, ex, null);
                Volatile.Read(ref signal)?.TrySetException(ex);
            }
            void Announce()
            {
                if (transport.FirstPlay(source, generation)) Interlocked.Increment(ref starts);
            }
            player.SourceChanged += async (sender, _) =>
            {
                try
                {
                    var current = source;
                    var version = generation;
                    if (current == null || !ReferenceEquals(sender.Source, current)) return;
                    if (!transport.Attach(current, version))
                    {
                        Interlocked.Increment(ref ignored);
                        return;
                    }
                    Expect(!transport.Attach(current, version), "duplicate attach");
                    Interlocked.Increment(ref accepted);
                    await transport.PlayAsync(true, .08);
                    Announce();
                }
                catch (Exception ex) { Fail(ex); }
            };
            clock.PlaybackStateChanged += (session, _) =>
            {
                try { if (session.PlaybackState == MediaPlaybackState.Playing) Announce(); }
                catch (Exception ex) { Fail(ex); }
            };
            player.MediaFailed += (_, args) => Fail(new IOException("MediaFailed " + args.Error));
            player.MediaEnded += (sender, _) =>
            {
                try
                {
                    var current = source;
                    var version = generation;
                    if (!ReferenceEquals(current, sender.Source) || !transport.Complete(current, version)) return;
                    Expect(!transport.Complete(current, version), "duplicate completion");
                    Expect(!transport.FirstPlay(current, version), "post-end announcement");
                    Interlocked.Increment(ref ends);
                    signal.TrySetResult(true);
                }
                catch (Exception ex) { Fail(ex); }
            };

            Record(new { startedUtc = DateTimeOffset.UtcNow, seconds, rates, durations, muted = player.IsMuted });
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                if (error != null) throw error;
                var index = generation % rates.Length;
                var route = generation % 3;
                var file = files[index];
                var expected = lengths[index];
                var request = loads.Begin();
                transport.Fade.Reset(1);
                player.Source = null;
                var step = Stopwatch.StartNew();
                async Task<IRandomAccessStreamWithContentType> Read(CancellationToken token)
                    => await file.OpenReadAsync().AsTask(token);
                using var media = await PlaybackMedia.OpenAsync(new Uri(file.Path), route == 0 ? file : null,
                    expected, route == 1 ? Read : null, request.Token);
                var openMs = step.ElapsedMilliseconds;
                source = media.Source;
                Expect(source.IsOpen && Math.Abs((source.Duration?.TotalSeconds ?? 0) - durations[index]) < .02,
                    "source duration");
                Interlocked.Increment(ref generation);
                signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                source.CustomProperties.Add("continuity", generation);
                player.Source = source;
                loads.Finish(request);

                // No timeout-driven advance. A missing end event, stall or wrong source fails the run.
                var previous = TimeSpan.Zero;
                var advances = 0;
                while (!signal.Task.IsCompleted && step.Elapsed.TotalSeconds < durations[index] + 10)
                {
                    var next = await Task.WhenAny(signal.Task, Task.Delay(250));
                    if (next == signal.Task) break;
                    Expect(ReferenceEquals(player.Source, source) && source.IsOpen && player.IsMuted, "source identity");
                    Expect(ReferenceEquals(clock, player.PlaybackSession), "session identity");
                    var position = clock.Position;
                    if (position > previous) advances++;
                    previous = position;
                    if (clock.PlaybackState == MediaPlaybackState.Playing)
                        await transport.UpdateTailAsync(.12, generation % 2 == 0);
                }
                await signal.Task.WaitAsync(TimeSpan.FromSeconds(1));
                if (error != null) throw error;
                Expect(accepted == generation && starts == generation && ends == generation, "event counts");
                Expect(advances > 5 && previous.TotalSeconds >= durations[index] - 1.5, "progress");
                totalMedia += durations[index];
                source = null;
                player.Source = null;
                process.Refresh();
                Record(new
                {
                    slot = index, rate = rates[index], route = new[] { "disk", "memory", "uri" }[route],
                    openMs, elapsedMs = watch.ElapsedMilliseconds, cycleMs = step.ElapsedMilliseconds,
                    totalMedia, accepted, starts, ends, ignored, advances,
                    privateKiB = process.PrivateMemorySize64 / 1024, handles = process.HandleCount
                });
            }
            loads.Invalidate();
            transport.Fade.Reset(0);
            player.Pause();
            if (error != null) throw error;
            Record(new { finished = true, elapsedMs = watch.ElapsedMilliseconds, totalMedia, accepted, starts, ends, ignored });
        }
        finally { root.Delete(true); }
    }
}
