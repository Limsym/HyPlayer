#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using HyPlayer.NeteaseApi.ApiContracts.Artist;
using HyPlayer.NeteaseApi.ApiContracts.Song;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class ArtistPage : Page, IDisposable
{
    public static readonly DependencyProperty SongHasMoreProperty = DependencyProperty.Register(
        "SongHasMore", typeof(bool), typeof(ArtistPage), new PropertyMetadata(default(bool)));

    private readonly ObservableCollection<NCSong> allSongs = new();
    private readonly ObservableCollection<NCSong> hotSongs = new();
    private NCArtist artist;
    private int _songOffset;
    private int _albumPage = -1;
    private bool _loadingHot, _loadingSongs, _loadingAlbums;
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;
    private bool disposedValue = false;

    public ArtistPage()
    {
        InitializeComponent();
        _cancellationToken = _cancellationTokenSource.Token;
    }
    public bool SongHasMore
    {
        get => (bool)GetValue(SongHasMoreProperty);
        set => SetValue(SongHasMoreProperty, value);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        try
        {
            var id = e.Parameter is NCArtist source ? source.id : e.Parameter as string;
            if (!MusicAtlasId.IsValid(id)) return;
            var res = await Common.NeteaseAPI.RequestAsync(NeteaseApis.ArtistDetailApi,
                new ArtistDetailRequest { ArtistId = id }, _cancellationToken);
            _cancellationToken.ThrowIfCancellationRequested();
            if (res.IsError)
            {
                if (res.Error.ErrorCode.ToString() == "404")
                {
                    TextBoxArtistName.Text = "未知艺人";
                    TextboxArtistNameTranslated.Visibility = Visibility.Collapsed;
                    TextBlockDesc.Text = "艺人不存在";
                    TextBlockInfo.Text = "无信息";
                    Common.AddToTeachingTipLists("艺人不存在", null);
                    return;
                }
                else
                {
                    Common.AddToTeachingTipLists("获取艺人信息出错", res.Error.Message);
                    return;
                }
            }
            if (res.Value?.Artist?.Id != id) throw new InvalidOperationException("无法确认歌手资料。");
            artist = res.Value.Artist.MapToNcArtist();
            if (!Common.Setting.noImage && Uri.TryCreate(res.Value.Artist.PicUrl + "?param=" +
                StaticSource.PICSIZE_ARTIST_DETAIL_COVER, UriKind.Absolute, out var cover) &&
                (cover.Scheme == "https" || cover.Scheme == "http"))
                ImageRect.ImageSource = ImageRect1.ImageSource = new BitmapImage(cover);
            else ImageRect.ImageSource = ImageRect1.ImageSource = null;
            TextBoxArtistName.Text = res.Value?.Artist?.Name ?? "未知歌手";
            if (res.Value?.Artist?.TransNames != null)
                TextboxArtistNameTranslated.Text =
                    "译名: " + string.Join(",", res.Value.Artist.TransNames);
            else
                TextboxArtistNameTranslated.Visibility = Visibility.Collapsed;
            TextBlockDesc.Text = res.Value.Artist.BriefDesc;
            TextBlockInfo.Text = "歌曲数: " + res.Value.Artist.MusicSize + " | 专辑数: " +
                                 res.Value.Artist.AlbumSize + " | 视频数: " +
                                 res.Value.Artist.MvSize;
            HotSongContainer.ListSource = "sh" + artist.id;
            AllSongContainer.ListSource = "content";
            await Task.WhenAll(LoadHotSongs(), LoadSongs(), LoadAlbum(0));
        }
        catch (Exception)
        {
            if (!disposedValue && !_cancellationToken.IsCancellationRequested)
                Common.AddToTeachingTipLists("暂时无法取得歌手资料，请稍后重试。");
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Dispose();
    }

    private async Task LoadHotSongs()
    {
        if (disposedValue || _loadingHot || artist == null) return;
        _loadingHot = true;
        RetryHotSongs.Visibility = Visibility.Collapsed;
        try
        {
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.ArtistTopSongApi,
                new ArtistTopSongRequest { ArtistId = artist.id }, _cancellationToken);
            _cancellationToken.ThrowIfCancellationRequested();
            if (response.IsError || response.Value?.Songs == null) throw new InvalidOperationException();
            var ids = PlaybackCatalog.Directory(response.Value.Songs.Select(song => song?.Id));
            if (ids.Count == 0) return;
            var detail = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SongDetailApi,
                new SongDetailRequest { IdList = ids }, _cancellationToken);
            _cancellationToken.ThrowIfCancellationRequested();
            if (detail.IsError || detail.Value?.Songs == null) throw new InvalidOperationException();
            var tracks = HyPlayList.AlignPlaylistPage(ids, detail.Value, 0);
            hotSongs.Clear();
            foreach (var song in tracks) hotSongs.Add(song);
        }
        catch (Exception)
        {
            if (!disposedValue && !_cancellationToken.IsCancellationRequested)
                RetryHotSongs.Visibility = Visibility.Visible;
        }
        finally { _loadingHot = false; }
    }

    private async Task LoadSongs()
    {
        if (disposedValue || _loadingSongs || artist == null) return;
        _loadingSongs = true;
        MoreSongs.IsEnabled = false;
        MoreSongs.Content = "加载中";
        try
        {
            var page = await Common.NeteaseAPI.RequestAsync(NeteaseApis.ArtistSongsApi,
                new ArtistSongsRequest { ArtistId = artist.id, Limit = 50, Offset = _songOffset }, _cancellationToken);
            _cancellationToken.ThrowIfCancellationRequested();
            if (page.IsError || page.Value?.Songs == null) throw new InvalidOperationException();
            var raw = page.Value.Songs;
            var ids = PlaybackCatalog.Directory(raw.Select(row => row?.Id)).Except(allSongs.Select(row => row.sid)).ToList();
            if (ids.Count == 0 && page.Value.HasMore) throw new InvalidOperationException();
            if (ids.Count > 0)
            {
                var detail = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SongDetailApi,
                    new SongDetailRequest { IdList = ids }, _cancellationToken);
                _cancellationToken.ThrowIfCancellationRequested();
                if (detail.IsError || detail.Value?.Songs == null) throw new InvalidOperationException();
                var tracks = HyPlayList.AlignPlaylistPage(ids, detail.Value, allSongs.Count);
                foreach (var song in tracks) allSongs.Add(song);
            }
            _songOffset += raw.Length;
            SongHasMore = page.Value.HasMore;
            MoreSongs.Content = "加载更多";
        }
        catch (Exception)
        {
            if (disposedValue || _cancellationToken.IsCancellationRequested) return;
            SongHasMore = true;
            MoreSongs.Content = "重试本页";
        }
        finally
        {
            _loadingSongs = false;
            if (!disposedValue) MoreSongs.IsEnabled = true;
        }
    }

    private async Task LoadAlbum(int page)
    {
        if (disposedValue || _loadingAlbums || page < 0 || artist == null) return;
        _loadingAlbums = true;
        PrevPage.IsEnabled = NextPage.IsEnabled = false;
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.ArtistAlbumsApi,
                new ArtistAlbumsRequest { ArtistId = artist.id, Limit = 50, Start = page * 50 }, _cancellationToken);
            _cancellationToken.ThrowIfCancellationRequested();
            if (response.IsError || response.Value?.Albums == null) throw new InvalidOperationException();
            var items = response.Value.Albums.Where(album => MusicAtlasId.IsValid(album?.Id))
                .Select((album, index) => new SimpleListItem
                {
                    Title = album.Name,
                    LineOne = string.Join("/", album.Artists?.Where(t => t != null).Select(t => t.Name) ?? Array.Empty<string>()),
                    LineTwo = string.Join(" / ", album.Alias ?? []),
                    LineThree = album.Paid ? "付费专辑" : "",
                    ResourceId = "al" + album.Id,
                    CoverLink = album.PictureUrl,
                    Order = page * 50 + index,
                    CanPlay = true
                }).ToList();
            if ((page > 0 || response.Value.HasMore) && items.Count == 0) throw new InvalidOperationException();
            AlbumContainer.ListItems = new ObservableCollection<SimpleListItem>(items);
            _albumPage = page;
            NextPage.Content = "下一页";
            NextPage.Visibility = response.Value.HasMore ? Visibility.Visible : Visibility.Collapsed;
            PrevPage.Visibility = page > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception)
        {
            if (disposedValue || _cancellationToken.IsCancellationRequested) return;
            if (_albumPage < 0)
            {
                NextPage.Visibility = Visibility.Visible;
                NextPage.Content = "重试加载专辑";
            }
            Common.AddToTeachingTipLists("专辑页面未能加载，请重试。");
        }
        finally
        {
            _loadingAlbums = false;
            if (!disposedValue) PrevPage.IsEnabled = NextPage.IsEnabled = true;
        }
    }

    private async void RetryHotSongs_Click(object sender, RoutedEventArgs e) => await LoadHotSongs();
    private async void MoreSongs_Click(object sender, RoutedEventArgs e) => await LoadSongs();
    private async void NextPage_Click(object sender, RoutedEventArgs e) => await LoadAlbum(_albumPage + 1);
    private async void PrevPage_Click(object sender, RoutedEventArgs e) => await LoadAlbum(_albumPage - 1);

    private void PivotView_HeaderScrollProgressChanged(object sender, EventArgs e)
    {
        if (disposedValue) return;
        var progress = Math.Min(1, Math.Max(0, PivotView.HeaderScrollProgress));
        GridPersonalInformation.Opacity = Math.Max(0, 1 - progress * 1.4);
        RectangleImageBack.Opacity = RectangleImageBackAcrylic.Opacity = Math.Max(0, 1 - progress * 1.1);
        TextBlockDesc.Opacity = 1 - progress * 0.8;

        UserScale.ScaleX = 1 - PivotView.HeaderScrollProgress * 0.8;
        UserScale.ScaleY = 1 - PivotView.HeaderScrollProgress * 0.8;
        UserInfoScale.ScaleX = 1 - PivotView.HeaderScrollProgress * 0.6;
        UserInfoScale.ScaleY = 1 - PivotView.HeaderScrollProgress * 0.6;
        DescScale.ScaleX = 1 - PivotView.HeaderScrollProgress * 0.4;
        DescScale.ScaleY = 1 - PivotView.HeaderScrollProgress * 0.4;
    }

    public void Dispose()
    {
        if (disposedValue) return;
        disposedValue = true;
        _cancellationTokenSource.Cancel();
        AllSongContainer.Dispose();
        HotSongContainer.Dispose();
        allSongs.Clear();
        hotSongs.Clear();
        AlbumContainer.ListItems?.Clear();
        _cancellationTokenSource.Dispose();
    }
}