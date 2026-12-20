using System.Diagnostics;
using HyPlayer.HyPlayControl;
using Windows.Media.Playback;
using Windows.Storage;

internal static class PlayerDeviceTests
{
    // The clock and events must come from a real Windows player. Silence it at the source and at
    // the player, and opt out of desktop media transport without touching system or device volume.
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("HyPlayer-clock-");
        try
        {
            var path = Path.Combine(temp.FullName, "clock.wav");
            var audio = MediaTests.MakeWave(48000, 3);
            Array.Clear(audio, 44, audio.Length - 44);
            await File.WriteAllBytesAsync(path, audio);
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var owned = await PlaybackMedia.OpenAsync(new Uri(path), file, audio.Length, null, CancellationToken.None);
            using var player = new MediaPlayer { AutoPlay = false, IsMuted = true, Volume = 0, IsLoopingEnabled = false };
            player.CommandManager.IsEnabled = false;
            var clock = player.PlaybackSession;
            var requests = new PlaybackRequests();
            var level = .28;
            var controls = new PlaybackControls(player, requests, () => level);
            var selecting = requests.Begin();
            check(controls.CanPause, "pending request can be paused from the UI");
            var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var seeked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string failure = null;
            player.SourceChanged += (sender, _) =>
            {
                if (sender.Source == null) return;
                var owns = ReferenceEquals(sender.Source, owned.Source);
                events.Enqueue("source");
                changed.TrySetResult(owns);
            };
            player.MediaOpened += (_, _) => events.Enqueue("open");
            player.MediaEnded += (_, _) => { events.Enqueue("end"); ended.TrySetResult(true); };
            player.MediaFailed += (_, error) => failure = error.Error.ToString();
            clock.PlaybackStateChanged += (s, _) => events.Enqueue(s.PlaybackState.ToString());
            clock.SeekCompleted += (_, _) => seeked.TrySetResult(true);
            async Task WaitFor(Func<bool> condition, string message)
            {
                var timer = Stopwatch.StartNew();
                while (failure == null && !condition() && timer.Elapsed < TimeSpan.FromSeconds(6))
                    await Task.Delay(20);
                check(failure == null && condition(), message + " " + failure + " " + string.Join(",", events));
            }

            try
            {
                player.Source = owned.Source;
                check(await changed.Task.WaitAsync(TimeSpan.FromSeconds(5)), "player source identity");
                await Task.Delay(150);
                check(!controls.FirstPlay(owned.Source, 1), "no recent playback while merely selected");
                check(clock.PlaybackState != MediaPlaybackState.Playing, "attaching a source is silent");
                await controls.PlayAsync(true, .075);
                requests.Finish(selecting);
                await WaitFor(() => clock.PlaybackState == MediaPlaybackState.Playing &&
                    clock.Position >= TimeSpan.FromMilliseconds(220), "actual Windows clock started");
                check(!controls.FirstPlay(null, 1) && !controls.FirstPlay(owned.Source, 0) &&
                    controls.FirstPlay(owned.Source, 1) && !controls.FirstPlay(owned.Source, 1), "one announcement at first play");
                check(controls.CanPause && Math.Abs(player.Volume - level) < .002, "actual fade-in ends at chosen level");
                var slowPause = controls.PauseAsync(1);
                check(!controls.CanPause && controls.Fade.Moving, "button changes immediately during pause fade");
                await controls.PlayAsync(false, .05);
                check(!await slowPause && controls.CanPause, "resume cancels pause on real player");
                var skip = controls.PrepareSkipAsync(1);
                check(await controls.PauseAsync(.045) && !await skip, "pause outranks pending skip");
                await WaitFor(() => clock.PlaybackState == MediaPlaybackState.Paused, "actual Windows player paused");
                var paused = clock.Position;
                await Task.Delay(220);
                var drift = (clock.Position - paused).Duration().TotalMilliseconds;
                check(drift < 120, "pause stabilizes position");
                check(clock.CanSeek, "actual Windows player seekable");
                clock.Position = PlaybackOrder.ClampSeek(TimeSpan.FromMilliseconds(1730), clock.NaturalDuration);
                await seeked.Task.WaitAsync(TimeSpan.FromSeconds(4));
                var target = clock.Position.TotalMilliseconds;
                check(Math.Abs(target - 1730) < 100 && clock.PlaybackState == MediaPlaybackState.Paused,
                    "seek while paused remains silent");
                await controls.PlayAsync(true, .05);
                check(clock.PlaybackState == MediaPlaybackState.Paused, "delayed source cannot override pause");
                level = .17;
                await controls.PlayAsync(false, .055);
                await WaitFor(() => clock.PlaybackState == MediaPlaybackState.Playing, "manual resume");
                check(Math.Abs(player.Volume - level) < .002 && player.IsMuted, "resumed at new level with mute preserved");
                check(!controls.FirstPlay(owned.Source, 1), "resume is not a new listen");
                var tail = controls.UpdateTailAsync(2, true);
                check(controls.Fade.Automatic, "automatic end fade starts");
                controls.CancelTail();
                await tail;
                check(!controls.Fade.Automatic && Math.Abs(player.Volume - level) < .002, "seek resets end fade");
                await controls.UpdateTailAsync(2, true);
                await ended.Task.WaitAsync(TimeSpan.FromSeconds(6));
                Console.WriteLine($"Windows MediaPlayer 48 kHz silent WAV paused={paused.TotalMilliseconds:F0} ms drift={drift:F0} ms seek={target:F0} ms {string.Join('>', events)}");
                check(failure == null && events.Count(x => x == "end") == 1 && events.Contains("open"), "finished exactly once");
            }
            finally
            {
                player.Pause();
                player.Source = null;
            }
        }
        finally { temp.Delete(true); }
    }
}
