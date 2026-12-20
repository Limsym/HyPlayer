#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.Pages;
using Microsoft.Toolkit.Uwp.Notifications;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Notifications;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using HyPlayer.NeteaseApi.ApiContracts.PersonalFM;

#endregion

//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

namespace HyPlayer.Controls;

public sealed partial class PlayBar
{
    private async void MusicAtlasClassification_Click(object sender, RoutedEventArgs e) => await MusicAtlasSongDialog.ShowCurrentAsync();
    private SolidColorBrush BackgroundElayBrush = new(Colors.Transparent);
    private bool _isSliding = false;
    public PlayMode NowPlayType = PlayMode.DefaultRoll;
    private TimeSpan StartingTimeSpan = TimeSpan.Zero;
    private readonly PlaybackRows<HyPlayItem> _playItems = new();
    public ObservableCollection<HyPlayItem> PlayItems => _playItems;
    private bool _eventsAttached;
    private bool _visualsInitialized;
    private ToastNotification _desktopLyrics;
#nullable enable
    private ManipulationStartedRoutedEventArgs? _slidingEventArgs = null;
#nullable restore
    private bool realSelectSong;

    /*
private Storyboard TbSongNameScrollStoryBoard;
private double lastOffsetX;
DoubleAnimation verticalAnimation;
*/

    public PlayBar()
    {
        Common.BarPlayBar = this;
        InitializeComponent();
        Unloaded += UserControl_Unloaded;
    }

    public TimeSpan nowtime => HyPlayList.DisplayPosition;

    private void HyPlayListOnOnSongRemoveAll()
    {
        _ = Common.Invoke(() =>
        {
            if (HyPlayList.List.Count > 0 || HyPlayList.NowPlayingItem?.PlayItem != null) return;
            PlayItems.Clear();
            PlayListTitle.Text = "播放列表";
            Btn_Share.IsEnabled = BtnLike.IsEnabled = false;
            ShowLike(false);
            PlayStateIcon.Glyph = "\uF5B0";
            TbSingerName.Content = null;
            TbSongName.Text = "";
            TbAlbumName.Content = null;
            ShowQuality("无歌曲");
            SliderProgress.Value = 0;
            TextBlockNowTime.Text = TextBlockTotalTime.Text = "0:00";
            AlbumImageSource.UriSource = new Uri("ms-appx:///Assets/icon.png");
            ApplicationView.GetForCurrentView().Title = "";
        });
    }


    private void UpdateSMTC(TimeSpan pos)
    {
        // Create our timeline properties object 
        var timelineProperties = new SystemMediaTransportControlsTimelineProperties();

        // Fill in the data, using the media elements properties 
        timelineProperties.StartTime = TimeSpan.FromSeconds(0);
        timelineProperties.MinSeekTime = TimeSpan.FromSeconds(0);
        timelineProperties.Position = HyPlayList.Player.PlaybackSession.Position;
        timelineProperties.MaxSeekTime =
            TimeSpan.FromMilliseconds(HyPlayList.NowPlayingItem.PlayItem.LengthInMilliseconds);
        timelineProperties.EndTime =
            TimeSpan.FromMilliseconds(HyPlayList.NowPlayingItem.PlayItem.LengthInMilliseconds);
        // Update the System Media transport Controls 
        HyPlayList.MediaSystemControls.UpdateTimelineProperties(timelineProperties);
    }

    private void StopDesktopLyrics()
    {
        HyPlayList.OnPlayPositionChange -= FreshDesktopLyric;
        if (_desktopLyrics != null) _desktopLyrics.Dismissed -= Toast_Dismissed;
        _desktopLyrics = null;
    }

    public void InitializeDesktopLyric()
    {
        StopDesktopLyrics();
        if (Common.Setting.toastLyric)
        {
            var desktopLyricsToast = new ToastContentBuilder();
            desktopLyricsToast.SetToastScenario(ToastScenario.IncomingCall);
            desktopLyricsToast.AddAudio(new ToastAudio { Silent = true });
            desktopLyricsToast.AddVisualChild(new AdaptiveText
            {
                Text = new BindableString("Title"),
                HintStyle = AdaptiveTextStyle.Header
            });
            desktopLyricsToast.AddVisualChild(new AdaptiveText
            {
                Text = new BindableString("PureLyric")
            });
            desktopLyricsToast.AddVisualChild(new AdaptiveText
            {
                Text = new BindableString("Translation")
            });
            desktopLyricsToast.AddVisualChild(new AdaptiveProgressBar
            {
                ValueStringOverride = new BindableString("TotalValueString"),

                Status = new BindableString("CurrentValueString"),

                Value = new BindableProgressBarValue("CurrentValue")
            });
            var toast = new ToastNotification(desktopLyricsToast.GetXml())
            {
                Tag = "HyPlayerDesktopLyrics",
                Data = new NotificationData()
            };
            toast.Data.Values["Title"] = "当前无音乐播放";
            toast.Data.Values["PureLyric"] = "当前无歌词";
            toast.Data.Values["TotalValueString"] = "0:00:00";
            toast.Data.Values["CurrentValueString"] = "0:00:00";
            toast.Data.Values["CurrentValue"] = "0";

            toast.Data.SequenceNumber = 0;
            toast.ExpirationTime = DateTimeOffset.Now.AddMinutes(60);
            var notifier = ToastNotificationManager.CreateToastNotifier();
            notifier.Show(toast);
            _desktopLyrics = toast;
            toast.Dismissed += Toast_Dismissed;
            HyPlayList.OnPlayPositionChange += FreshDesktopLyric;
        }
        else
        {
            try { ToastNotificationManager.History.Remove("HyPlayerDesktopLyrics"); }
            catch (Exception) { /* Notifications may be disabled. */ }
        }
    }

