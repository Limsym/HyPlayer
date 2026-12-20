using HyPlayer.HyPlayControl;

internal static class TimelineTests
{
    public static void Run(Action<bool, string> check)
    {
        var rows = PlaybackTimeline.Parse("\uFEFF[ar:甲]\n[offset:-180]\n[00:00.1][00:01.10]你好\r\n[00:01.100]第二行\n[00:01.1]你好\n[03:08:021]尾字");
        check(rows.Count == 3 && rows[0].Time == 280 && rows[1].Time == 1280 &&
            rows[1].Text == "你好\n第二行" && rows[2].Text == "尾字" && rows[2].Time == 188201,
            "multi-stamp, signed offset, repeated lines, last character");
        rows = PlaybackTimeline.Parse("[offset:+300]\n[00:00.01]甲\n[00:03]乙\n[00:67.209]不合法");
        check(rows.Count == 2 && rows[0].Time == 0 && rows[1].Time == 2700, "clamp early lyric, reject invalid seconds");
        rows = PlaybackTimeline.Parse("  这是歌词  \r\n[by:作词者]\n{\"t\":10}\n第二行", true);
        check(rows.Count == 1 && rows[0].Text == "这是歌词\n第二行", "unsynchronized original lyrics");
        check(PlaybackTimeline.Parse(null).Count == 0 && PlaybackTimeline.Parse("no time").Count == 0 &&
            PlaybackTimeline.Parse(new string('a', 2097153), true).Count == 0, "empty or untrusted lyric payload");
        var aligned = PlaybackTimeline.Align(new long[] { 1000, 1045, 2000, 3010, 3061, 5010 }, PlaybackTimeline.Parse(
            "[00:01.045]精确\n[00:02.060]一\n[00:03.040]二\n[00:04.949]三"));
        check(aligned.SequenceEqual(new string[] { null, "精确", "一", "二", null, null }),
            "exact before adjacent, <=60 ms, no translation reuse");
        aligned = PlaybackTimeline.Align(new long[] { 80, 115 }, PlaybackTimeline.Parse("[00:00.060]前\n[00:00.100]后"));
        check(aligned[0] == "前" && aligned[1] == "后", "distance tie favours earlier line");

        var timeline = Enumerable.Range(0, 5000).Select(i => TimeSpan.FromMilliseconds((i / 2) * 123L)).ToArray();
        var random = new Random(6801);
        var previous = -1;
        foreach (var ms in Enumerable.Range(0, 20000).Select(_ => random.Next(-2000, 320000)))
        {
            var instant = TimeSpan.FromMilliseconds(ms);
            previous = PlaybackTimeline.Active(timeline, x => x, instant, previous);
            var expected = ms < 0 ? -1 : Math.Min(timeline.Length - 1, (ms / 123) * 2 + 1);
            check(previous == expected, "binary-search lyric after seek");
        }
        check(PlaybackTimeline.Active(Array.Empty<int>(), x => TimeSpan.FromMilliseconds(x), TimeSpan.Zero, 2) == -1, "no active lyric");
    }
}
