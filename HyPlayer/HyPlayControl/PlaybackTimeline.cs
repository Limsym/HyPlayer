using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace HyPlayer.HyPlayControl;

// Ordinary timed lyrics use the same millisecond and translation rules on Windows and Android.
// Karaoke timing continues to use the existing per-word parser.
internal static class PlaybackTimeline
{
    private static readonly Regex Timestamp = new(@"\[([0-9]{1,4}):([0-5]?[0-9])(?:[.:]([0-9]{1,3}))?\]");
    private static readonly Regex Offset = new(@"(?im)^\s*\[offset:\s*([+-]?[0-9]{1,7})\s*\]");
    private static readonly Regex Metadata = new(@"^\s*(?:\[[A-Za-z]+:.*\]|\{.*\})\s*$");
    private const int MaximumLines = 30000;
    internal static TimeSpan Duration(double milliseconds)
    {
        if (double.IsNaN(milliseconds) || milliseconds <= 0 || milliseconds >= TimeSpan.MaxValue.TotalMilliseconds)
            return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    internal static string Clock(TimeSpan value)
    {
        if (value <= TimeSpan.Zero) return "0:00";
        return value.TotalHours < 1 ? value.ToString(@"m\:ss", CultureInfo.InvariantCulture) :
            ((int)value.TotalHours).ToString(CultureInfo.InvariantCulture) + value.ToString(@"\:mm\:ss", CultureInfo.InvariantCulture);
    }

    internal static double Percent(TimeSpan position, double total) =>
        total > 0 && !double.IsInfinity(total) ? Math.Max(0, Math.Min(100, position.TotalMilliseconds * 100 / total)) : 0;

    internal sealed class Row
    {
        public long Time;
        public string Text;
    }

    public static List<Row> Parse(string text, bool allowPlain = false)
    {
        var result = new List<Row>();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2 * 1024 * 1024) return result;
        text = text.TrimStart('\uFEFF');
        var offset = Offset.Match(text);
        long.TryParse(offset.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var shift);
        var groups = new SortedDictionary<long, List<string>>();
        var plain = new List<string>();
        foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (groups.Count >= MaximumLines) break;
            if (line.Length > 16384 || Metadata.IsMatch(line)) continue;
            var matches = Timestamp.Matches(line);
            if (matches.Count == 0)
            {
                if (allowPlain && plain.Count < MaximumLines && !string.IsNullOrWhiteSpace(line)) plain.Add(line.Trim());
                continue;
            }
            var value = Timestamp.Replace(line, "").Trim();
            if (value.Length == 0) continue;
            foreach (Match stamp in matches)
            {
                var minutes = long.Parse(stamp.Groups[1].Value, CultureInfo.InvariantCulture);
                var seconds = long.Parse(stamp.Groups[2].Value, CultureInfo.InvariantCulture);
                var fraction = long.Parse(stamp.Groups[3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
                var time = Math.Max(0, (minutes * 60 + seconds) * 1000 + fraction - shift);
                if (!groups.TryGetValue(time, out var lines)) groups[time] = lines = new List<string>();
                if (lines.Count < 32 && !lines.Contains(value)) lines.Add(value);
                if (groups.Count >= MaximumLines) break;
            }
        }
        foreach (var group in groups)
            result.Add(new Row { Time = group.Key, Text = string.Join("\n", group.Value) });
        if (result.Count == 0 && plain.Count > 0)
            result.Add(new Row { Time = 0, Text = string.Join("\n", plain) });
        return result;
    }

    // Reserve exact timestamps before distributing nearby translations. One translated line
    // can match at most one original, including within dense clusters of short vocal phrases.
    public static string[] Align(IList<long> originals, IEnumerable<Row> translations)
    {
        var remaining = translations.ToDictionary(row => row.Time, row => row.Text);
        var result = new string[originals.Count];
        bool Assign(int slot, long time)
        {
            if (!remaining.TryGetValue(time, out var words)) return false;
            result[slot] = words;
            remaining.Remove(time);
            return true;
        }
        for (var i = 0; i < originals.Count; i++) Assign(i, originals[i]);
        for (var i = 0; i < originals.Count && remaining.Count > 0; i++)
        {
            if (result[i] != null) continue;
            for (var distance = 1; distance <= 60; distance++)
                if (Assign(i, originals[i] - distance) || Assign(i, originals[i] + distance)) break;
        }
        return result;
    }

    public static int Active<T>(IList<T> lines, Func<T, TimeSpan> start, TimeSpan position, int previous)
    {
        if (previous >= 0 && previous < lines.Count && start(lines[previous]) <= position &&
            (previous + 1 == lines.Count || start(lines[previous + 1]) > position)) return previous;
        var left = 0;
        var right = lines.Count;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (start(lines[middle]) <= position) left = middle + 1;
            else right = middle;
        }
        return left - 1;
    }
}
