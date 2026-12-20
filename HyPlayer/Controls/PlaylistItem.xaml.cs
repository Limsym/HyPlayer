#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.Pages;
using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;

#endregion

//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

namespace HyPlayer.Controls;

public sealed partial class PlaylistItem : UserControl, IDisposable
{
    private NCPlayList playList;
    private bool disposedValue;

    public PlaylistItem(NCPlayList playList)
    {
        this.playList = playList;
        InitializeComponent();
    }

    private void UIElement_OnTapped(object sender, TappedRoutedEventArgs e)
    {
        Open_Click(sender, e);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (MusicAtlasId.IsValid(playList?.plid))
            Common.NavigatePage(typeof(SongListDetail), playList, new DrillInNavigationTransitionInfo());
    }

    private void Map_Click(object sender, RoutedEventArgs e)
    {
        if (MusicAtlasId.IsValid(playList?.plid)) Common.NavigatePage(typeof(MusicAtlasPage), playList);
    }

    private void UIElement_OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        StoryboardOut.Begin();
    }

    private void UIElement_OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        StoryboardIn.Begin();
    }

    private void UIElement_OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        StoryboardIn.Begin();
    }

    private async void PlayAllBtn_Click(object sender, RoutedEventArgs e)
    {
        //播放全部歌曲
        if (playList != null) await HyPlayList.PlaySourceAsync("pl" + playList.plid);
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        if (disposedValue || playList == null) return;
        if (Common.Setting.noImage || !Uri.TryCreate(playList.cover, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            ImageContainer.Source = null;
        else
        {
            var suffix = string.IsNullOrEmpty(uri.Query) ? "?param=" : "&param=";
            ImageContainerSource.UriSource = new Uri(uri.AbsoluteUri + suffix + StaticSource.PICSIZE_PLAYLIST_ITEM_COVER);
            ImageContainer.Source = ImageContainerSource;
        }
        TextBlockPLName.Text = playList.name ?? "未命名歌单";
        TextBlockPLAuthor.Text = playList.creater?.name ?? "网易云音乐";
        StoryboardIn.Begin();
    }

    private void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            if (disposing)
            {
                playList = null;
                ImageContainer.Source = null;
            }

            disposedValue = true;
        }
    }

    ~PlaylistItem()
    {
        Dispose(disposing: false);
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}