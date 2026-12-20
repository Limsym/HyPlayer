using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Pages;
using Windows.Data.Json;

namespace HyPlayer.HyPlayControl;

internal static class PlaybackHistory
{
    internal static List<string> ReadRecent(string text, bool songs)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 16000 || !JsonArray.TryParse(text, out var rows))
            return new List<string>();
        return Clean(rows.Where(v => v.ValueType == JsonValueType.String).Select(v => v.GetString()), songs);
    }

    internal static List<string> Clean(IEnumerable<string> items, bool songs)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var value = item.Trim();
            if ((songs && !MusicAtlasId.IsValid(value)) || value.Length > 256 || value.Any(char.IsControl) || !keys.Add(value))
                continue;
            result.Add(value);
            if (result.Count >= (songs ? 300 : 50)) break;
        }
        return result;
    }

    // Individual Windows settings values are size limited. Split an ordered list without cutting
    // a string or dropping the 10th entry when a full list receives one new song.
    internal static string[] EncodeRecent(IEnumerable<string> items, bool songs)
    {
        var parts = new List<string>();
        var row = new List<string>();
        var size = 2;
        foreach (var value in Clean(items, songs))
        {
            var escaped = JsonValue.CreateStringValue(value).Stringify();
            if (size + escaped.Length + 1 > 3600)
            {
                parts.Add("[" + string.Join(",", row) + "]");
                row.Clear();
                size = 2;
            }
            row.Add(escaped);
            size += escaped.Length + 1;
        }
        parts.Add("[" + string.Join(",", row) + "]");
        return parts.ToArray();
    }

    internal static string[] ReadLegacyIds(string file, string settings, bool advanced)
    {
        string[] Lines() => (file ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).ToArray();
        string[] Local() => JsonArray.TryParse(settings ?? "[]", out var array) && array.All(v => v.ValueType == JsonValueType.String)
            ? array.Select(v => v.GetString()).ToArray() : Array.Empty<string>();
        var ids = advanced ? Lines() : Local();
        if (ids.Length == 0) ids = advanced ? Local() : Lines();
        if (ids.Length > PlaybackQueueSnapshot.Maximum || ids.Any(x => !MusicAtlasId.IsValid(x))) return Array.Empty<string>();
        return ids;
    }

    // Each page is attempted once. A network exception used to leave the cursor on the same page
    // forever. Resolve by ID and retain placeholders in original order, including repeated slots.
    internal static async Task<Dictionary<string, MusicAtlasTrack>> ResolveAsync(IEnumerable<string> source,
        Func<List<string>, CancellationToken, Task<List<MusicAtlasTrack>>> request, CancellationToken token)
    {
        var ids = source.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length > PlaybackQueueSnapshot.Maximum || ids.Any(id => !MusicAtlasId.IsValid(id)))
            throw new InvalidOperationException("旧版记录包含无效歌曲。");
        var songs = new Dictionary<string, MusicAtlasTrack>(StringComparer.Ordinal);
        var failures = 0;
        for (var offset = 0; offset < ids.Length; offset += 500)
        {
            token.ThrowIfCancellationRequested();
            var page = ids.Skip(offset).Take(500).ToList();
            var before = songs.Count;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var allowed = new HashSet<string>(page, StringComparer.Ordinal);
                var rows = await request(page, timeout.Token);
                token.ThrowIfCancellationRequested();
                foreach (var song in rows ?? new List<MusicAtlasTrack>())
                    if (song?.Valid == true && allowed.Remove(song.Id)) songs[song.Id] = song;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { /* A later page may still be available. */ }
            failures = before == songs.Count ? failures + 1 : 0;
            if (failures >= 3) break;
        }
        token.ThrowIfCancellationRequested();
        return songs;
    }
}