    private void Toast_Dismissed(ToastNotification sender, ToastDismissedEventArgs args)
    {
        if (!_eventsAttached || !ReferenceEquals(sender, _desktopLyrics)) return;
        if (args.Reason == ToastDismissalReason.TimedOut && Common.Setting.toastLyric)
        {
            var notifier = ToastNotificationManager.CreateToastNotifier();
            notifier.Show(sender);
        }
        else if (Common.Setting.toastLyric)
        {
            Common.Setting.toastLyric = false;
        }
    }

    private void FreshDesktopLyric(TimeSpan ts)
    {
        var data = new NotificationData
        {
            SequenceNumber = 0
        };
        var song = HyPlayList.NowPlayingItem?.PlayItem;
        if (song == null) return;
        var lines = HyPlayList.LyricInfo.Lyrics;
        var index = HyPlayList.LyricPos;
        var current = index >= 0 && index < lines.Count ? lines[index] : null;
        var duration = PlaybackTimeline.Duration(song.LengthInMilliseconds);
        var fraction = PlaybackTimeline.Percent(ts, duration.TotalMilliseconds) / 100;
        data.Values["Title"] = song.Name ?? "";
        data.Values["PureLyric"] = current?.LyricLine?.CurrentLyric ?? "";
        data.Values["Translation"] = current?.Translation ??
            (current != null && index + 1 < lines.Count ? lines[index + 1].LyricLine.CurrentLyric : "");
        data.Values["TotalValueString"] = duration.ToString(@"hh\:mm\:ss");
        data.Values["CurrentValueString"] = ts.ToString(@"hh\:mm\:ss");
        data.Values["CurrentValue"] = fraction.ToString(System.Globalization.CultureInfo.InvariantCulture);
        try { ToastNotificationManager.CreateToastNotifier().Update(data, "HyPlayerDesktopLyrics"); }
        catch (Exception) { /* Toast may already be dismissed. */ }
    }

    public void OnPlayPositionChange(TimeSpan ts)
    {
        _ = Common.Invoke(() =>
        {
            if (HyPlayList.NowPlayingItem?.PlayItem == null) return;
            var position = HyPlayList.DisplayPosition;
            if (!_isSliding)
            {
                SliderProgress.Value = Math.Min(SliderProgress.Maximum, Math.Max(0, position.TotalMilliseconds));
                TextBlockNowTime.Text = PlaybackTimeline.Clock(position);
            }
            PlayStateIcon.Glyph = HyPlayList.CanPause ? "\uF8AE" : "\uF5B0";
        });
    }

    public void SetPlayBarIdleBackground(SolidColorBrush colorBrush)
    {
        var color = colorBrush.Color;
        color.A = 80;
        BackgroundElayBrush = new SolidColorBrush(color);
    }

