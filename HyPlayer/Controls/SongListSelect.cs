#region

using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.HyPlayControl;
using HyPlayer.Pages;
using System;
using System.Linq;
using Windows.UI.Xaml.Controls;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;

#endregion

namespace HyPlayer.Controls;

public sealed partial class SongListSelect : ContentDialog
{
    private readonly string sid;
    private readonly string[] _targets;
    private readonly long _session;
    private bool _busy;
    private bool _closed;

    public SongListSelect(string songid)
    {
        InitializeComponent();
        sid = songid;
        _session = Common.AccountVersion;
        var rows = Common.MySongLists.Where(row => MusicAtlasId.IsValid(row?.plid)).ToArray();
        _targets = rows.Select(row => row.plid).ToArray();
        foreach (var row in rows) ListViewSongList.Items.Add(row.name ?? "未命名歌单");
        if (rows.Length == 0) Title = "暂无可添加的歌单";
        Closed += (_, _) => _closed = true;
    }

    private async void ListViewSongList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_closed || _busy || _targets == null || !MusicAtlasId.IsValid(sid)) return;
        var index = ListViewSongList.SelectedIndex;
        if (index < 0 || index >= _targets.Length) return;
        var target = _targets[index];
        if (_session != Common.AccountVersion || !Common.MySongLists.Any(row => row.plid == target))
        {
            Hide();
            Common.AddToTeachingTipLists("歌单列表已经变化，请重新选择。");
            return;
        }
        _busy = true;
        ListViewSongList.IsEnabled = false;
        try
        {
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaylistTracksEditApi,
                new PlaylistTracksEditRequest { IsAdd = true, PlaylistId = target, Id = sid });
            if (_session != Common.AccountVersion) return;
            if (response.IsSuccess && response.Value?.Code == 200)
            {
                if (target == Common.LikedPlaylistId)
                {
                    Common.LikedSongs.ObserveChange(_session, new[] { sid }, true);
                    HyPlayList.RefreshLike();
                }
                if (!_closed) Hide();
                return;
            }
            if (!_closed) Title = "添加未成功，请重试或选择其他歌单";
        }
        catch (Exception)
        {
            if (!_closed && _session == Common.AccountVersion) Title = "添加结果未确认，请稍后检查歌单";
        }
        finally
        {
            if (!_closed)
            {
                ListViewSongList.SelectedIndex = -1;
                ListViewSongList.IsEnabled = true;
                if (_session != Common.AccountVersion) Hide();
            }
            _busy = false;
        }
    }
}