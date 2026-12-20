using HyPlayer.HyPlayControl;

internal static class FeedTests
{
    private sealed record Track(string Id, string Title = "");

    internal static void Run(Action<bool, string> check)
    {
        var normal = new List<Track> { new("13"), new("42", "first"), new("42", "second"), new(null, "local") };
        var shuffle = new[] { 2, 1, 3, 0 };
        var current = normal[2];
        var saved = new PlaybackFeed<Track>(normal, shuffle, 2, TimeSpan.FromSeconds(19), "atlas", 10, false);
        normal.Clear();
        Array.Reverse(shuffle);
        check(saved.Account == 10 && saved.Index == 2 && saved.Origin == "atlas" && !saved.HistorySuppressed &&
              saved.Previous.Length == 4 && ReferenceEquals(current, saved.Previous[saved.Index]) &&
              saved.Order.SequenceEqual(new[] { 2, 1, 3, 0 }) && saved.Position == TimeSpan.FromSeconds(19),
              "FM holds original instances, ordering, source, cursor and timestamp separately");
        var vacant = new PlaybackFeed<Track>(normal, shuffle, 3, TimeSpan.MaxValue, "none", 11, true);
        check(vacant.Index == -1 && vacant.Position == TimeSpan.Zero && vacant.Order.Length == 0,
            "empty or invalid previous slots have no fabricated cursor");
        var batch = PlaybackFeed<Track>.Prepare(new Track[]
        {
            new("-1", "already playing"), new("42"), new("-1", "intro A"), new("34"),
            new("-1", "duplicate A"), new("34"), null, new("0"),
            new("-1", "intro B"), new("46"), new("-1", "orphan")
        }, item => item.Id, "42");
        check(batch.Select(item => item.Id).SequenceEqual(new[] { "-1", "34", "-1", "46" }) &&
              batch[0].Title == "intro A" && batch[2].Title == "intro B",
            "no orphan announcements or immediate duplicates");
        check(PlaybackFeed<Track>.Append(normal, new List<Track>()) == -1 && normal.Count == 0,
            "no transition on an empty batch");
        for (var i = 0; i < 400; i++)
        {
            var next = PlaybackFeed<Track>.Append(normal, batch);
            check(normal.Count <= 104 && next == normal.Count - batch.Count &&
                  ReferenceEquals(normal[next], batch[0]), "advance to each batch once without growing the list forever");
        }
        check(saved.Previous[2].Title == "second" && saved.Previous[3].Title == "local",
            "feed never appended or trimmed the caller's queue");
    }
}
