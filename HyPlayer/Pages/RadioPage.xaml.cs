#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using HyPlayer.NeteaseApi.ApiContracts.DjChannel;

#endregion

namespace HyPlayer.Pages;

public sealed partial class RadioPage : Page, IDisposable
{
    private bool asc;
    private int _offset;
    private NCRadio Radio;
    private bool disposedValue;
    private bool _reading, _failed, _downloading;
    private int _ticks;
    private CancellationTokenSource _order = new CancellationTokenSource();
    private CancellationToken _cancellationToken;

    public ObservableCollection<NCSong> Songs = new();

    public RadioPage()
    {
        InitializeComponent();
        _cancellationToken = _order.Token;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Dispose();
    }

    private async Task LoadProgram()
    {
        if (_reading || disposedValue || _cancellationToken.IsCancellationRequested || Radio == null) return;
        var token = _cancellationToken;
        _reading = true;
        _failed = false;
        NextPage.IsEnabled = RadioSort.IsEnabled = false;
        NextPage.Content = "加载中";
        try
        {
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.DjChannelProgramsApi,
                new DjChannelProgramsRequest
                {
                    RadioId = Radio.id, Limit = PlaybackCatalog.RadioPageSize, Offset = _offset, Asc = asc
                }, token);
            token.ThrowIfCancellationRequested();
            var data = response.IsError ? null : response.Value?.Data;
            if (data?.Programs == null || data.Programs.Length > PlaybackCatalog.RadioPageSize)
                throw new InvalidOperationException("未能取得节目。");
            var known = new HashSet<string>(Songs.Select(s => s.sid), StringComparer.Ordinal);
            var page = data.Programs.Where(x => MusicAtlasId.IsValid(x?.MainSong?.Id) && known.Add(x.MainSong.Id))
                .Select(x => x.MapToNCFmItem()).ToList();
            if (data.More && (page.Count == 0 || _offset + data.Programs.Length >= PlaybackQueueSnapshot.Maximum))
                throw new InvalidOperationException("未能取得新的节目。");
            foreach (var song in page)
            {
                song.Order = Songs.Count;
                song.TrackId = Songs.Count + 1;
                Songs.Add(song);
            }
            _offset += data.Programs.Length;
            SongContainer.HasMore = data.More;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (disposedValue || token.IsCancellationRequested) return;
            _failed = SongContainer.HasMore = true;
            Common.AddToTeachingTipLists("节目加载失败，可以重试本页。");
        }
        finally
        {
            _reading = false;
            if (!disposedValue && !token.IsCancellationRequested)
            {
                NextPage.Content = _failed ? "重试本页" : "加载更多";
                NextPage.IsEnabled = RadioSort.IsEnabled = true;
                NextPage.Visibility = SongContainer.HasMore ? Visibility.Visible : Visibility.Collapsed;
                _ticks = 3;
                if (!SongContainer.HasMore || _failed) HyPlayList.OnTimerTicked -= GreedlyLoad;
                else if (Common.Setting.greedlyLoadPlayContainerItems)
                {
                    HyPlayList.OnTimerTicked -= GreedlyLoad;
                    HyPlayList.OnTimerTicked += GreedlyLoad;
                }
            }
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string rid)
            try
            {
                var json1 = await Common.NeteaseAPI?.RequestAsync(NeteaseApis.DjChannelDetailApi,
                    new DjChannelDetailRequest()
                    {
                        Id = rid
                    }, _cancellationToken);
                if (disposedValue || _cancellationToken.IsCancellationRequested) return;
                if (json1.IsError)
                {
                    Common.AddToTeachingTipLists("加载电台信息错误", json1.Error.Message);
                    return;
                }
                Radio = json1.Value.RadioData.MapToNCRadio();
            }
            catch (Exception)
            {
                if (!disposedValue) Common.AddToTeachingTipLists("未能取得电台信息，请稍后重试。");
                return;
            }

        if (e.Parameter is NCRadio radio) Radio = radio;
        if (disposedValue || !MusicAtlasId.IsValid(Radio?.id)) return;

