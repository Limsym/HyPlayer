#region

using HyPlayer.Classes;
using HyPlayer.Controls;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using HyPlayer.NeteaseApi.ApiContracts.Album;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class AlbumPage : Page, IDisposable
{
    private bool _updatingSubscription;
    private int _subscriptionVersion;
    private NCAlbum Album;
    private string albumid;
    private readonly CollectionViewSource AlbumSongsViewSource = new() { IsSourceGrouped = true };
    private List<NCArtist> artists = new();
    private CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
    private CancellationToken _cancellationToken;
    private Task _albumDynamicLoaderTask;
    private Task _albumInfoLoaderTask;
    private bool disposedValue = false;

    public AlbumPage()
    {
        InitializeComponent();
        _cancellationToken = _cancellationTokenSource.Token;
    }
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        switch (e.Parameter)
        {
            case NCAlbum album:
                Album = album;
                albumid = Album.id;
                break;
            case string:
                albumid = e.Parameter.ToString();
                break;
        }
        if (!MusicAtlasId.IsValid(albumid)) return;
        _albumInfoLoaderTask = LoadAlbumInfo();
        _albumDynamicLoaderTask = LoadAlbumDynamic();
    }

    protected override async void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _cancellationTokenSource.Cancel();
        if (_albumInfoLoaderTask != null && !_albumInfoLoaderTask.IsCompleted)
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _albumInfoLoaderTask;
            }
            catch
            {
            }
        }
        if (_albumDynamicLoaderTask != null && !_albumDynamicLoaderTask.IsCompleted)
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _albumDynamicLoaderTask;
            }
            catch
            {
            }
        }
        Dispose();
    }

    private async Task LoadAlbumDynamic()
    {
        var owner = Common.AccountVersion;
        var version = _subscriptionVersion;
        try
        {
            var json = await Common.NeteaseAPI.RequestAsync(NeteaseApis.AlbumDetailDynamicApi,
                new AlbumDetailDynamicRequest { Id = albumid }, _cancellationToken);
            if (disposedValue || _cancellationToken.IsCancellationRequested || owner != Common.AccountVersion ||
                version != _subscriptionVersion) return;
            if (!json.IsError && json.Value != null) BtnSub.IsChecked = json.Value.IsSub;
        }
        catch (Exception) { /* Album songs remain usable when the subscription status is unavailable. */ }
    }

    private async Task LoadAlbumInfo()
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(AlbumPage));
        _cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var json = await Common.NeteaseAPI.RequestAsync(NeteaseApis.AlbumApi,
                new AlbumRequest { Id = albumid }, _cancellationToken);
            _cancellationToken.ThrowIfCancellationRequested();
            if (json.IsError)
            {
                Common.AddToTeachingTipLists("获取专辑信息失败", json.Error.Message);
                return;
            }
            if (json.Value?.Album == null || json.Value.Songs == null) throw new InvalidOperationException("专辑资料未返回。");
            Album = json.Value.Album.MapToNcAlbum();
            if (!Common.Setting.noImage && Uri.TryCreate(Album.cover + "?param=" +
                StaticSource.PICSIZE_PLAYLIST_ITEM_COVER, UriKind.Absolute, out var cover) &&
                (cover.Scheme == "https" || cover.Scheme == "http"))
                ImageRect.ImageSource = new BitmapImage(cover);
            else ImageRect.ImageSource = null;
            TextBoxAlbumName.Text = Album.name ?? "";
            artists = json.Value.Album.Artists?.Where(t => t != null).Select(t => t.MapToNcArtist()).ToList() ?? [];
            TextBoxAuthor.Content = string.Join(" / ", artists.Select(t => t.name));
            var converter = new DateConverter();
            TextBlockPublishTime.Text = converter.Convert(json.Value.Album.PublishTime, null, null, null)?.ToString() ?? "";
            TextBlockDesc.Text = string.Join("\r\n", new[] { string.Join(" / ", json.Value.Album.Alias ?? []),
                json.Value.Album.Description }.Where(text => !string.IsNullOrWhiteSpace(text)));
            var idx = 0;
            SongContainer.ListSource = "al" + Album.id;

            AlbumSongsViewSource.Source = json.Value.Songs.Where(s => MusicAtlasId.IsValid(s?.Id)).Select(song =>
            {
                return new NCAlbumSong
                {
                    Album = song.Album?.MapToNcAlbum() ?? Album,
                    alias = song.Alias is not null ? string.Join(",", song.Alias) : null,
                    Artist = song.Artists?.Where(artist => artist != null).Select(artist => artist.MapToNcArtist())
                         .ToList() ??
                     [],
                    DiscName = song.CdName,
                    CDName = song.CdName,
                    IsCloud = song.Sid is not "0",
                    IsVip = song.Fee is 1,
                    LengthInMilliseconds = song.Duration,
                    mvid = song.MvId,
                    sid = song.Id,
                    Order = idx++,
                    songname = song.Name,
                    TrackId = song.TrackNumber,
                    transname = song.Translations is not null ? string.Join(",", song.Translations) : null,
                    IsAvailable = true,
                    Type = HyPlayItemType.Netease,
                };
            }).GroupBy(t => t.DiscName).OrderBy(t => t.Key)
                .Select(t => new DiscSongs(t) { Key = t.Key }).ToList();
            SongContainer.RefreshSelection();
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!disposedValue) Common.AddToTeachingTipLists("未能完整加载专辑，请稍后重试。");
        }
    }

    private List<NCSong> AlbumRows() => AlbumSongsViewSource.Source is IEnumerable<DiscSongs> discs
        ? discs.SelectMany(d => d).Cast<NCSong>().Where(song => song.IsAvailable).ToList() : new List<NCSong>();

    private async void ButtonPlayAll_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue || !MusicAtlasId.IsValid(albumid)) return;
        var rows = AlbumRows();
        if (rows.Count != 0) HyPlayList.PlayVisible(rows, null, albumid);
        else await HyPlayList.PlaySourceAsync("al" + albumid, cancellation: _cancellationToken);
    }

    private void ButtonDownloadAll_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue) return;
        var rows = AlbumRows();
        if (rows.Count > 0) DownloadManager.AddDownload(rows);
        else Common.AddToTeachingTipLists("请等专辑加载完成后重试。");
    }

    private void ButtonComment_OnClick(object sender, RoutedEventArgs e)
    {
        if (!disposedValue && MusicAtlasId.IsValid(albumid)) Common.NavigatePage(typeof(Comments), "al" + albumid);
    }

    private async void TextBoxAuthor_OnTapped(object sender, RoutedEventArgs routedEventArgs)
    {
        if (disposedValue || artists == null || artists.Count == 0) return;
        if (artists.Count > 1)
            await new ArtistSelectDialog(artists).ShowAsync();
        else
            Common.NavigatePage(typeof(ArtistPage), artists[0].id);
    }

    private async void BtnSub_Click(object sender, RoutedEventArgs e)
    {
        if (disposedValue || _updatingSubscription || !MusicAtlasId.IsValid(albumid)) return;
        var owner = Common.AccountVersion;
        var next = BtnSub.IsChecked == true;
        _updatingSubscription = true;
        ++_subscriptionVersion;
        BtnSub.IsEnabled = false;
        var succeeded = false;
        try
        {
            var result = await Common.NeteaseAPI.RequestAsync(NeteaseApis.AlbumSubscribeApi,
                new AlbumSubscribeRequest { Id = albumid, IsSubscribe = next }, _cancellationToken);
            succeeded = !result.IsError && result.Value?.Code == 200;
        }
        catch (Exception) { }
        finally
        {
            _updatingSubscription = false;
            if (!disposedValue && !_cancellationToken.IsCancellationRequested)
            {
                BtnSub.IsEnabled = true;
                if (owner != Common.AccountVersion)
                {
                    BtnSub.IsChecked = false;
                    _albumDynamicLoaderTask = LoadAlbumDynamic();
                }
                else if (!succeeded)
                {
                    BtnSub.IsChecked = !next;
                    Common.AddToTeachingTipLists("收藏状态未确认，请稍后重试。");
                }
            }
        }
    }

    private void BtnAddAll_Clicked(object sender, RoutedEventArgs e)
    {
        if (disposedValue) return;
        var rows = AlbumRows();
        if (rows.Count > 0) HyPlayList.AppendNcSongRange(rows);
        else Common.AddToTeachingTipLists("请等专辑加载完成后重试。");
    }

    private void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            if (disposing)
            {
                _cancellationTokenSource.Cancel();
                AlbumSongsViewSource.Source = null;
                SongContainer.Dispose();
                albumid = null;
                Album = null;
                artists = null;
                ImageRect.ImageSource = null;
                _cancellationTokenSource.Dispose();
            }
            disposedValue = true;
        }
    }

    ~AlbumPage()
    {
        Dispose(disposing: false);
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}

public class DiscSongs : List<NCAlbumSong>
{
    public DiscSongs(IEnumerable<NCAlbumSong> items) : base(items)
    {
    }

    public object Key { get; set; }
}