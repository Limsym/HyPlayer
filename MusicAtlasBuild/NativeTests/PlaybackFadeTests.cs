using HyPlayer.HyPlayControl;

internal static class PlaybackFadeTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var request = new PlaybackRequests();
        var one = request.Begin();
        check(request.Loading && !request.Paused, "initial load intent");
        var two = request.Begin();
        request.Finish(one);
        check(request.Loading, "old completion cannot hide new loading state");
        request.Pause();
        check(two.Token.IsCancellationRequested && request.Paused && !request.Loading, "pause cancels pending load");
        check(!request.TryRecover(two.Version) && !request.TryRecover(request.Version), "pause suppresses late retries");
        request.Resume();
        var current = request.Version;
        check(request.TryRecover(current) && request.Recovering && !request.TryRecover(current), "single retry per load");
        request.Pause();
        check(!request.Recovering, "pause invalidates delayed recovery");
        var newest = request.Begin();
        request.Finish(newest);
        check(!request.Loading && !request.Paused && request.TryRecover(newest.Version), "new load independent of previous retry");
        request.FinishRecovery(current);
        check(request.Recovering, "stale handler cannot clear active recovery");
        request.FinishRecovery(newest.Version);
        check(!request.Recovering && !request.TryRecover(newest.Version), "retry stays bounded after completion");

        var fade = new PlaybackFade();
        var changes = new List<double>();
        void Record() { lock (changes) changes.Add(fade.Gain); }
        check(PlaybackFade.Seconds(double.PositiveInfinity) == 0 && PlaybackFade.Seconds(double.NaN) == 0 &&
              PlaybackFade.Seconds(12) == 10 && PlaybackFade.Unit(double.NaN) == 0, "invalid saved volumes and times");
        check(PlaybackFade.Interpolate(.2, true, 0, 0) == 1 && PlaybackFade.Interpolate(.8, false, 0, 0) == 0,
            "disabled effects apply immediately");
        foreach (var rising in new[] { false, true })
        {
            var previous = .65;
            for (var i = 0; i <= 1000; i++)
            {
                var g = PlaybackFade.Interpolate(.65, rising, i * .002, 1.7);
                check(g >= 0 && g <= 1 && (rising ? g >= previous : g <= previous), "bounded monotone fade");
                previous = g;
            }
        }
        var first = fade.MoveAsync(false, false, 8, () => true, Record);
        check(!first.IsCompleted && fade.Moving && !fade.Rising, "fade yields to controls");
        check(!await fade.MoveAsync(false, true, 0, () => true, Record), "end-of-track does not take over a button");
        check(await fade.MoveAsync(true, false, 0, () => true, Record), "reverse before fade-out completion");
        check(!await first && fade.Gain == 1 && !fade.Moving, "old pause dropped");
        var rapid = new List<Task<bool>>();
        for (var i = 0; i < 100; i++) rapid.Add(fade.MoveAsync(false, false, 5, () => true, Record));
        var final = fade.MoveAsync(false, false, .04, () => true, Record);
        check(await final && (await Task.WhenAll(rapid)).All(x => !x) && fade.Gain == 0,
            "one surviving manual advance");
        fade.Reset(1);
        var automatic = fade.MoveAsync(false, true, 2, () => true, Record, () => .7);
        check(Math.Abs(fade.Gain - .35) < .001 && fade.Automatic, "time remaining controls advanced fade");
        fade.Reset(1);
        check(!await automatic && fade.Gain == 1 && !fade.Automatic, "seek cancels the old tail fade");
        check(await fade.MoveAsync(false, true, 1, () => true, Record, () => -.05), "advanced reaches zero");
        check(!await fade.MoveAsync(false, true, 1, () => true, Record), "one end fade per song");
        fade.Reset(.5);
        var late = fade.MoveAsync(true, false, .2, () => false, Record);
        check(!await late && !fade.Moving && fade.Gain == .5, "stale source rejected");
        var reentrant = await fade.MoveAsync(false, false, 0, () => true, () => fade.Reset(1));
        check(!reentrant && fade.Gain == 1, "callback selection never executes obsolete action");
        check(changes.All(x => x >= 0 && x <= 1), "all player volume writes bounded");
    }
}
