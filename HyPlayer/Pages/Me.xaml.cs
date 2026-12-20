#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using HyPlayer.NeteaseApi.ApiContracts.User;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class Me : Page, IDisposable
{
    private readonly ObservableCollection<SimpleListItem> likedPlayList = new();
    private readonly ObservableCollection<SimpleListItem> myPlayList = new();
    private string uid = "";
    private bool disposedValue = false;
    private CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
    private CancellationToken _cancellationToken;
    private UserDisplay userDisplay;

    public Me()
    {
        InitializeComponent();
        _cancellationToken = _cancellationTokenSource.Token;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Dispose();
        base.OnNavigatedFrom(e);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var own = e.Parameter == null && Common.Logined;
        uid = own ? Common.PlaybackOwner : e.Parameter as string;
        ButtonLogout.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        userDisplay = new UserDisplay(own ? Common.LoginedUser : null);
        if (!MusicAtlasId.IsValid(uid)) return;
        _ = LoadUser();
        _ = LoadPlayList();
    }

    public async Task LoadUser()
    {
        var session = Common.AccountVersion;
        var user = uid;
        bool Current() => !disposedValue && !_cancellationToken.IsCancellationRequested &&
                          session == Common.AccountVersion && user == uid;
        try
        {
            if (!Current()) return;
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.UserDetailApi,
                new UserDetailRequest { UserId = user }, _cancellationToken);
            if (!Current()) return;
            if (response.IsError || response.Value?.Profile?.UserId != user) throw new InvalidOperationException();
            userDisplay = new UserDisplay(response.Value.Profile.MapToNcUser());
            Bindings.Update();
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("用户资料暂时无法加载，请稍后重试。");
        }
    }

    public async Task LoadPlayList()
    {
        if (disposedValue) return;
        var session = Common.AccountVersion;
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var user = uid;
            var rows = await Api.GetPlaylistsAsync(user, _cancellationToken);
            if (disposedValue || _cancellationToken.IsCancellationRequested || session != Common.AccountVersion || uid != user)
                return;
            var created = new System.Collections.Generic.List<SimpleListItem>();
            var saved = new System.Collections.Generic.List<SimpleListItem>();
            foreach (var row in rows)
            {
                var list = Api.RoleOf(user, row) is PlaylistDirectory.Role.Created or PlaylistDirectory.Role.Favorites
                    ? created : saved;
                list.Add(new SimpleListItem
                {
                    CoverLink = row.CoverUrl,
                    LineOne = row.Creator?.Nickname ?? "",
                    LineThree = $"播放量 {row.PlayCount}  ·  歌曲数 {row.TrackCount}",
                    LineTwo = row.Description,
                    Order = list.Count,
                    ResourceId = "pl" + row.Id,
                    Title = row.Name,
                    CanPlay = true
                });
            }
            myPlayList.Clear();
            likedPlayList.Clear();
            foreach (var row in created) myPlayList.Add(row);
            foreach (var row in saved) likedPlayList.Add(row);
        }
        catch (Exception)
        {
            if (!disposedValue && !_cancellationToken.IsCancellationRequested && session == Common.AccountVersion)
                Common.AddToTeachingTipLists("未能取得完整的用户歌单，请稍后重试。");
        }
    }

    private void Logout_OnClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue || !Common.Logined || uid != Common.PlaybackOwner) return;
        var cleared = Common.Setting.ForgetSession();
        Common.AdvanceAccount();
        Common.NeteaseAPI = Common.CreateSessionApi();
        Common.Logined = false;
        Common.LoginedUser = null;
        Common.NavigationHistory.Clear();
        try { HyPlayList.EndPlaybackSession(); }
        finally
        {
            var frame = Common.PageMain.MainFrame;
            frame.Navigate(typeof(BasePage));
            frame.BackStack.Clear();
            frame.ForwardStack.Clear();
            _ = ((App)Application.Current).InitializeJumpList();
        }
        if (!cleared) Common.AddToTeachingTipLists("本次已退出，未能清除本机登录记录，请检查存储空间。");
    }

    private async void BtnPlayClick(object sender, RoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(Me));
        if ((sender as Button)?.Tag is string source) await HyPlayList.PlaySourceAsync(source);
    }

    private void SongListItemClicked(object sender, TappedRoutedEventArgs e)
    {
        if (disposedValue) throw new ObjectDisposedException(nameof(Me));
        _ = Common.NavigatePageResource(((Grid)sender).Tag.ToString());
    }

    private void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            disposedValue = true;
            if (disposing)
            {
                _cancellationTokenSource.Cancel();
                UserAvatar.ProfilePicture = null;
                myPlayList.Clear();
                likedPlayList.Clear();
                _cancellationTokenSource.Dispose();
            }
        }
    }

    ~Me()
    {
        Dispose(disposing: false);
    }

    public void Dispose()
    {
        // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void RectangleImage_OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        Common.Setting.IsOldThemeEnabled = false;
        Common.AddToTeachingTipLists("已重置, 请重启");
    }
}
