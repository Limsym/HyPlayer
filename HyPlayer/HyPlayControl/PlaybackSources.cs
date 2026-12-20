using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Album;
using HyPlayer.NeteaseApi.ApiContracts.Artist;
using HyPlayer.NeteaseApi.ApiContracts.DjChannel;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.NeteaseApi.Models.ResponseModels;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

// Build a separate list before mutating the live player. A failed request or a later user
// selection must not strand playback at the start of a partly populated queue.
public static partial class HyPlayList
{
    private static readonly PlaybackRequests Sources = new();

    internal static List<NCSong> AlignPlaylistPage(IReadOnlyList<string> ids, SongDetailResponse response, int offset)
    {
        var details = new List<NCSong>();
        foreach (var raw in response?.Songs ?? [])
        {
            try
            {
                var song = raw?.MapToNcSong();
                if (song != null && !string.IsNullOrWhiteSpace(song.songname)) details.Add(song);
            }
            catch (Exception) { /* The directory slot survives missing or malformed album data. */ }
        }
        var access = (response?.Privileges ?? []).Where(p => p != null)
            .Select(p => new KeyValuePair<string, int>(p.Id, p.St));
        return PlaybackCatalog.Align(ids, details, x => x.sid, access, id => MusicAtlasSongs.ToSong(id, null),
            (song, slot, allowed) =>
            {
                song.Order = offset + slot;
                if (allowed.HasValue) song.IsAvailable = allowed.Value;
            });
    }

    private static async Task<List<NCSong>> ReadSourceAsync(string source, bool asc,
        Func<bool> current, CancellationToken token)
    {
        if (string.IsNullOrEmpty(source) || source.Length <= 2 || !MusicAtlasId.IsValid(source.Substring(2))) return null;
        var id = source.Substring(2);
        var api = Common.NeteaseAPI;
        switch (source.Substring(0, 2))
        {
            case "pl":
            {
                var header = await api.RequestAsync(NeteaseApis.PlaylistTracksGetApi, new PlaylistTracksGetRequest { Id = id }, token);
                if (!current() || header.IsError || header.Value?.Playlist?.TrackIds == null) return null;
                var ids = PlaybackCatalog.Directory(header.Value.Playlist.TrackIds.Select(t => t?.Id));
                var all = new List<NCSong>(ids.Count);
                for (var offset = 0; offset < ids.Count; offset += PlaybackCatalog.PageSize)
                {
                    if (!current()) return null;
                    var keys = ids.GetRange(offset, Math.Min(PlaybackCatalog.PageSize, ids.Count - offset));
                    var response = await api.RequestAsync(NeteaseApis.SongDetailApi,
                        new SongDetailRequest { IdList = keys }, token);
                    if (!current() || response.IsError || response.Value?.Songs == null) return null;
                    all.AddRange(AlignPlaylistPage(keys, response.Value, offset));
                }
                return all;
            }
            case "ns":
            {
                var song = await api.RequestAsync(NeteaseApis.SongDetailApi, new SongDetailRequest { Id = id }, token);
                if (song.IsError || song.Value?.Songs == null) return null;
                return AlignPlaylistPage(new[] { id }, song.Value, 0);
            }
            case "al":
            {
                var album = await api.RequestAsync(NeteaseApis.AlbumApi, new AlbumRequest { Id = id }, token);
                return album.IsError ? null : album.Value?.Songs?.Select(x => x?.MapToNcSong()).ToList();
            }
            case "ar":
            case "sh":
            case "sa":
            {
                var top = await api.RequestAsync(NeteaseApis.ArtistTopSongApi, new ArtistTopSongRequest { ArtistId = id }, token);
                return top.IsError ? null : top.Value?.Songs?.Select(x => x?.MapToNcSong()).ToList();
            }
            case "rd":
            {
                var shows = await PlaybackCatalog.RadioAsync<DjRadioProgramDto>(async (offset, ct) =>
                {
                    if (!current()) throw new OperationCanceledException();
                    var response = await api.RequestAsync(NeteaseApis.DjChannelProgramsApi, new DjChannelProgramsRequest
                    {
                        RadioId = id, Offset = offset, Limit = PlaybackCatalog.RadioPageSize, Asc = asc
                    }, ct);
                    if (response.IsError || response.Value?.Data == null) return null;
                    var data = response.Value.Data;
                    return new PlaybackCatalog.Page<DjRadioProgramDto> { Items = data.Programs, More = data.More };
                }, x => x.MainSong?.Id, token);
                return shows.Select(x => (NCSong)x.MapToNCFmItem()).ToList();
            }
            default: return null;
        }
    }

