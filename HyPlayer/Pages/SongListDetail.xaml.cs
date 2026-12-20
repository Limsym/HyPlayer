#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.NeteaseApi.ApiContracts.Song;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class SongListDetail : Page, IDisposable
{
    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
        "IsLoading", typeof(bool), typeof(SongListDetail), new PropertyMetadata(true));

    private int page;
    private bool _readingPage;
    private bool _directoryReady;
    private bool _pageFailed;
    private bool _subscribing;
    private bool _shareRequested;
    public NCPlayList playList;
    public ObservableCollection<NCSong> Songs;
    private bool disposedValue = false;
    private DataTransferManager _dataTransferManager = DataTransferManager.GetForCurrentView();
    private Task _songListLoaderTask;
    private Task _songListColorLoaderTask;
    private CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
    private CancellationToken _cancellationToken;

    public SongListDetail()
    {
        InitializeComponent();
        Songs = new ObservableCollection<NCSong>();
        _cancellationToken = _cancellationTokenSource.Token;
    }

    private void DataTransferManagerOnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        _dataTransferManager.DataRequested -= DataTransferManagerOnDataRequested;
        if (!_shareRequested || disposedValue || !MusicAtlasId.IsValid(playList?.plid)) return;
        _shareRequested = false;
        var dp = new DataPackage();
        dp.Properties.Title = playList.name;
        dp.SetWebLink(new Uri("https://music.163.com/#/playlist?id=" +
                              playList.plid));
        var request = args.Request;
        request.Data = dp;
    }

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public async Task LoadAlbumImage()
    {
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var source = AlbumImageSource?.UriSource;
            if (source == null) return;
            using var result = await Common.HttpClient.GetAsync(source, _cancellationToken);
            if (!result.IsSuccessStatusCode) return;
            using var stream = await result.Content.ReadAsStreamAsync();
            using var inputStream = stream.AsRandomAccessStream();
            _cancellationToken.ThrowIfCancellationRequested();
            var color = await ColorExtractor.ExtractColorFromStream(inputStream);
            if (!_cancellationToken.IsCancellationRequested && !disposedValue && AlbumColor != null) AlbumColor.Color = color;
        }
        catch (Exception) { /* Failure to extract a decorative color must not block songs. */ }
    }

    public void LoadSongListDetail()
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        if (Common.Setting.noImage || !Uri.TryCreate(playList.cover + "?param=" + StaticSource.PICSIZE_SONGLIST_DETAIL_COVER,
            UriKind.Absolute, out var cover) || (cover.Scheme != "https" && cover.Scheme != "http"))
        {
            AlbumImageSource = null;
        }
        else
        {
            AlbumImageSource.UriSource = cover;
            _songListColorLoaderTask = LoadAlbumImage();
        }

        TextBoxPLName.Text = playList.name;
        DescriptionTextBlock.Text = playList.desc;
        TextBoxAuthor.Content = playList.creater?.name ?? "";
        ButtonLike.Tag = playList.subscribed;
        ButtonLike.Visibility = MusicAtlasButton.Visibility = MusicAtlasId.IsValid(playList.plid)
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateLikeBtnStyle();
        if (playList.updateTime.Year != 0001)
            TextBoxUpdateTime.Text = $"{DateConverter.FriendFormat(playList.updateTime)}更新";
    }
    public void UpdateLikeBtnStyle()
    {
        if ((bool)ButtonLike.Tag == true)
        {
            LikedIcon.Glyph = "\uE10B";
            LikeBtnText.Text = "已收藏";
        }
        else
        {
            LikedIcon.Glyph = "\uE0B4";
            LikeBtnText.Text = "收藏";
        }

    }


    public async Task LoadSongListItem()
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        IsLoading = true;
        if (playList.plid != "-666")
        {
            await LoadPage();
        }
        else
        {
            ButtonIntel.Visibility = Visibility.Collapsed;
            await LoadDailyRcmdItems();
        }

        IsLoading = false;
    }

    private async Task LoadDailyRcmdItems()
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        SongsList.ListSource = "content";
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var json = await Common.NeteaseAPI!.RequestAsync(NeteaseApis.RecommendSongsApi, _cancellationToken);
            if (json.IsError)
            {
                Common.AddToTeachingTipLists("加载日推出错", json.Error.Message);
                return;
            }
            if (json.Value?.Data?.DailySongs?.FirstOrDefault()?.RecommendReason == "birthDaySong")
            {
                // 诶呀,没想到还过生了,吼吼
                DescriptionTextBlock.Text = "生日快乐~ 今天也要开心哦!";
                DescriptionTextBlock.Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 0, 0));
                DescriptionTextBlock.FontSize = 25;
            }

            var idx = 0;
            foreach (var song in json.Value?.Data?.DailySongs ?? [])
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var ncSong = song.MapNcSong();
                ncSong.IsAvailable = true;
                ncSong.Order = idx++;
                Songs.Add(ncSong);
            }
            NextPage.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (ex.GetType() != typeof(TaskCanceledException) && ex.GetType() != typeof(OperationCanceledException))
                Common.AddToTeachingTipLists(ex.Message, (ex.InnerException ?? new Exception()).Message);
        }
    }

    private List<string> _songListIds = [];

    private async Task LoadPlayListItems()
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var json = await Common.NeteaseAPI!.RequestAsync(NeteaseApis.PlaylistTracksGetApi,
                new PlaylistTracksGetRequest()
                {
                    Id = playList.plid
                }, _cancellationToken);

            if (json.IsError)
            {
                Common.AddToTeachingTipLists("加载歌单出错", json.Error?.Message ?? "未知错误");
                return;
            }

            var playlistDetail = json.Value?.Playlist?.TrackIds;
            if (playlistDetail is null)
            {
                Common.AddToTeachingTipLists("加载歌单出错", "未找到歌单信息");
                return;
            }
            var owner = json.Value.Playlist.Creator?.UserId;
            SongsList.IsMySongList = MusicAtlasId.IsValid(owner) && owner == Common.LoginedUser?.id;
            if (SongsList.IsMySongList && json.Value.Playlist.SpecialType == 5)
                ButtonIntel.Visibility = Visibility.Visible;
            _cancellationToken.ThrowIfCancellationRequested();
            _songListIds = PlaybackCatalog.Directory(playlistDetail.Select(x => x?.Id));
            _directoryReady = true;
        }
        catch (Exception ex)
        {
            if (ex.GetType() != typeof(TaskCanceledException) && ex.GetType() != typeof(OperationCanceledException))
                Common.AddToTeachingTipLists(ex.Message, (ex.InnerException ?? new Exception()).Message);
        }
    }

    private async Task LoadPage()
    {
        if (_readingPage || disposedValue || _cancellationToken.IsCancellationRequested) return;
        _readingPage = true;
        NextPage.IsEnabled = false;
        NextPage.Content = "加载中…";
        _pageFailed = false;
        try
        {
            if (!_directoryReady) await LoadPlayListItems();
            _cancellationToken.ThrowIfCancellationRequested();
            if (!_directoryReady) { _pageFailed = true; return; }
            var offset = page * PlaybackCatalog.PageSize;
            var ids = _songListIds.Skip(offset).Take(PlaybackCatalog.PageSize).ToList();
            if (ids.Count == 0) return;
            var result = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SongDetailApi,
                new SongDetailRequest { IdList = ids }, _cancellationToken);
            _cancellationToken.ThrowIfCancellationRequested();
            if (result.IsError || result.Value?.Songs == null)
            {
                _pageFailed = true;
                Common.AddToTeachingTipLists("本页加载失败", "已保留前面的歌曲，可手动重试。");
                return;
            }
            var ordered = HyPlayList.AlignPlaylistPage(ids, result.Value, offset);
            foreach (var song in ordered) Songs.Add(song);
            page++;
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            _pageFailed = true;
            Common.AddToTeachingTipLists("加载歌单失败，请稍后重试。");
        }
        finally
        {
            _readingPage = false;
            if (!disposedValue && !_cancellationToken.IsCancellationRequested)
            {
                NextPage.IsEnabled = true;
                NextPage.Content = _pageFailed ? "重试本页" : "加载更多";
                SongsList.HasMore = _pageFailed || page * PlaybackCatalog.PageSize < _songListIds.Count;
                NextPage.Visibility = SongsList.HasMore ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    protected override async void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        HyPlayList.OnTimerTicked -= GreedlyLoad;
        _dataTransferManager.DataRequested -= DataTransferManagerOnDataRequested;
        _shareRequested = false;
        SongsList.CancelSourceLoad();
        _cancellationTokenSource.Cancel();
        if (_songListLoaderTask != null && !_songListLoaderTask.IsCompleted)
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _songListLoaderTask;
            }
            catch
            {
            }
        }
        if (_songListColorLoaderTask != null && !_songListColorLoaderTask.IsCompleted)
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _songListColorLoaderTask;
            }
            catch
            {
            }
        }
        Dispose();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter != null)
        {
            if (e.Parameter is NCPlayList)
            {
                playList = (NCPlayList)e.Parameter;
            }
            else
            {
                var pid = e.Parameter.ToString();

                try
                {
                    var json = await Common.NeteaseAPI?.RequestAsync(NeteaseApis.PlaylistDetailApi,
                       new PlaylistDetailRequest()
                       {
                           Id = pid
                       }, _cancellationToken);
                    if (json.IsError)
                    {
                        Common.AddToTeachingTipLists("加载歌单出错", json.Error?.Message ?? "未知错误");
                        return;
                    }
                    playList = json.Value?.Playlists?.FirstOrDefault().MapToNCPlayList();
                }
                catch (Exception ex)
                {
                    Common.AddToTeachingTipLists(ex.Message, (ex.InnerException ?? new Exception()).Message);
                }
            }
        }

        if (_cancellationToken.IsCancellationRequested || disposedValue || playList == null) return;
        SongsList.ListSource = "pl" + playList.plid;
        LoadSongListDetail();
        _songListLoaderTask = LoadSongListItem();
        if (Common.Setting.greedlyLoadPlayContainerItems)
            HyPlayList.OnTimerTicked += GreedlyLoad;
    }

    private int _countdown = 3;
    private void GreedlyLoad()
    {
        if (disposedValue || _readingPage || _pageFailed || IsLoading) return;
        if (NextPage.Visibility != Visibility.Visible)
        {
            HyPlayList.OnTimerTicked -= GreedlyLoad;
            return;
        }
        if (--_countdown > 0) return;
        _countdown = 3;
        NextPage_OnClickPage_OnClick(null, null);
    }


    private void MusicAtlas_Click(object sender, RoutedEventArgs e)
    {
        if (playList != null && playList.plid != "-666")
        {
            if (Frame == Common.BaseFrame) Common.NavigatePage(typeof(MusicAtlasPage), playList);
            else Frame.Navigate(typeof(MusicAtlasPage), playList);
        }
    }

    private async void ButtonPlayAll_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue || playList == null) return;
        if (playList.plid == "-666" || _directoryReady && !SongsList.HasMore && !_readingPage)
            HyPlayList.PlayVisible(Songs, null, playList.plid);
        else
            await HyPlayList.PlaySourceAsync("pl" + playList.plid, cancellation: _cancellationToken);
    }

    private void NextPage_OnClickPage_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue || _readingPage || IsLoading) return;
        _songListLoaderTask = LoadPage();
    }

    private void ButtonComment_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        Common.NavigatePage(typeof(Comments), "pl" + playList.plid);
    }

    private void ButtonHeartBeat_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        _ = Api.EnterIntelligencePlay(_cancellationToken);
    }

    private void ButtonDownloadAll_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue || Songs == null) return;
        var loaded = Songs.Where(song => song != null && song.IsAvailable && !song.DetailPending).ToList();
        if (loaded.Count > 0) DownloadManager.AddDownload(loaded);
        else Common.AddToTeachingTipLists("暂无已加载的可下载歌曲。");
    }

    private async void LikeBtnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        if (_subscribing || !MusicAtlasId.IsValid(playList?.plid)) return;
        var account = Common.AccountVersion;
        var list = playList;
        var next = !list.subscribed;
        _subscribing = true;
        ButtonLike.IsEnabled = false;
        try
        {
            var result = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaylistSubscribeApi,
                new PlaylistSubscribeRequest { PlaylistId = list.plid, IsSubscribe = next }, _cancellationToken);
            if (_cancellationToken.IsCancellationRequested || disposedValue || account != Common.AccountVersion ||
                !ReferenceEquals(list, playList)) return;
            if (result.IsError || result.Value?.Code != 200)
            {
                Common.AddToTeachingTipLists("未能更新歌单收藏，请稍后重试。");
                return;
            }
            list.subscribed = next;
            ButtonLike.Tag = next;
            UpdateLikeBtnStyle();
        }
        catch (Exception)
        {
            if (!disposedValue && !_cancellationToken.IsCancellationRequested && account == Common.AccountVersion)
                Common.AddToTeachingTipLists("收藏结果未确认，请稍后刷新。");
        }
        finally
        {
            _subscribing = false;
            if (!disposedValue) ButtonLike.IsEnabled = true;
        }
    }

    private void TextBoxAuthor_Tapped(object sender, RoutedEventArgs routedEventArgs)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        if (playList?.creater?.id is string id) Common.NavigatePage(typeof(Me), id);
    }

    private void BtnShare_Clicked(object sender, RoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        if (!MusicAtlasId.IsValid(playList?.plid)) return;
        _shareRequested = true;
        _dataTransferManager.DataRequested -= DataTransferManagerOnDataRequested;
        _dataTransferManager.DataRequested += DataTransferManagerOnDataRequested;
        try { DataTransferManager.ShowShareUI(); }
        catch (Exception)
        {
            _shareRequested = false;
            _dataTransferManager.DataRequested -= DataTransferManagerOnDataRequested;
            Common.AddToTeachingTipLists("暂时无法打开系统分享面板。");
        }
    }


    private async void BtnAddAll_Clicked(object sender, RoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        if (playList == null) return;
        if (playList.plid == "-666" || _directoryReady && !SongsList.HasMore && !_readingPage)
            HyPlayList.AppendNcSongRange(Songs.ToList());
        else await HyPlayList.AppendPlayList(playList.plid, _cancellationToken);
    }

    public void Dispose()
    {
        if (disposedValue) return;
        disposedValue = true;
        _cancellationTokenSource.Cancel();
        HyPlayList.OnTimerTicked -= GreedlyLoad;
        _dataTransferManager.DataRequested -= DataTransferManagerOnDataRequested;
        SongsList.Dispose();
        Songs.Clear();
        playList = null;
        AlbumImageSource = null;
        _cancellationTokenSource.Dispose();
    }

    private void BtnComment_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(SongListDetail));
        Common.NavigatePage(typeof(Comments), "pl" + playList.plid);
    }
}