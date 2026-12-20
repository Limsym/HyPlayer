using HyPlayer.HyPlayControl;

internal static class PlaybackLikeTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var likes = new PlaybackLikes();
        likes.Reset(1);
        check(!likes.Ready && likes.BeginChange(1, "99") == null, "no mutation before loaded");
        check(likes.BeginLoad(1) && !likes.BeginLoad(1) && !likes.FinishLoad(1, null), "load failed");
        check(likes.BeginLoad(1), "retry after failure");
        likes.Reset(2);
        check(likes.BeginLoad(2) && !likes.FinishLoad(1, new[] { "91" }), "ignore old account response");
        check(likes.FinishLoad(2, new[] { "9007199254740993", "42", "42", "0", "", "91x" }) &&
              likes.Snapshot().Length == 2 && likes.Contains("9007199254740993"), "stable IDs and deduplication");
        check(likes.BeginChange(1, "7") == null && likes.BeginChange(2, "../7") == null, "reject bad targets");
        var a = likes.BeginChange(2, "42");
        var b = likes.BeginChange(2, "73");
        check(a != null && !a.Like && b != null && b.Like && likes.BeginChange(2, "42") == null, "distinct pending changes");
        check(likes.Complete(b, true) && likes.Complete(a, true) && !likes.Contains("42") && likes.Contains("73"),
            "out of order replies stay on their respective songs");
        var failed = likes.BeginChange(2, "73");
        check(!likes.Complete(failed, false) && likes.Contains("73"), "rejected change keeps red heart");
        var old = likes.BeginChange(2, "73");
        likes.Reset(3);
        check(likes.BeginLoad(3) && likes.FinishLoad(3, Array.Empty<string>()), "empty library");
        var sim = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => likes.BeginChange(3, "73"))));
        var winner = sim.Single(x => x != null);
        check(winner.Like && !likes.Complete(old, true) && likes.Complete(winner, true) && likes.Contains("73"),
            "old response cannot consume a new account's pending action");
        check(!likes.Complete(winner, true) && likes.Snapshot().SequenceEqual(new[] { "73" }), "acknowledged once");
        likes.ObserveChange(2, new[] { "73" }, false);
        check(likes.Contains("73"), "stale playlist edit ignored");
        likes.ObserveChange(3, new[] { "73" }, false);
        likes.ObserveChange(3, new[] { "49", "049" }, true);
        check(likes.Snapshot().SequenceEqual(new[] { "49" }), "only confirmed exact playlist songs are synced");
    }
}