    internal static async Task<List<NCSong>> ReadCatalogAsync(string source, bool asc, CancellationToken cancellation)
    {
        var owner = Common.AccountVersion;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        bool Current() => owner == Common.AccountVersion && !timeout.IsCancellationRequested;
        var result = await ReadSourceAsync(source, asc, Current, timeout.Token);
        return Current() ? PlayableRows(result) : null;
    }

    private static List<NCSong> PlayableRows(IEnumerable<NCSong> source)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return source?.Where(x => x != null && x.IsAvailable && MusicAtlasId.IsValid(x.sid) && seen.Add(x.sid)).ToList();
    }

    internal static bool PlayVisible(IEnumerable<NCSong> source, string selected, string origin)
    {
        var rows = PlayableRows(source);
        if (rows == null || rows.Count == 0 || selected != null && rows.All(s => s.sid != selected))
        {
            Common.AddToTeachingTipLists("没有可播放的歌曲，已保留原播放队列。");
            return false;
        }
        try
        {
            PlayOrderedSelection(rows, selected ?? rows[0].sid, origin);
            return true;
        }
        catch (Exception)
        {
            Common.AddToTeachingTipLists("未能播放这份列表，请刷新后重试。");
            return false;
        }
    }

    private static async Task<bool> ApplySourceAsync(string source, bool replace, string selected, bool asc, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return false;
        var owner = Common.AccountVersion;
        var queue = RestoreVersion;
        var intent = PlaybackIntent;
        var load = Sources.Begin();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, load.Token);
        linked.CancelAfter(TimeSpan.FromMinutes(2));
        bool Current() => !load.Token.IsCancellationRequested && !cancellation.IsCancellationRequested &&
            owner == Common.AccountVersion && queue == RestoreVersion && intent == PlaybackIntent;
        try
        {
            var received = await ReadSourceAsync(source, asc, Current, linked.Token);
            if (!Current()) return false;
            linked.Token.ThrowIfCancellationRequested();
            var rows = PlayableRows(received);
            if (rows == null || rows.Count == 0)
            {
                Common.AddToTeachingTipLists(received == null ? "加载失败，已保留原播放队列。" : "没有可播放的歌曲。");
                return false;
            }
            if (replace)
            {
                if (selected != null && !rows.Any(x => x.sid == selected))
                {
                    Common.AddToTeachingTipLists("当前列表里没有所选曲目，已保留原播放队列。");
                    return false;
                }
                PlayOrderedSelection(rows, selected ?? rows[0].sid, source.Substring(2));
            }
            else
            {
                var empty = List.Count == 0;
                var added = AppendNcSongRange(rows);
                if (empty && added.Count > 0) PreviewSlot(0);
            }
            return true;
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("没有取得完整列表，请稍后重试。");
            return false;
        }
        finally { Sources.Finish(load); }
    }

    internal static Task<bool> PlaySourceAsync(string source, string selected = null, bool asc = false,
        CancellationToken cancellation = default) => ApplySourceAsync(source, true, selected, asc, cancellation);

    public static Task<bool> AppendNcSource(string sourceId) =>
        ApplySourceAsync(sourceId, false, null, false, CancellationToken.None);

    public static Task<bool> AppendRadioList(string radioId, bool asc = false, CancellationToken cancellation = default) =>
        ApplySourceAsync("rd" + radioId, false, null, asc, cancellation);

    public static Task<bool> AppendPlayList(string playlistId, CancellationToken cancellation = default) =>
        ApplySourceAsync("pl" + playlistId, false, null, false, cancellation);
}
