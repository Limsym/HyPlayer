using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Data.Json;
using static HyPlayer.Pages.MusicAtlasTrack;

namespace HyPlayer.Pages;

// Membership has a stable token. New display metadata does not invalidate a user's selection.
internal sealed class MusicAtlasSnapshot
{
    private const string Prefix = "ncm-song-";
    private readonly Dictionary<string, JsonObject> _rows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly string _playlist;
    private readonly string _name;
    private readonly MusicAtlasGenres _genres;
    private readonly string[] _order;
    public readonly string Token = Guid.NewGuid().ToString("N");
    public int TagFailures => _failed.Count;
    public int Count => _order.Length;

    internal MusicAtlasSnapshot(string playlistId, string name, MusicAtlasIndex<MusicAtlasTrack> index, MusicAtlasGenres genres)
    {
        if (!MusicAtlasId.IsValid(playlistId)) throw new InvalidOperationException("无效的歌单。");
        _playlist = playlistId;
        _name = name ?? "歌单";
        _order = index.Ids;
        _genres = genres;
        foreach (var id in _order)
        {
            _rows[Prefix + id] = new JsonObject { ["id"] = S(Prefix + id) };
            ApplyDetails(id, index.Find(id));
            ApplyTags(id, false);
        }
    }

    public bool Matches(MusicAtlasIndex<MusicAtlasTrack> index) => _order.SequenceEqual(index.Ids);
    public string[] PendingTags() => _order.Where(x => !_genres.IsFresh(x)).ToArray();

    public void ApplyDetails(string id, MusicAtlasTrack song)
    {
        var row = _rows[Prefix + id];
        row["title"] = S(song?.Name ?? ("歌曲 " + id));
        row["artist"] = S(song == null ? "详情待补" : string.Join(" / ", song.Artists.Select(a => a.Value)));
        row["album"] = S(song?.Album);
        row["detailPending"] = JsonValue.CreateBooleanValue(song == null);
    }

    public void ApplyTags(string id, bool failed)
    {
        if (failed) _failed.Add(id); else _failed.Remove(id);
        var row = _rows[Prefix + id];
        row["styles"] = _genres.Styles(id);
        row["emotions"] = _genres.Emotions(id);
        row["emotionState"] = S(failed ? "failed" : _genres.HasEmotions(id) ? "known" : "pending");
        row["genreState"] = S(failed ? "failed" : _genres.Has(id) ? "known" : "pending");
    }

    public JsonObject Message(IEnumerable<string> changed = null)
    {
        var tracks = new JsonArray();
        foreach (var id in changed ?? _order) tracks.Add(_rows[Prefix + id]);
        return new JsonObject
        {
            ["type"] = S(changed == null ? "playlist" : "genres"), ["playlistId"] = S(_playlist),
            ["snapshotId"] = S(Token), ["name"] = S(_name), ["tracks"] = tracks
        };
    }

    public string[] Select(JsonObject message, out string startId)
    {
        if (message.GetNamedString("playlistId", "") != _playlist) throw new InvalidOperationException("歌单已切换。");
        var ids = message.GetNamedArray("ids").Select(x => x.GetString()).ToArray();
        var first = message.GetNamedString("startId");
        MusicAtlasSelection.Validate(Token, message.GetNamedString("snapshotId", ""), ids, first, _rows.Keys);
        startId = first.Substring(Prefix.Length);
        return ids.Select(x => x.Substring(Prefix.Length)).ToArray();
    }
}