        TextBoxRadioName.Text = Radio.name;
        TextBoxDJ.Content = Radio.DJ?.name ?? "未知主播";
        TextBlockDesc.Text = Radio.desc;
        if (!Common.Setting.noImage && Uri.TryCreate(Radio.cover + "?param=" + StaticSource.PICSIZE_SONGLIST_DETAIL_COVER,
            UriKind.Absolute, out var image) && (image.Scheme == "https" || image.Scheme == "http"))
            ImageRect.ImageSource = new BitmapImage(image);

        SongContainer.ListSource = "rd" + Radio.id;
        SongContainer.HasMore = true;
        await LoadProgram();
    }

    private void GreedlyLoad()
    {
        if (disposedValue || _reading || _failed) return;
        _ = Common.Invoke(() =>
        {
            if (!disposedValue && !_reading && !_failed && SongContainer.HasMore && --_ticks <= 0) _ = LoadProgram();
        });
    }

    private async void NextPage_OnClickPage_OnClick(object sender, RoutedEventArgs e)
    {
        if (!disposedValue && SongContainer.HasMore) await LoadProgram();
    }

    private async void ButtonPlayAll_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue || Radio == null) return;
        if (!SongContainer.HasMore && !_reading) HyPlayList.PlayVisible(Songs, null, Radio.id);
        else await HyPlayList.PlaySourceAsync("rd" + Radio.id, asc: asc, cancellation: _cancellationToken);
    }

    private void TextBoxDJ_OnTapped(object sender, RoutedEventArgs routedEventArgs)
    {
        if (!disposedValue && MusicAtlasId.IsValid(Radio?.DJ?.id)) Common.NavigatePage(typeof(Me), Radio.DJ.id);
    }

    private async void Button_Click(object sender, RoutedEventArgs e)
    {
        if (disposedValue || _reading || Radio == null) return;
        HyPlayList.OnTimerTicked -= GreedlyLoad;
        _order.Cancel();
        _order.Dispose();
        _order = new CancellationTokenSource();
        _cancellationToken = _order.Token;
        SongContainer.CancelSourceLoad();
        _offset = 0;
        asc = !asc;
        RadioSort.Content = asc ? "最早在前" : "最新在前";
        SongContainer.RadioAscending = asc;
        SongContainer.HasMore = true;
        Songs.Clear();
        await LoadProgram();
    }

    private async void BtnAddAll_Clicked(object sender, RoutedEventArgs e)
    {
        if (disposedValue || Radio == null) return;
        if (!SongContainer.HasMore && !_reading) HyPlayList.AppendNcSongRange(Songs.ToList());
        else await HyPlayList.AppendRadioList(Radio.id, asc, _cancellationToken);
    }

    private async void ButtonDownloadAll_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue || Radio == null || _downloading) return;
        _downloading = true;
        var token = _cancellationToken;
        try
        {
            var songs = !SongContainer.HasMore && !_reading ? Songs.ToList() :
                await HyPlayList.ReadCatalogAsync("rd" + Radio.id, asc, token);
            if (disposedValue || token.IsCancellationRequested) return;
            if (songs?.Count > 0) DownloadManager.AddDownload(songs);
            else Common.AddToTeachingTipLists("未取得完整节目列表，请稍后重试。");
        }
        catch (Exception)
        {
            if (!disposedValue && !token.IsCancellationRequested)
                Common.AddToTeachingTipLists("未能添加下载，请稍后重试。");
        }
        finally { _downloading = false; }
    }

    private void Dispose(bool disposing)
    {
        if (disposedValue) return;
        disposedValue = true;
        if (!disposing) return;
        HyPlayList.OnTimerTicked -= GreedlyLoad;
        _order.Cancel();
        ImageRect.ImageSource = null;
        SongContainer.Dispose();
        Songs.Clear();
        _order.Dispose();
    }

    ~RadioPage()
    {
        Dispose(disposing: false);
    }

    public void Dispose()
    {
        // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}