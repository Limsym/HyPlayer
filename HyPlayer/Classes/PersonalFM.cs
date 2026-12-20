using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.PersonalFM;
using HyPlayer.Pages;

namespace HyPlayer.Classes;

internal static class PersonalFM
{
    private static int _trashing;

    public static void InitPersonalFM() => _ = HyPlayList.RequestFeedAsync(true);
    public static void ExitFm() => HyPlayList.ExitFeed();

    internal static async Task<List<HyPlayItem>> FetchAsync(bool first, bool dj, CancellationToken token)
    {
        var rows = new List<HyPlayItem>();
        void Add(NCSong song)
        {
            if (song?.IsAvailable == true && MusicAtlasId.IsValid(song.sid))
            {
                var row = HyPlayList.LoadNcSong(song);
                if (row?.PlayItem != null) rows.Add(row);
            }
        }
        if (!dj)
        {
            var result = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PersonalFmApi, token);
            token.ThrowIfCancellationRequested();
            if (result.IsError || result.Value?.Items == null) return rows;
            foreach (var item in result.Value.Items) Add(item?.MapToNcSong());
            return rows;
        }

        var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.AiDjContentRcmdInfoApi,
            new AiDjContentRcmdInfoRequest { IsNewToAidj = first }, token);
        token.ThrowIfCancellationRequested();
        if (response.IsError || response.Value?.Data?.AiDjResources == null) return rows;
        foreach (var resource in response.Value.Data.AiDjResources)
        {
            if (resource is AiDjContentRcmdInfoResponse.AiDjContentRcmdInfoData.AiDjContentRcmdAudioResource audioValue)
            {
                foreach (var audioItem in audioValue.Value?.Audio ?? [])
                {
                    if (string.IsNullOrWhiteSpace(audioItem?.Url)) continue;
                    var playItem = new HyPlayItem()
                    {
                        ItemType = HyPlayItemType.Netease,
                        PlayItem = new PlayItem
                        {
                            Album = new NCAlbum
                            {
                                AlbumType = HyPlayItemType.Netease,
                                alias = "私人 DJ",
                                cover =
                                    "https://p1.music.126.net/kMuXXbwHbduHpLYDmHXrlA==/109951168152833223.jpg",
                                description = "私人 DJ",
                                id = "126368130",
                                name = "私人 DJ 推荐语"
                            },
                            Artist =
                            [
                                new NCArtist()
                                {
                                    alias = "私人 DJ",
                                    avatar =
                                        "https://p1.music.126.net/kMuXXbwHbduHpLYDmHXrlA==/109951168152833223.jpg",
                                    id = "1",
                                    name = "私人 DJ",
                                    transname = null,
                                    Type = HyPlayItemType.Netease
                                }
                            ],
                            Bitrate = 0,
                            CDName = null,
                            Id = "-1",
                            IsLocalFile = false,
                            LengthInMilliseconds = audioItem.Duration,
                            Name = "私人 DJ 推荐语",
                            InfoTag = "私人 DJ",
                            Type = HyPlayItemType.Netease,
                            Url = audioItem.Url
                        }
                    };
                    rows.Add(playItem);
                }
            }
            else if (resource is AiDjContentRcmdInfoResponse.AiDjContentRcmdInfoData.AiDjContentRcmdAudioSong songValue)
                Add(songValue.Value?.SongName?.MapToNcSong());
        }
        return rows;
    }

    public static async Task DislikeAsync()
    {
        var item = HyPlayList.NowPlayingItem;
        var id = item?.PlayItem?.Id;
        if (!Common.IsInFm || !MusicAtlasId.IsValid(id) || Interlocked.Exchange(ref _trashing, 1) != 0) return;
        var account = Common.AccountVersion;
        var intent = HyPlayList.PlaybackIntent;
        bool Current() => Common.IsInFm && account == Common.AccountVersion && intent == HyPlayList.PlaybackIntent &&
                          ReferenceEquals(item, HyPlayList.NowPlayingItem);
        try
        {
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PersonalFmTrashApi,
                new FmTrashRequest { Id = id });
            if (!Current()) return;
            if (response.IsSuccess && response.Value?.Code == 200) HyPlayList.SongMoveNext();
            else Common.AddToTeachingTipLists("未能提交反馈，请稍后重试。");
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("反馈结果未确认，请稍后重试。");
        }
        finally { Interlocked.Exchange(ref _trashing, 0); }
    }
}