    private void ShowQuality(string tag)
    {
        TbSongTag.Text = tag ?? "";
        if (tag != null && tag.Length > 2 && tag != "无歌曲")
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1)
            };
            gradient.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 251, 251, 206) });
            gradient.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 223, 155, 28) });
            SongInfoTag.Background = gradient;
            SongInfoTag.BorderBrush = new SolidColorBrush(Colors.Transparent);
            TbSongTag.Foreground = new SolidColorBrush(Colors.Black);
        }
        else
        {
            var brush = new SolidColorBrush(Colors.Red);
            SongInfoTag.BorderBrush = brush;
            SongInfoTag.Background = null;
            TbSongTag.Foreground = brush;
        }
    }

    public void LoadPlayingFile(HyPlayItem mpi)
    {
        if (mpi?.PlayItem == null || !ReferenceEquals(mpi, HyPlayList.NowPlayingItem)) return;
        var song = mpi.PlayItem;
        _ = Common.Invoke(() =>
        {
            if (!ReferenceEquals(mpi, HyPlayList.NowPlayingItem) || !ReferenceEquals(song, mpi.PlayItem)) return;
            ApplicationView.GetForCurrentView().Title = $"{song.Name} - {song.ArtistString}";
            if (Common.IsInFm)
            {
                IconPrevious.Glyph = "\uE7E8";
                IconPlayType.Glyph = "\uE107";
                FlyoutPlayRollType.Text = "我不喜欢";
            }
            else
            {
                IconPrevious.Glyph = "\uF8AC";
                switch (HyPlayList.NowPlayType)
                {
                    case PlayMode.Shuffled:
                        //随机
                        IconPlayType.Glyph = "\uE14B";
                        FlyoutPlayRollType.Text = "随机播放";
                        break;
                    case PlayMode.SinglePlay:
                        //单曲
                        IconPlayType.Glyph = "\uE1CC";
                        FlyoutPlayRollType.Text = "单曲循环";
                        break;
                    case PlayMode.DefaultRoll:
                        //顺序
                        IconPlayType.Glyph = "\uE169";
                        FlyoutPlayRollType.Text = "顺序播放";
                        break;
                }
            }

            var totalTime = PlaybackTimeline.Duration(song.LengthInMilliseconds);
            TextBlockTotalTime.Text = PlaybackTimeline.Clock(totalTime);
            if (_isSliding)
            {
                _slidingEventArgs?.Complete();
                _isSliding = false;
            }

            SliderProgress.Minimum = 0;
            SliderProgress.Maximum = totalTime.TotalMilliseconds;
            var progress = HyPlayList.DisplayPosition;
            SliderProgress.Value = Math.Min(SliderProgress.Maximum, Math.Max(0, progress.TotalMilliseconds));
            TextBlockNowTime.Text = PlaybackTimeline.Clock(progress);
            PlayStateIcon.Glyph = HyPlayList.CanPause ? "\uF8AE" : "\uF5B0";

            if (HyPlayList.CoverBuffer == null) AlbumImageSource.UriSource = new Uri("ms-appx:///Assets/icon.png");
            TbSingerName.Content = song.ArtistString;
            TbSongName.Text = song.Name;
            TbAlbumName.Content = song.AlbumString;

            // 新版随机播放算法
            realSelectSong = false;
            if (HyPlayList.NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating &&
                Common.Setting.displayShuffledList)
                ListBoxPlayList.SelectedIndex = HyPlayList.ShufflingIndex;
            else
                ListBoxPlayList.SelectedIndex = HyPlayList.NowPlaying;

            realSelectSong = true;

            ShowQuality(HyPlayList.Preparing ? "加载" : song.QualityTag);
            var eligible = mpi.ItemType == HyPlayItemType.Netease && MusicAtlasId.IsValid(song.Id);
            Btn_Share.IsEnabled = eligible;
            BtnLike.IsEnabled = eligible;
            ShowLike(eligible && Common.LikedSongs.Contains(song.Id));
        });
    }

    public void RefreshSongList(bool isShuffle = false)
    {
        var shuffled = HyPlayList.NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating &&
                       Common.Setting.displayShuffledList && HyPlayList.ShuffleList.Count == HyPlayList.List.Count;
        var rows = shuffled ? HyPlayList.ShuffleList.Select(i => HyPlayList.List[i]).ToList() : HyPlayList.List.ToList();
        var current = shuffled ? HyPlayList.ShufflingIndex : HyPlayList.NowPlaying;
        PlayListTitle.Text = (shuffled ? "随机播放列表" : "播放列表") + " (共" + rows.Count + "首)";
        realSelectSong = false;
        try
        {
            _playItems.Replace(rows);
            ListBoxPlayList.SelectedIndex = current >= 0 && current < rows.Count ? current : -1;
        }
        finally { realSelectSong = true; }
    }

    private async void BtnPlayStateChange_OnClick(object sender, RoutedEventArgs e)
    {
        if (HyPlayList.CanPause)
        {
            await HyPlayList.SongFadeRequest(HyPlayList.SongFadeEffectType.PauseFadeOut);

            PlayBarBackgroundAni.Stop();
        }
        else
        {
            //HyPlayList.Player.Play();
            await HyPlayList.SongFadeRequest(HyPlayList.SongFadeEffectType.PlayFadeIn);

            if (Common.Setting.playbarBackgroundBreath && HyPlayList.CanPause)
                PlayBarBackgroundAni.Begin();
        }
        PlayStateIcon.Glyph = HyPlayList.CanPause ? "\uF8AE" : "\uF5B0";
    }

    private void SliderAudioRate_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        HyPlayList.PlayerOutgoingVolume = e.NewValue / 100;
    }

    private void BtnMute_OnCllick(object sender, RoutedEventArgs e)
    {
        HyPlayList.Player.IsMuted = !HyPlayList.Player.IsMuted;
        BtnMuteIcon.Glyph = HyPlayList.Player.IsMuted ? "\uE198" : "\uE15D";
        FlyoutBtnMuteIcon.Glyph = HyPlayList.Player.IsMuted ? "\uE198" : "\uE15D";
        BtnVolIcon.Glyph = HyPlayList.Player.IsMuted ? "\uE198" : "\uE15D";
        //SliderAudioRate.Visibility = HyPlayList.Player.IsMuted ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void BtnPreviousSong_OnClick(object sender, RoutedEventArgs e)
    {
        if (Common.IsInFm)
            PersonalFM.ExitFm();
        else
            await HyPlayList.SongFadeRequest(HyPlayList.SongFadeEffectType.UserNextFadeOut,
                HyPlayList.SongChangeType.Previous);
    }

    private async void BtnNextSong_OnClick(object sender, RoutedEventArgs e)
    {
        await HyPlayList.SongFadeRequest(HyPlayList.SongFadeEffectType.UserNextFadeOut, HyPlayList.SongChangeType.Next);
    }

    private void ListBoxPlayList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!realSelectSong) return;
        var shuffled = HyPlayList.NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating &&
                       Common.Setting.displayShuffledList;
        var index = PlaybackOrder.ResolveRow(ListBoxPlayList.SelectedIndex, HyPlayList.List.Count,
            shuffled ? HyPlayList.ShuffleList : null);
        if (index >= 0 && index != HyPlayList.NowPlaying) HyPlayList.SongMoveTo(index);
    }

    public void ShowExpandedPlayer()
    {
        ButtonExpand.Visibility = Visibility.Collapsed;
        ButtonCollapse.Visibility = Visibility.Visible;
        PlayBarBackgroundFadeOut.Begin();
        //Common.PageMain.MainFrame.Visibility = Visibility.Collapsed;
        Common.PageMain.ExpandedPlayer.Visibility = Visibility.Visible;
        Common.PageMain.ExpandedPlayer.Navigate(typeof(ExpandedPlayer), null,
            new EntranceNavigationTransitionInfo());
        Common.PageMain.MainFrame.Visibility = Visibility.Collapsed;
        Common.PageMain.GridPlayBarMarginBlur.Visibility = Visibility.Collapsed;
        if (Common.Setting.expandAnimation && GridSongInfoContainer.Visibility == Visibility.Visible)
            try
            {
                ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("SongTitle", TbSongName);
                if (GridSongInfoContainer.Visibility == Visibility.Visible)
                    ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("SongImg", AlbumImage);

                ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("SongArtist", TbSingerName);
                Common.PageExpandedPlayer.StartExpandAnimation();
            }
            catch (Exception)
            {
                //ignore
            }

        if (Common.Setting.forceMemoryGarbage)
            Common.NavigatePage(typeof(BlankPage));
        Common.isExpanded = true;
        GridSongInfo.Visibility = Visibility.Collapsed;
        GridSongAdvancedOperation.Visibility = Visibility.Visible;
    }

    private void ButtonExpand_OnClick(object sender, RoutedEventArgs e)
    {
        ShowExpandedPlayer();
    }

    public async void ButtonCollapse_OnClick(object sender, RoutedEventArgs e)
    {
        await CollapseExpandedPlayer();
    }

    public async Task CollapseExpandedPlayer()
    {
        Common.PageMain.IsExpandedPlayerInitialized = false;
        if (Common.PageExpandedPlayer == null) return;
        Common.PageExpandedPlayer.StartCollapseAnimation();
        GridSongAdvancedOperation.Visibility = Visibility.Collapsed;
        GridSongInfo.Visibility = Visibility.Visible;
        PlayBarBackgroundFadeIn.Begin();
        Common.BrushManagement.AccentBrush = null;
        if (Common.Setting.expandAnimation && GridSongInfoContainer.Visibility == Visibility.Visible)
        {
            ConnectedAnimation anim1 = null;
            ConnectedAnimation anim2 = null;
            ConnectedAnimation anim3 = null;
            ConnectedAnimation anim4 = null;
            anim1 = ConnectedAnimationService.GetForCurrentView().GetAnimation("SongTitle");
            anim2 = ConnectedAnimationService.GetForCurrentView().GetAnimation("SongImg");
            anim3 = ConnectedAnimationService.GetForCurrentView().GetAnimation("SongArtist");
            anim4 = ConnectedAnimationService.GetForCurrentView().GetAnimation("SongAlbum");
            if (anim4 != null) anim4.Configuration = new DirectConnectedAnimationConfiguration();
            if (anim3 != null) anim3.Configuration = new DirectConnectedAnimationConfiguration();
            if (anim2 != null) anim2.Configuration = new DirectConnectedAnimationConfiguration();
            if (anim1 != null) anim1.Configuration = new DirectConnectedAnimationConfiguration();
            try
            {
                anim3?.TryStart(TbSingerName);
                anim1?.TryStart(TbSongName);
                anim2?.TryStart(AlbumImage);
                anim4?.TryStart(TbAlbumName);
            }
            catch
            {
                //ignore
            }
        }

        if (Common.Setting.forceMemoryGarbage)
            Common.NavigateBack();
        ButtonExpand.Visibility = Visibility.Visible;
        ButtonCollapse.Visibility = Visibility.Collapsed;
        Common.PageMain.GridPlayBarMarginBlur.Visibility = Visibility.Visible;
        Common.PageExpandedPlayer?.Dispose();
        Common.PageExpandedPlayer = null;
        Common.PageMain.ExpandedPlayer.Navigate(typeof(BlankPage));
        //Common.PageMain.MainFrame.Visibility = Visibility.Visible;
        Common.PageMain.MainFrame.Visibility = Visibility.Visible;
        Common.PageMain.ExpandedPlayer.Visibility = Visibility.Collapsed;
        Window.Current.SetTitleBar(Common.PageBase.AppTitleBar);
        Common.isExpanded = false;
        await RefreshPlayBarCover(HyPlayList.NowPlayingHashCode, HyPlayList.CoverBuffer);
    }

    private void ButtonCleanAll_OnClick(object sender, RoutedEventArgs e)
    {
        HyPlayList.ManualRemoveAllSong();
    }

    private void ButtonAddLocal_OnClick(object sender, RoutedEventArgs e)
    {
        _ = HyPlayList.PickLocalFile();
    }

    private void PlayListRemove_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button btn)
            {
                var item = btn.DataContext as HyPlayItem;
                var index = HyPlayList.List.IndexOf(item);
                HyPlayList.RemoveSong(index);
            }
        }
        catch
        {
        }
    }

    private async void BtnPlayRollType_OnClick(object sender, RoutedEventArgs e)
    {
        if (!Common.IsInFm)
        {
            switch (HyPlayList.NowPlayType)
            {
                case PlayMode.DefaultRoll:
                    //变成随机
                    HyPlayList.ChangePlayMode(PlayMode.Shuffled);
                    NowPlayType = PlayMode.Shuffled;
                    IconPlayType.Glyph = "\uE14B";
                    FlyoutPlayRollType.Text = "随机播放";
                    break;
                case PlayMode.Shuffled:
                    //变成单曲
                    IconPlayType.Glyph = "\uE1CC";
                    HyPlayList.ChangePlayMode(PlayMode.SinglePlay);
                    NowPlayType = PlayMode.SinglePlay;
                    FlyoutPlayRollType.Text = "单曲循环";
                    break;
                case PlayMode.SinglePlay:
                    //变成顺序
                    HyPlayList.ChangePlayMode(PlayMode.DefaultRoll);
                    NowPlayType = PlayMode.DefaultRoll;
                    IconPlayType.Glyph = "\uE169";
                    FlyoutPlayRollType.Text = "顺序播放";
                    break;
            }
            
        }
        else
        {
            await PersonalFM.DislikeAsync();
        }
    }

    private void BtnLike_OnClick(object sender, RoutedEventArgs e)
    {
        HyPlayList.LikeSong();
    }

    private void ImageContainer_OnTapped(object sender, RoutedEventArgs tappedRoutedEventArgs)
    {
        ButtonExpand_OnClick(sender, null);
    }

    private async void TbSingerName_OnTapped(object sender, RoutedEventArgs e)
    {
        try
        {
            if (HyPlayList.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            {
                if (HyPlayList.NowPlayingItem.PlayItem.Artist[0].Type == HyPlayItemType.Radio)
                {
                    Common.NavigatePage(typeof(Me), HyPlayList.NowPlayingItem.PlayItem.Artist[0].id);
                }
                else
                {
                    if (HyPlayList.NowPlayingItem.PlayItem.Artist.Count > 1)
                        await new ArtistSelectDialog(HyPlayList.NowPlayingItem.PlayItem.Artist).ShowAsync();
                    else
                        Common.NavigatePage(typeof(ArtistPage),
                            HyPlayList.NowPlayingItem.PlayItem.Artist[0].id);
                }

                //CollapseExpandedPlayer();
            }
        }
        catch
        {
        }
    }

    private void TbAlbumName_OnTapped(object sender, RoutedEventArgs e)
    {
        try
        {
            if (HyPlayList.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            {
                if (HyPlayList.NowPlayingItem.PlayItem.Artist[0].Type == HyPlayItemType.Radio)
                {
                    Common.NavigatePage(typeof(Me), HyPlayList.NowPlayingItem.PlayItem.Artist[0].id);
                }
                else
                {
                    if (HyPlayList.NowPlayingItem.PlayItem.Album.id != "0")
                        Common.NavigatePage(typeof(AlbumPage),
                            HyPlayList.NowPlayingItem.PlayItem.Album.id);
                }
            }
        }
        catch
        {
        }
    }

    private async void Btn_Sub_OnClick(object sender, RoutedEventArgs e)
    {
        if (HyPlayList.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            await new SongListSelect(HyPlayList.NowPlayingItem.PlayItem.Id).ShowAsync();
    }

    private void Btn_Down_OnClick(object sender, RoutedEventArgs e)
    {
        if (HyPlayList.NowPlayingItem.ItemType is HyPlayItemType.Netease or HyPlayItemType.Radio)
        {
            DownloadManager.AddDownload(HyPlayList.NowPlayingItem.ToNCSong());
        }
    }

    private async void Btn_Comment_OnClick(object sender, RoutedEventArgs e)
    {
        if (HyPlayList.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            Common.NavigatePage(typeof(Comments), "sg" + HyPlayList.NowPlayingItem.PlayItem.Id);
        else
            Common.NavigatePage(typeof(Comments), "fm" + HyPlayList.NowPlayingItem.PlayItem.Album.alias);
        if (Common.Setting.forceMemoryGarbage)
            Common.NavigatePage(typeof(BlankPage));
        await CollapseExpandedPlayer();
    }

    private DataTransferManager _sharing;
    private Windows.Foundation.TypedEventHandler<DataTransferManager, DataRequestedEventArgs> _shareHandler;

    private void CancelShare()
    {
        if (_sharing != null && _shareHandler != null) _sharing.DataRequested -= _shareHandler;
        _shareHandler = null;
        _sharing = null;
    }

    private void Btn_Share_OnClick(object sender, RoutedEventArgs e)
    {
        var current = HyPlayList.NowPlayingItem;
        var song = current?.PlayItem;
        if (current?.ItemType != HyPlayItemType.Netease || !MusicAtlasId.IsValid(song?.Id)) return;
        var account = Common.AccountVersion;
        var link = new Uri("https://music.163.com/#/song?id=" + song.Id);
        var name = song.Name ?? "";
        var artists = song.ArtistString;
        CancelShare();
        try
        {
            _sharing = DataTransferManager.GetForCurrentView();
            _shareHandler = (manager, args) =>
            {
                CancelShare();
                if (account != Common.AccountVersion)
                {
                    args.Request.FailWithDisplayText("账号已切换，请重新选择歌曲。");
                    return;
                }
                args.Request.Data.SetWebLink(link);
                args.Request.Data.Properties.Title = name;
                args.Request.Data.Properties.Description = artists;
            };
            _sharing.DataRequested += _shareHandler;
            DataTransferManager.ShowShareUI();
        }
        catch (Exception)
        {
            CancelShare();
            Common.AddToTeachingTipLists("暂时无法打开系统分享面板。");
        }
    }

    private async void ToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (Common.Setting.toastLyric)
        {
            Common.Setting.toastLyric = false;
            InitializeDesktopLyric();
            return;
        }

        if (Common.Setting.noUseHotLyric)
        {
            Common.Setting.toastLyric = true;
            InitializeDesktopLyric();
            return;
        }

        // 当前未打开歌词
        Bindings.Update();
        var uri = new Uri($"hot-lyric:///?from={Package.Current.Id.FamilyName}");
        if (await Launcher.QueryUriSupportAsync(uri, LaunchQuerySupportType.Uri,
                "306200B4771A6.217957860C1A5_mb3g82vhcggpy") != LaunchQuerySupportStatus.Available)
        {
            var dlg = new ContentDialog
            {
                Title = "关于桌面歌词",
                Content =
                    "目前 HyPlayer 已经适配「热词」，我们推荐使用「热词」来获得真正的桌面歌词体验。\r\n同时我们仍然保留了旧的 Toast 歌词\r\n如想使用 Toast 歌词请点击否。\r\n或者可以前往 Microsoft 商店安装 「热词」",
                CloseButtonText = "否",
                PrimaryButtonText = "安装 「热词」"
            };

            var res = await dlg.ShowAsync(ContentDialogPlacement.Popup);
            if (res == ContentDialogResult.Primary)
            {
                await Launcher.LaunchUriAsync(new Uri("ms-windows-store://pdp?productId=9MXFFHVQVBV9"));
                return;
            }

            Common.Setting.toastLyric = true;
            InitializeDesktopLyric();
            return;
        }

        try
        {
            if (!Common.Setting.progressInSMTC) Common.Setting.progressInSMTC = true;
            await Launcher.LaunchUriAsync(uri, new LauncherOptions
            {
                FallbackUri = new Uri("ms-windows-store://pdp?productId=9MXFFHVQVBV9")
            });
            Common.Setting.toastLyric = false;
            Bindings.Update();
        }
        catch
        {
        }
    }

    private void BtnPlayStateChange_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        //BtnPlayStateChange_OnClick(sender, e);
    }

    private void ImageContainer_Tapped(object sender, TappedRoutedEventArgs e)
    {
        ButtonExpand_OnClick(sender, e);
    }

    private void ButtonPlayList_OnClick(object sender, RoutedEventArgs e)
    {
        var current = HyPlayList.NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating &&
                      Common.Setting.displayShuffledList ? HyPlayList.ShufflingIndex : HyPlayList.NowPlaying;
        if (current >= 0 && current < PlayItems.Count) ListBoxPlayList.ScrollIntoView(PlayItems[current]);
    }

    private void ImageContainer_OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        AlbumImageHover.Visibility = Visibility.Visible;
    }

    private void ImageContainer_OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        AlbumImageHover.Visibility = Visibility.Collapsed;
    }

    private void FlyoutBtnVolume_OnClick(object sender, RoutedEventArgs e)
    {
        FlyoutBtnVolume.ContextFlyout?.ShowAt(BtnMore);
    }

    private void FlyoutBtnPlayList_OnClick(object sender, RoutedEventArgs e)
    {
        FlyoutBtnPlayList.ContextFlyout?.ShowAt(BtnMore);
        ButtonPlayList_OnClick(sender, e);
    }

    private async Task OnEnteringForeground()
    {
        RefreshSongList();
        LoadPlayingFile(HyPlayList.NowPlayingItem);
        await RefreshPlayBarCover(HyPlayList.NowPlayingHashCode, HyPlayList.CoverBuffer);
    }

    private void UserControl_Unloaded(object sender, RoutedEventArgs e)
    {
        if (!_eventsAttached) return;
        _eventsAttached = false;
        CancelShare();
        StopDesktopLyrics();
        HyPlayList.OnPlayItemChange -= LoadPlayingFile;
        HyPlayList.OnSelectionPreview -= LoadPlayingFile;
        HyPlayList.OnPlayPositionChange -= OnPlayPositionChange;
        HyPlayList.OnPlayListAddDone -= RefreshSongList;
        HyPlayList.OnSongRemoveAll -= HyPlayListOnOnSongRemoveAll;
        HyPlayList.OnSongLikeStatusChange -= HyPlayList_OnSongLikeStatusChange;
        HyPlayList.OnSongCoverChanged -= RefreshPlayBarCover;
        Common.OnEnterForegroundFromBackground -= OnEnteringForeground;
    }

    private async void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        if (_eventsAttached) return;
        _eventsAttached = true;
        Common.BarPlayBar = this;
        InitializedAni.Begin();
        PlayBarBackgroundFadeIn.Begin();
        HyPlayList.PlayerOutgoingVolume = (double)Common.Setting.Volume / 100;
        SliderAudioRate.Value = HyPlayList.PlayerOutgoingVolume * 100;
        HyPlayList.OnPlayItemChange += LoadPlayingFile;
        HyPlayList.OnPlayPositionChange += OnPlayPositionChange;
        //HyPlayList.OnPlayPositionChange += UpdateMSTC;
        HyPlayList.OnPlayListAddDone += RefreshSongList;
        HyPlayList.OnSongRemoveAll += HyPlayListOnOnSongRemoveAll;
        HyPlayList.OnSelectionPreview += LoadPlayingFile;
        HyPlayList.OnSongLikeStatusChange += HyPlayList_OnSongLikeStatusChange;
        HyPlayList.OnSongCoverChanged += RefreshPlayBarCover;
        Common.OnEnterForegroundFromBackground += OnEnteringForeground;
        if (_visualsInitialized)
        {
            if (Common.Setting.toastLyric) InitializeDesktopLyric();
            await OnEnteringForeground();
            return;
        }
        _visualsInitialized = true;
        if (Common.Setting.playbarButtonsTransparent)
        {
            BtnPlayRollType.Background = new SolidColorBrush(Colors.Transparent);
            BtnPreviousSong.Background = new SolidColorBrush(Colors.Transparent);
            BtnPlayStateChange.Background = new SolidColorBrush(Colors.Transparent);
            BtnNextSong.Background = new SolidColorBrush(Colors.Transparent);
            BtnLike.Background = new SolidColorBrush(Colors.Transparent);
        }

        if (Common.Setting.playButtonAccentColor)
        {
            BtnPlayStateChange.Background = Resources["SolidPlayButtonColor"] as Brush;
            PlayStateIcon.Foreground = Resources["SolidPlayButtonIconColor"] as Brush;
        }
        else if (PlayBarBackgroundAni.Children.Count > 2)
            PlayBarBackgroundAni.Children.RemoveAt(2);

        if (AnalyticsInfo.VersionInfo.DeviceFamily == "Windows.Xbox")
            ButtonDesktopLyrics.Visibility = Visibility.Collapsed;
        InitializeDesktopLyric();
        RefreshSongList();
        if (HyPlayList.NowPlayingItem?.PlayItem != null) LoadPlayingFile(HyPlayList.NowPlayingItem);
        Common.Logs.Add("Now PlaySource is " + HyPlayList.PlaySourceId);

        if (Common.isExpanded)
            Common.BarPlayBar.ShowExpandedPlayer();
        if (!Common.Setting.playbarBackgroundAcrylic)
            if (Common.Setting.hotlyricOnStartup)
                try
                {
                    var uri = new Uri($"hot-lyric:///?from={Package.Current.Id.FamilyName}");
                    if (await Launcher.QueryUriSupportAsync(uri, LaunchQuerySupportType.Uri,
                            "306200B4771A6.217957860C1A5_mb3g82vhcggpy") ==
                        LaunchQuerySupportStatus.Available)
                    {
                        await Launcher.LaunchUriAsync(uri);
                        Common.Setting.toastLyric = false;
                        Bindings.Update();
                        return;
                    }
                }
                catch
                {
                }

        if (Common.Setting.playbarBackgroundElay)
        {
            PointerEntered += (o, args) =>
            {
                if (Common.isExpanded && Common.Setting.playbarBackgroundElay)
                    GridThis.Background = BackgroundElayBrush;
            };
            PointerExited += (o, args) => { GridThis.Background = new SolidColorBrush(Colors.Transparent); };
        }

        /*
        verticalAnimation = new DoubleAnimation();

        verticalAnimation.From = 0;
        verticalAnimation.To = 0;
        verticalAnimation.SpeedRatio = 0.1;
        verticalAnimation.Duration = new Duration(TimeSpan.FromSeconds(4));
        verticalAnimation.AutoReverse = true;
        verticalAnimation.RepeatBehavior = RepeatBehavior.Forever;
        verticalAnimation.EnableDependentAnimation = true;

        TbSongNameScrollStoryBoard = new Storyboard();
        TbSongNameScrollStoryBoard.Children.Add(verticalAnimation);
        Storyboard.SetTarget(verticalAnimation, TbSongName);
        Storyboard.SetTargetProperty(verticalAnimation, "Horizontalofset");
        TbSongNameScrollStoryBoard.Begin();
        */
    }

    public async Task RefreshPlayBarCover(int hashCode, IBuffer coverStream)
    {
        if (coverStream == null || coverStream.Length == 0 || hashCode != HyPlayList.NowPlayingHashCode) return;
        await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(coverStream);
            stream.Seek(0);
            if (GridSongInfo.Visibility == Visibility.Visible && Opacity != 0)
            {
                try
                {
                    if (stream.Size != 0)
                    {
                        if (hashCode != HyPlayList.NowPlayingHashCode) return;
                        await AlbumImageSource.SetSourceAsync(stream);
                    }
                }
                catch
                {
                }
            }
        });
    }

    private void HyPlayList_OnSongLikeStatusChange(bool _ignored)
    {
        _ = Common.Invoke(() =>
        {
            if (!_eventsAttached) return;
            var current = HyPlayList.NowPlayingItem;
            ShowLike(current?.ItemType == HyPlayItemType.Netease && Common.LikedSongs.Contains(current.PlayItem?.Id));
        });
    }

    private void ShowLike(bool isLiked)
    {
        IconLiked.Foreground = isLiked
            ? new SolidColorBrush(Colors.Red)
            : new SolidColorBrush(Colors.Transparent);
        FlyoutLiked.Foreground = isLiked
            ? new SolidColorBrush(Colors.Red)
            : Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;
        IconLiked.Glyph = isLiked
            ? "\uE00B"
            : "\uE006";
        FlyoutLiked.Glyph = isLiked
            ? "\uE00B"
            : "\uE006";
    }

    private void SetABStartPointButton_Click(object sender, RoutedEventArgs e)
    {
        Common.Setting.ABStartPoint = HyPlayList.Player.PlaybackSession.Position;
    }

    private void SetABEndPointButton_Click(object sender, RoutedEventArgs e)
    {
        Common.Setting.ABEndPoint = HyPlayList.Player.PlaybackSession.Position;
    }

    private void ABRepeatStateButton_Click(object sender, RoutedEventArgs e)
    {
        Common.Setting.ABRepeatStatus = !Common.Setting.ABRepeatStatus;
    }

    private void SliderProgress_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        _slidingEventArgs = null;
        var value = TimeSpan.FromMilliseconds(SliderProgress.Value);
        if (Math.Abs((value - StartingTimeSpan).TotalMilliseconds) > 250d)
        {
            HyPlayList.Seek(value);
        }

        _isSliding = false;
    }

    private void SliderProgress_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
    {
        _isSliding = true;
        _slidingEventArgs = e;
    }

    private void SliderProgress_OnManipulationStarting(object sender, ManipulationStartingRoutedEventArgs e)
    {
        var value = TimeSpan.FromMilliseconds(SliderProgress.Value);
        StartingTimeSpan = value;
        HyPlayList.Seek(value);
    }

    private void CopySongDetailFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        DataPackage package = new DataPackage();
        switch ((sender as MenuFlyoutItem).Name)
        {
            case "CopySongNameFlyoutItem":
                if (TbSongName.Text == null) return;
                package.SetText(TbSongName.Text);
                break;
            case "CopySingerNameFlyoutItem":
                if (TbSingerName.Content == null) return;
                package.SetText(TbSingerName.Content.ToString());
                break;
            case "CopyAlbumNameFlyoutItem":
                if (TbAlbumName.Content == null) return;
                package.SetText(TbAlbumName.Content.ToString());
                break;
        }

        package.RequestedOperation = DataPackageOperation.Copy;
        Clipboard.SetContent(package);
    }

    private void BtnReverse_Click(object sender, RoutedEventArgs e)
    {
        HyPlayList.ReverseQueue();
    }
}
