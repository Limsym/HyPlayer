#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.Pages;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;

#endregion

// The User Control item template is documented at https://go.microsoft.com/fwlink/?LinkId=234236

namespace HyPlayer.Controls;

public sealed partial class SongsList : UserControl, IDisposable
{
    public static readonly DependencyProperty MultiSelectProperty =
        DependencyProperty.Register("MultiSelect", typeof(bool), typeof(SongsList), new PropertyMetadata(false));


    public static readonly DependencyProperty IsSearchEnabledProperty = DependencyProperty.Register(
        "IsSearchEnabled", typeof(bool),
        typeof(SongsList),
        new PropertyMetadata(null)
    );

    public static readonly DependencyProperty SongsProperty = DependencyProperty.Register(
        "Songs", typeof(ObservableCollection<NCSong>),
        typeof(SongsList),
        new PropertyMetadata(null, (d, e) =>
            ((SongsList)d)._filter.Bind(e.NewValue as ObservableCollection<NCSong>))
    );

    public static readonly DependencyProperty ListSourceProperty = DependencyProperty.Register(
        "ListSource", typeof(string),
        typeof(SongsList),
        new PropertyMetadata(null)
    );


    public static readonly DependencyProperty IsMySongListProperty = DependencyProperty.Register(
        "IsMySongList", typeof(bool)
        ,
        typeof(SongsList),
        new PropertyMetadata(null)
    );

