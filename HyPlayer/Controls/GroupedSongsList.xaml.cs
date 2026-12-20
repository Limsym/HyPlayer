#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.Pages;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;

#endregion

// The User Control item template is documented at https://go.microsoft.com/fwlink/?LinkId=234236

namespace HyPlayer.Controls;

public sealed partial class GroupedSongsList : IDisposable
{
    public static readonly DependencyProperty GroupedSongsProperty = DependencyProperty.Register(
        "GroupedSongs", typeof(CollectionViewSource), typeof(GroupedSongsList),
        new PropertyMetadata(default(CollectionViewSource)));

    public static readonly DependencyProperty ListSourceProperty = DependencyProperty.Register(
        "ListSource", typeof(string),
        typeof(GroupedSongsList),
        new PropertyMetadata(null)
    );


    public static readonly DependencyProperty IsMySongListProperty = DependencyProperty.Register(
        "IsMySongList", typeof(bool)
        ,
        typeof(GroupedSongsList),
        new PropertyMetadata(null)
    );

    public static readonly DependencyProperty ListHeaderProperty = DependencyProperty.Register(
        "ListHeader", typeof(UIElement), typeof(GroupedSongsList), new PropertyMetadata(default(UIElement)));

    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        "Footer", typeof(UIElement), typeof(GroupedSongsList), new PropertyMetadata(default(UIElement)));
    private bool disposedValue;

    public GroupedSongsList()
    {
        InitializeComponent();
        Loaded += Grouped_Loaded;
        Unloaded += Grouped_Unloaded;
    }

    public CollectionViewSource GroupedSongs
    {
        get => (CollectionViewSource)GetValue(GroupedSongsProperty);
        set
        {
            SetValue(GroupedSongsProperty, value);
            SongContainer.SelectedIndex = -1;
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

    public string ListSource
    {
        get => (string)GetValue(ListSourceProperty);
        set => SetValue(ListSourceProperty, value);
    }

    private bool _listening;

    private void Grouped_Loaded(object sender, RoutedEventArgs e)
    {
        if (disposedValue || _listening) return;
        _listening = true;
        HyPlayList.OnPlayItemChange += HyPlayListOnOnPlayItemChange;
        HyPlayList.OnSelectionPreview += HyPlayListOnOnPlayItemChange;
        RefreshSelection();
    }

    private void Grouped_Unloaded(object sender, RoutedEventArgs e)
    {
        if (!_listening) return;
        _listening = false;
        HyPlayList.OnPlayItemChange -= HyPlayListOnOnPlayItemChange;
        HyPlayList.OnSelectionPreview -= HyPlayListOnOnPlayItemChange;
    }

    internal void RefreshSelection()
    {
        if (!_listening || disposedValue || GroupedSongs?.Source is not IEnumerable<DiscSongs> discs) return;
        var current = HyPlayList.NowPlayingItem;
        var id = current?.ItemType == HyPlayItemType.Netease ? current.PlayItem?.Id : null;
        SongContainer.SelectedItem = id == null ? null : discs.SelectMany(d => d).FirstOrDefault(song => song.sid == id);
    }

    private void HyPlayListOnOnPlayItemChange(HyPlayItem playitem)
    {
        if (!_listening || disposedValue) return;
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

    private void FlyoutItemAddToPlayList_Click(object sender, RoutedEventArgs e)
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
        Common.NavigatePage(typeof(Comments), "sg" + (SongContainer.SelectedItem as NCSong)?.sid);
    }

    private void FlyoutItemDownload_Click(object sender, RoutedEventArgs e)
    {
        foreach (NCSong ncsong in SongContainer.SelectedItems)
            DownloadManager.AddDownload(ncsong);
    }

    private void BtnMV_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItems.Count == 0) return;
        Common.NavigatePage(typeof(MVPage), SongContainer.SelectedItem as NCSong ?? new NCSong());
    }

    private async void FlyoutCollection_Click(object sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItems.Count == 0) return;
        await new SongListSelect((SongContainer.SelectedItem as NCSong)?.sid).ShowAsync();
    }

    private void Grid_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not Grid element || element.DataContext is not NCSong) return;
        if (SongContainer.SelectionMode == ListViewSelectionMode.Single)
        {
            SongContainer.SelectedItem = element.DataContext;
        }

        SongContainer.ContextFlyout.ShowAt(element,
            new FlyoutShowOptions
            { Position = e?.GetPosition(element) ?? new Point(element?.ActualWidth ?? 0, 80) });
    }

    private void SongContainer_OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (disposedValue || e.ClickedItem is not NCSong song ||
            SongContainer.SelectionMode == ListViewSelectionMode.Multiple ||
            GroupedSongs?.Source is not IEnumerable<DiscSongs> discs) return;
        if (!song.IsAvailable)
        {
            Common.AddToTeachingTipLists("歌曲不可用", $"歌曲 {song.songname} 当前不可用");
            return;
        }
        HyPlayList.PlayVisible(discs.SelectMany(d => d), song.sid, ListSource?.Length > 2 ? ListSource.Substring(2) : "content");
    }

    public void Dispose()
    {
        if (disposedValue) return;
        disposedValue = true;
        Grouped_Unloaded(this, null);
        Loaded -= Grouped_Loaded;
        Unloaded -= Grouped_Unloaded;
    }
}