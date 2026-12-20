#region

using HyPlayer.HyPlayControl;
using HyPlayer.Pages;
using System.Collections.Generic;
using System.Linq;
using HyPlayer.NeteaseApi.ApiContracts;
using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.NeteaseApi.ApiContracts.User;
using HyPlayer.NeteaseApi.Models.ResponseModels;

#endregion

namespace HyPlayer.Classes;

internal class Api
{
    internal static PlaylistDirectory.Role RoleOf(string owner, PlaylistDto row) =>
        PlaylistDirectory.Classify(owner, row.Creator?.UserId, row.UserId, row.Subscribed, row.SpecialType);

    internal static async Task<List<PlaylistDto>> GetPlaylistsAsync(string uid, CancellationToken token)
    {
        if (!MusicAtlasId.IsValid(uid)) throw new ArgumentException("缺少用户编号。");
        var session = Common.AccountVersion;
        var api = Common.NeteaseAPI;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        return await PlaylistDirectory.LoadAsync<PlaylistDto>(async (offset, count, ct) =>
        {
            if (session != Common.AccountVersion) throw new OperationCanceledException();
            var result = await api.RequestAsync(NeteaseApis.UserPlaylistApi,
                new UserPlaylistRequest { Uid = uid, Limit = count, Offset = offset }, ct);
            if (session != Common.AccountVersion) throw new OperationCanceledException();
            return result.IsError ? null : result.Value?.Playlists;
        }, row => row.Id, limit.Token);
    }

    internal static async Task<bool> LikeSong(string songId, bool like, string owner)
    {
        if (owner != Common.PlaybackOwner || !MusicAtlasId.IsValid(owner) || !MusicAtlasId.IsValid(songId)) return false;
        var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.LikeApi,
            new LikeRequest { TrackId = songId, Like = like, UserId = owner });
        return response.IsSuccess && response.Value?.Code == 200;
    }

    private static long _recommendationAttempt;
    public static async Task EnterIntelligencePlay(CancellationToken cancellationToken = default)
    {
        var session = Common.AccountVersion;
        var owner = Common.PlaybackOwner;
        var queue = HyPlayList.RestoreVersion;
        var intent = HyPlayList.PlaybackIntent;
        var attempt = Interlocked.Increment(ref _recommendationAttempt);
        bool Current() => !cancellationToken.IsCancellationRequested && session == Common.AccountVersion &&
            owner == Common.PlaybackOwner && queue == HyPlayList.RestoreVersion && intent == HyPlayList.PlaybackIntent &&
            attempt == Interlocked.Read(ref _recommendationAttempt);
        if (!Current()) return;
        if (owner == "guest")
        {
            Common.AddToTeachingTipLists("请先登录再开启心动模式。");
            return;
        }
        try
        {
            if (!Common.LikedSongs.Ready) await BasePage.LoadMyLikelist();
            if (!Current()) return;
            if (Common.LikedPlaylistId == null && Common.PageBase != null) await Common.PageBase.LoadSongList();
            if (!Current()) return;
            var songs = Common.LikedSongs.Snapshot();
            var playlist = Common.LikedPlaylistId;
            if (!Common.LikedSongs.Ready || !MusicAtlasId.IsValid(playlist))
            {
                Common.AddToTeachingTipLists("喜欢列表尚未就绪，请稍后重试。");
                return;
            }
            if (songs.Length == 0)
            {
                Common.AddToTeachingTipLists("请先收藏一首歌，再开启心动模式。");
                return;
            }
            var seed = songs[new Random().Next(songs.Length)];
            var playing = HyPlayList.NowPlayingItem?.PlayItem?.Id;
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaymodeIntelligenceListApi,
                new PlaymodeIntelligenceListRequest
                {
                    PlaylistId = playlist,
                    SongId = seed,
                    StartMusicId = MusicAtlasId.IsValid(playing) ? playing : seed,
                    Count = songs.Length
                }, cancellationToken);
            if (!Current()) return;
            if (!response.IsSuccess)
            {
                Common.AddToTeachingTipLists("心动模式加载失败，已保留原播放队列。");
                return;
            }
            var next = new List<NCSong>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in response.Value?.Data ?? [])
            {
                if (item?.SongInfo == null || item.SongInfo.Privilege?.St is < 0) continue;
                try
                {
                    var song = item.SongInfo.MapNcSong();
                    if (!MusicAtlasId.IsValid(song?.sid) || string.IsNullOrWhiteSpace(song.songname) || !seen.Add(song.sid)) continue;
                    song.alias = item.Recommended ? "为你推荐" : "我的喜欢";
                    next.Add(song);
                }
                catch (Exception) { /* Preserve the remaining recommendations. */ }
            }
            if (!Current()) return;
            if (next.Count == 0)
            {
                Common.AddToTeachingTipLists("暂时没有可播的推荐，已保留原播放队列。");
                return;
            }
            HyPlayList.PlayOrderedSelection(next, next[0].sid, "intelligence");
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("心动模式暂时不可用，请稍后重试。");
        }
    }
}