    public static readonly DependencyProperty ListHeaderProperty = DependencyProperty.Register(
        "ListHeader", typeof(UIElement), typeof(SongsList), new PropertyMetadata(default(UIElement)));

    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        "Footer", typeof(UIElement), typeof(SongsList), new PropertyMetadata(default(UIElement)));

    private readonly PlaybackFilter<NCSong> _filter = new(Matches);
    private ObservableCollection<NCSong> VisibleSongs => _filter.Rows;
    internal bool HasMore { get; set; }
    internal bool RadioAscending { get; set; }
    private int _queryVersion;
    private bool _removing;
    private bool _listening;
    private CancellationTokenSource _lifetime = new();

    internal void CancelSourceLoad()
    {
        if (disposedValue) return;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _lifetime = new CancellationTokenSource();
    }

    public static readonly DependencyProperty CanViewCommentsProperty = DependencyProperty.Register(
        "CanViewComments", typeof(bool), typeof(SongsList), new PropertyMetadata(false));
    //public bool IsManualSelect = true;

    public SongsList()
    {
        InitializeComponent();
        _filter.Refreshed += RefreshSelection;
        VisibleSongs.CollectionChanged += OnVisibleChanged;
        Unloaded += SongListRoot_Unloaded;
    }

    public bool MultiSelect
    {
        get => (bool)GetValue(MultiSelectProperty);
        set
        {
            /*SongContainer.SelectionMode = (value? ListViewSelectionMode.Multiple : ListViewSelectionMode.Single);*/
            //IsManualSelect = false;
            SetValue(MultiSelectProperty, value);
            //IsManualSelect = true;
        }
    }

    public UIElement ListHeader
    {
        get => (UIElement)GetValue(ListHeaderProperty);
        set
        {
            HeaderPanel.Padding = new Thickness(0, 0, 0, 25);
            SetValue(ListHeaderProperty, value);
        }
    }

    public UIElement Footer
    {
        get => (UIElement)GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }


    public bool IsMySongList
    {
        get => (bool)GetValue(IsMySongListProperty);
        set => SetValue(IsMySongListProperty, value);
    }

    public bool IsSearchEnabled
    {
        get => (bool)GetValue(IsSearchEnabledProperty);
        set
        {
            if (value)
                HeaderPanel.Padding = new Thickness(0, 0, 0, 25);
            SetValue(IsSearchEnabledProperty, value);
        }
    }

    public ObservableCollection<NCSong> Songs
    {
        get => (ObservableCollection<NCSong>)GetValue(SongsProperty);
        set => SetValue(SongsProperty, value);
    }

    public bool CanViewComments
    {
        get => (bool)GetValue(CanViewCommentsProperty) && Common.Setting.notClearMode;
        set => SetValue(CanViewCommentsProperty, value);
    }

    public string ListSource
    {
        get => (string)GetValue(ListSourceProperty);
        set => SetValue(ListSourceProperty, value);
    }

    private bool disposedValue;

    private void RefreshSelection()
    {
        if (disposedValue || !_listening || MultiSelect || SongContainer == null) return;
        var item = HyPlayList.NowPlayingItem;
        var id = item?.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive ? null : item?.PlayItem?.Id;
        SongContainer.SelectedItem = id == null ? null : VisibleSongs.FirstOrDefault(song => song.sid == id);
    }

    private void OnVisibleChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (disposedValue || !_listening || MultiSelect || e.NewItems == null) return;
        var current = HyPlayList.NowPlayingItem;
        if (current?.PlayItem == null || current.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive) return;
        foreach (var row in e.NewItems.OfType<NCSong>())
            if (row.sid == current.PlayItem.Id) { SongContainer.SelectedItem = row; break; }
    }

    private void HyPlayListOnOnPlayItemChange(HyPlayItem playitem)
    {
        if (disposedValue || !_listening) return;
        _ = Common.Invoke(() =>
        {
            if (!disposedValue && _listening && ReferenceEquals(playitem?.PlayItem, HyPlayList.NowPlayingItem?.PlayItem))
                RefreshSelection();
        });
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        Grid_RightTapped(((StackPanel)((Button)sender)?.Parent)?.Parent, null);
    }

    private void FlyoutItemPlay_Click(object sender, RoutedEventArgs e)
    {
        var songs = SongContainer.SelectedItems.OfType<NCSong>().Where(s => s.IsAvailable).ToList();
        if (songs.Count == 0)
        {
            Common.AddToTeachingTipLists("没有可播放的歌曲。");
            return;
        }
        HyPlayList.AppendNcSongRange(songs);
        var first = songs[0];
        var slot = HyPlayList.List.FindIndex(t => t?.PlayItem?.Id == first.sid &&
            !t.PlayItem.IsLocalFile && t.ItemType == first.Type);
        if (slot >= 0) HyPlayList.SongMoveTo(slot);
    }

    private void FlyoutItemAddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItems.Count == 0) return;
        var selected = SongContainer.SelectedItems.Cast<NCSong>().ToList();
        HyPlayList.PlayNext(selected);
        var skipped = selected.Count(t => !t.IsAvailable);
        if (skipped > 0) Common.AddToTeachingTipLists("部分歌曲不可用", $"已略过 {skipped} 首，其余将接着播放。");
    }

    private async void FlyoutItemSinger_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItem is not NCSong song) return;
        var artists = song.Artist?.Where(a => a != null && MusicAtlasId.IsValid(a.id)).ToList();
        if (artists == null || artists.Count == 0)
        {
            Common.AddToTeachingTipLists("这首歌暂无歌手信息。");
            return;
        }
        if (artists[0].Type == HyPlayItemType.Radio) Common.NavigatePage(typeof(Me), artists[0].id);
        else if (artists.Count > 1) await new ArtistSelectDialog(artists).ShowAsync();
        else Common.NavigatePage(typeof(ArtistPage), artists[0].id);
    }

    private void FlyoutItemAlbum_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItem is not NCSong song) return;
        if (!MusicAtlasId.IsValid(song.Album?.id)) Common.AddToTeachingTipLists("此歌曲无专辑页面");
        else Common.NavigatePage(typeof(AlbumPage), song.Album);
    }

    private void FlyoutItemComments_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItems.Count == 0) return;
        Common.NavigatePage(typeof(Comments), "sg" + (SongContainer.SelectedItem as NCSong).sid);
    }

    private void FlyoutItemDownload_Click(object sender, RoutedEventArgs e)
    {
        foreach (NCSong ncsong in SongContainer.SelectedItems)
            DownloadManager.AddDownload(ncsong);
    }

    private void BtnMV_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItems.Count == 0) return;
        Common.NavigatePage(typeof(MVPage), (SongContainer.SelectedItem as NCSong));
    }

    private async void FlyoutCollection_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItems.Count == 0) return;
        await new SongListSelect((SongContainer.SelectedItem as NCSong).sid).ShowAsync();
    }

    private async void Btn_Del_Click(object sender, RoutedEventArgs e)
    {
        var origin = ListSource;
        if (disposedValue || _removing || !IsMySongList || origin?.StartsWith("pl", StringComparison.Ordinal) != true ||
            !MusicAtlasId.IsValid(origin.Substring(2)) || Songs == null) return;
        var owner = Common.AccountVersion;
        var source = Songs;
        var chosen = SongContainer.SelectedItems.OfType<NCSong>().Where(s => MusicAtlasId.IsValid(s.sid)).ToArray();
        if (chosen.Length == 0) return;
        _removing = true;
        bool Current() => !disposedValue && owner == Common.AccountVersion && ListSource == origin && ReferenceEquals(source, Songs);
        try
        {
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaylistTracksEditApi,
                new PlaylistTracksEditRequest
                {
                    IdList = chosen.Select(t => t.sid).Distinct().ToList(),
                    IsAdd = false,
                    PlaylistId = origin.Substring(2)
                });
            if (!Current()) return;
            if (response.IsError || response.Value?.Code != 200)
            {
                Common.AddToTeachingTipLists("未能从歌单删除，请稍后重试。");
                return;
            }
            if (origin.Substring(2) == Common.LikedPlaylistId)
            {
                Common.LikedSongs.ObserveChange(owner, chosen.Select(song => song.sid), false);
                HyPlayList.RefreshLike();
            }
            foreach (var song in chosen) source.Remove(song);
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("删除结果未确认，请刷新歌单。");
        }
        finally { _removing = false; }
    }

    private void Grid_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not Grid element || element.DataContext is not NCSong) return;
        if (SongContainer.SelectionMode == ListViewSelectionMode.Single)
        {
            //IsManualSelect = false;
            SongContainer.SelectedItem = element.DataContext;
            //IsManualSelect = true;
        }

        SongContainer.ContextFlyout.ShowAt(element,
            new FlyoutShowOptions
            { Position = e?.GetPosition(element) ?? new Point(element?.ActualWidth ?? 0, 80) });
    }

    public static Brush GetBrush(bool IsAvailable)
    {
        return IsAvailable
            ? (Brush)Application.Current.Resources["DefaultTextForegroundThemeBrush"]
            : new SolidColorBrush(Color.FromArgb(255, 128, 128, 128));
    }

    private static bool Matches(NCSong song, string query)
    {
        bool Has(string value) => value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        return Has(song.songname) || Has(song.sid) || Has(song.Album?.name) ||
               Has(song.transname) || Has(song.alias) || Has(song.ArtistString);
    }

    private GridLength GetSearchHeight(bool IsEnabled)
    {
        if (IsEnabled)
            return new GridLength(35);
        return new GridLength(0);
    }

    private void SongListRoot_Loaded(object sender, RoutedEventArgs e)
    {
        if (_listening || disposedValue) return;
        _listening = true;
        HyPlayList.OnPlayItemChange += HyPlayListOnOnPlayItemChange;
        HyPlayList.OnSelectionPreview += HyPlayListOnOnPlayItemChange;
        RefreshSelection();
    }

    private void SongListRoot_Unloaded(object sender, RoutedEventArgs e)
    {
        if (!_listening) return;
        _listening = false;
        HyPlayList.OnPlayItemChange -= HyPlayListOnOnPlayItemChange;
        HyPlayList.OnSelectionPreview -= HyPlayListOnOnPlayItemChange;
    }

    private async void SongContainer_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (disposedValue || MultiSelect || e.ClickedItem is not NCSong song ||
            SongContainer.SelectionMode == ListViewSelectionMode.Multiple) return;
        if (!song.IsAvailable)
        {
            Common.AddToTeachingTipLists("歌曲不可用", $"歌曲 {song.songname} 当前不可用");
            return;
        }
        var list = ListSource;
        var hasSource = list?.Length > 2 && list != "content";
        if (_filter.Query.Length == 0 && HasMore && hasSource &&
            (list.StartsWith("pl", StringComparison.Ordinal) || list.StartsWith("rd", StringComparison.Ordinal)))
            await HyPlayList.PlaySourceAsync(list, song.sid, RadioAscending, _lifetime.Token);
        else
            HyPlayList.PlayVisible(VisibleSongs, song.sid, hasSource ? list.Substring(2) : "content");
    }

    public void Dispose()
    {
        if (disposedValue) return;
        disposedValue = true;
        ++_queryVersion;
        SongListRoot_Unloaded(this, null);
        Unloaded -= SongListRoot_Unloaded;
        VisibleSongs.CollectionChanged -= OnVisibleChanged;
        _filter.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private async void FilterBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        var version = ++_queryVersion;
        await Task.Delay(150);
        if (!disposedValue && version == _queryVersion) _filter.Submit(sender.Text);
    }

    private void FilterBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        ++_queryVersion;
        if (!disposedValue) _filter.Submit(args.QueryText);
    }

    private void ToolbarNavigationView_ItemInvoked(Microsoft.UI.Xaml.Controls.NavigationView sender,
        Microsoft.UI.Xaml.Controls.NavigationViewItemInvokedEventArgs args)
    {
        var item = args.InvokedItemContainer;
        switch (item.Tag)
        {
            case "FocusingCurrent":
                if (HyPlayList.NowPlayingItem?.PlayItem is null) return;
                var idx = VisibleSongs.ToList().FindIndex(t => t.sid == HyPlayList.NowPlayingItem.PlayItem?.Id);
                if (idx == -1) return;
                SongContainer.ScrollIntoView(VisibleSongs[idx], ScrollIntoViewAlignment.Leading);
                break;
            case "Comments":
                if (!disposedValue && ListSource?.StartsWith("pl", StringComparison.Ordinal) == true &&
                    MusicAtlasId.IsValid(ListSource.Substring(2))) Common.NavigatePage(typeof(Comments), ListSource);
                break;
            default:
                break;
        }
    }

    internal void ScrollToStart()
    {
        if (!disposedValue && VisibleSongs.Count != 0)
            SongContainer.ScrollIntoView(VisibleSongs[0], ScrollIntoViewAlignment.Leading);
    }

    private void FocusingCurrent_OnClicked(object sender, RoutedEventArgs e)
    {
        if (HyPlayList.NowPlayingItem?.PlayItem is null) return;
        var idx = VisibleSongs.ToList().FindIndex(t => t.sid == HyPlayList.NowPlayingItem.PlayItem?.Id);
        if (idx == -1) return;
        SongContainer.ScrollIntoView(VisibleSongs[idx], ScrollIntoViewAlignment.Leading);
    }
}