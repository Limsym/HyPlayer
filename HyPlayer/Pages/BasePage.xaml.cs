#region

using HyPlayer.Classes;
using HyPlayer.Controls;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using Microsoft.UI.Xaml.Controls;
using QRCoder;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HyPlayer.NeteaseApi;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.Storage.Streams;
using Windows.System;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using HyPlayer.NeteaseApi.ApiContracts.Category;
using HyPlayer.NeteaseApi.ApiContracts.Login;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.NeteaseApi.ApiContracts.Recommend;
using HyPlayer.NeteaseApi.ApiContracts.User;
using NavigationView = Microsoft.UI.Xaml.Controls.NavigationView;
using NavigationViewBackButtonVisible = Microsoft.UI.Xaml.Controls.NavigationViewBackButtonVisible;
using NavigationViewBackRequestedEventArgs = Microsoft.UI.Xaml.Controls.NavigationViewBackRequestedEventArgs;
using NavigationViewDisplayMode = Microsoft.UI.Xaml.Controls.NavigationViewDisplayMode;
using NavigationViewDisplayModeChangedEventArgs = Microsoft.UI.Xaml.Controls.NavigationViewDisplayModeChangedEventArgs;
using NavigationViewItem = Microsoft.UI.Xaml.Controls.NavigationViewItem;
using NavigationViewItemInvokedEventArgs = Microsoft.UI.Xaml.Controls.NavigationViewItemInvokedEventArgs;
using NavigationViewPaneDisplayMode = Microsoft.UI.Xaml.Controls.NavigationViewPaneDisplayMode;
using NavigationViewSelectionChangedEventArgs = Microsoft.UI.Xaml.Controls.NavigationViewSelectionChangedEventArgs;

#endregion


// https://go.microsoft.com/fwlink/?LinkId=402352&clcid=0x804 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class BasePage : Page
{
    private readonly PlaybackRequests _directoryRequests = new();
    private long _directorySession = -1;
    private Task _loadingDirectory;
    private DirectoryAction _directoryAction;
    private bool _editingPlaylist;
    private long _directoryGeneration;

    private sealed class DirectoryAction
    {
        internal string Id, Name;
        internal long Session;
        internal PlaylistDirectory.Role Role;
        internal bool IsPrivate;
    }
    private string nowqrkey;
    private string _externalLogin;

    public BasePage()
    {
        InitializeComponent();
        Common.PageBase = this;
        DialogPreLoginHint.Closed += async (_, args) =>
        {
            if (Common.PageBase != this || Common.Logined) return;
            if (args.Result != ContentDialogResult.Primary)
            {
                if (NavMain.SelectedItem == NavItemLogin) NavMain.SelectedItem = NavItemBlank;
                return;
            }
            try { await DialogLogin.ShowAsync(); }
            catch (Exception) { Common.AddToTeachingTipLists("无法打开登录窗口，请稍后重试。"); }
        };
        DialogLogin.Opened += (_, __) =>
        {
            _loginOpen = true;
            CancelSignIn();
            InfoBarLoginHint.IsOpen = false;
            if (LoginMethods.SelectedIndex == 1) LoadQr(null, null);
        };
        DialogLogin.Closing += (_, __) =>
        {
            _loginOpen = false;
            CancelSignIn();
        };
        DialogLogin.Closed += (_, __) =>
        {
            var provider = _externalLogin;
            _externalLogin = null;
            if (Common.PageBase != this || Common.Logined) return;
            if (NavMain.SelectedItem == NavItemLogin) NavMain.SelectedItem = NavItemBlank;
            if (provider != null) BaseFrame.Navigate(typeof(ThirdPartyLogin), provider);
        };
        Common.GlobalTip = TheTeachingTip;
        HyPlayList.OnTimerTicked += RollTips;
        HyPlayList.OnTimerTicked += Common.ChangePlaybarVisibillity;
        if (HyPlayList.Player == null)
            HyPlayList.InitializeHyPlaylist();
        HyPlayList.OnPlayItemChange += OnChangePlayItem;
        HyPlayList.OnSelectionPreview += OnChangePlayItem;
        HyPlayList.OnSongCoverChanged += HyPlayList_OnSongCoverChanged;
        if (AnalyticsInfo.VersionInfo.DeviceFamily == "Windows.Desktop" && Common.Setting.EnableTitleBarImmerse)
        {
            CoreApplication.GetCurrentView().TitleBar.ExtendViewIntoTitleBar = true;
            Window.Current.SetTitleBar(AppTitleBar);
        }
        else if (AnalyticsInfo.VersionInfo.DeviceFamily == "Windows.Xbox")
        {
            var result = ApplicationViewScaling.TrySetDisableLayoutScaling(true);
            ApplicationView.GetForCurrentView().SetDesiredBoundsMode(ApplicationViewBoundsMode.UseCoreWindow);
        }

        ApplicationView.TerminateAppOnFinalViewClose = false;
        Common.BaseFrame = BaseFrame;
        BaseFrame.IsNavigationStackEnabled = !Common.Setting.forceMemoryGarbage;
        Window.Current.CoreWindow.KeyDown += CoreWindow_KeyDown;
        Window.Current.CoreWindow.PointerPressed += CoreWindow_PointerPressed;
        // Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += Dispatcher_AcceleratorKeyActivated;
    }

    private static void RollTips() => Common.RollTeachingTip();

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _directoryRequests.Invalidate();
        _directoryAction = null;
        _externalLogin = null;
        _loginOpen = false;
        CancelSignIn();
        _hints.Clear();
        HyPlayList.OnTimerTicked -= RollTips;
        HyPlayList.OnTimerTicked -= Common.ChangePlaybarVisibillity;
        HyPlayList.OnPlayItemChange -= OnChangePlayItem;
        HyPlayList.OnSelectionPreview -= OnChangePlayItem;
        HyPlayList.OnSongCoverChanged -= HyPlayList_OnSongCoverChanged;
        HyPlayList.OnMediaEnd -= Scrobble;
        Window.Current.CoreWindow.KeyDown -= CoreWindow_KeyDown;
        Window.Current.CoreWindow.PointerPressed -= CoreWindow_PointerPressed;
        base.OnNavigatedFrom(e);
    }

    private async Task HyPlayList_OnSongCoverChanged(int hashCode, IBuffer coverStream)
    {
        await RefreshNavItemCover(hashCode, coverStream);
    }

    /*
    private void Dispatcher_AcceleratorKeyActivated(CoreDispatcher sender, AcceleratorKeyEventArgs args)
    {
        if(args.EventType== CoreAcceleratorKeyEventType.KeyDown)
        {
            if (Window.Current.CoreWindow.GetKeyState(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))//判断ctrl是否按下
            {
                switch(args.VirtualKey)
                {
                    case VirtualKey.P:
                        {

                            if(HyPlayList.Player.PlaybackSession.PlaybackState==Windows.Media.Playback.MediaPlaybackState.Playing)
                                HyPlayList.Player.Pause();
                            else HyPlayList.Player.Play();
                            break;
                        }
                    case VirtualKey.Left:
                        {
                            HyPlayList.SongMovePrevious();
                            break;
                        }
                    case VirtualKey.Right:
                        {

                            HyPlayList.SongMoveNext();
                            break;
                        }
                    case VirtualKey.M:
                        {
                            _ = ApplicationView.GetForCurrentView().TryEnterViewModeAsync(ApplicationViewMode.CompactOverlay);
                            Common.PageMain.ExpandedPlayer.Navigate(typeof(CompactPlayerPage));
                            break;
                        }
                }
            }
            else if(args.VirtualKey==VirtualKey.Space)
            {
                if (HyPlayList.Player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
                    HyPlayList.Player.Pause();
                else HyPlayList.Player.Play();
            }
        }
        args.Handled = true;
    }
    */
    private async void CoreWindow_PointerPressed(CoreWindow sender, PointerEventArgs args)
    {
        if (args.CurrentPoint.Properties.IsXButton1Pressed)
            if (Common.isExpanded)
                await Common.BarPlayBar.CollapseExpandedPlayer();
            else
                Common.NavigateBack();
    }

    private async void CoreWindow_KeyDown(CoreWindow sender, KeyEventArgs args)
    {
        if (args.VirtualKey == VirtualKey.GamepadB)
        {
            if (Common.isExpanded)
                await Common.BarPlayBar.CollapseExpandedPlayer();
            else
                Common.NavigateBack();
            args.Handled = true;
        }

        if (args.VirtualKey == VirtualKey.GamepadY)
            await HyPlayList.SongFadeRequest(HyPlayList.CanPause ? HyPlayList.SongFadeEffectType.PauseFadeOut :
                HyPlayList.SongFadeEffectType.PlayFadeIn);

        if (args.VirtualKey == VirtualKey.Escape)
            if (Common.isExpanded)
                await Common.BarPlayBar.CollapseExpandedPlayer();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (!Common.Setting.DisablePopUp)
        {
            var dialog = new ContentDialog();
            dialog.Title = "重要提示";
            dialog.Content = "本软件仅供学习交流使用，下载后请在 24 小时内删除。\r\n请勿使用此软件登录网易云音乐或进行违反网易云音乐用户协议的行为";
            dialog.CloseButtonText = "我已知晓";
            dialog.PrimaryButtonText = "退出软件";
            dialog.IsPrimaryButtonEnabled = true;
            dialog.CloseButtonStyle = (Style)App.Current.Resources["AccentButtonStyle"];
            dialog.PrimaryButtonClick += (_, _) => _ = ApplicationView.GetForCurrentView().TryConsolidateAsync();
            _ = dialog.ShowAsync();
        }

        // 不要阻塞页面加载
        _ = UpdateManager.PopupVersionCheck(true);
        // Fire and Forget
        _ = LoadLoginData();
    }

    private readonly PlaybackRequests _signIn = new();
    private bool _loginOpen;

    private bool Active(PlaybackRequests.Request attempt, long session) =>
        Common.PageBase == this && session == Common.AccountVersion &&
        !attempt.Token.IsCancellationRequested && attempt.Version == _signIn.Version;

    private void CancelSignIn()
    {
        _signIn.Invalidate();
        nowqrkey = null;
        TextBoxPassword.Password = "";
        QrContainer.Source = null;
        DialogLogin.PrimaryButtonText = "登录";
        DialogLogin.IsPrimaryButtonEnabled = LoginMethods.SelectedIndex != 1;
    }

    private async Task LoadLoginData()
    {
        var session = Common.AccountVersion;
        var attempt = _signIn.Begin();
        var tried = false;
        try
        {
            var api = Common.CreateSessionApi(true);
            tried = Common.Setting.RestoreSession(api);
            if (tried) await ConfirmAsync(api, attempt, session, () => true, true);
        }
        catch (Exception) { tried = true; }
        if (Active(attempt, session))
        {
            _signIn.Finish(attempt);
            if (tried) Common.AddToTeachingTipLists("暂时无法确认账号，仍可使用本地音乐。");
            if (BaseFrame.Content == null) Common.NavigatePage(typeof(Welcome));
            await HyPlayList.RestorePlaybackAsync();
        }
        if (Common.PageBase != this) return;
        try { LastFMManager.InitializeLastFMManager(); }
        catch (Exception) { Common.AddToTeachingTipLists("Last.fm 暂时不可用。"); }
    }

    internal async void OpenLogin()
    {
        if (Common.PageBase != this || Common.Logined || _loginOpen) return;
        _signIn.Invalidate();
        try { await DialogPreLoginHint.ShowAsync(); }
        catch (Exception) { Common.AddToTeachingTipLists("请先关闭当前对话框。"); }
    }

    private void LoginHint(string text)
    {
        InfoBarLoginHint.IsOpen = true;
        InfoBarLoginHint.Severity = InfoBarSeverity.Warning;
        InfoBarLoginHint.Title = text;
        InfoBarLoginHint.Message = "";
    }

    private async void ButtonLogin_OnClick(object sender, ContentDialogButtonClickEventArgs args)
    {
        // Keep the dialog open for retries. Enter and the primary button share one attempt.
        if (args != null) args.Cancel = true;
        if (!_loginOpen || !DialogLogin.IsPrimaryButtonEnabled || LoginMethods.SelectedIndex != 0) return;
        if (!AccountSession.TryAddress(TextBoxAccount.Text, out var address, out var country, out var byPhone))
        {
            LoginHint("请输入手机号或邮箱。国际号码请在区号后加空格。");
            return;
        }
        if (string.IsNullOrWhiteSpace(TextBoxPassword.Password))
        {
            LoginHint("请输入密码。");
            return;
        }

        DialogLogin.IsPrimaryButtonEnabled = false;
        DialogLogin.PrimaryButtonText = "登录中…";
        var session = Common.AccountVersion;
        var attempt = _signIn.Begin();
        bool Current() => _loginOpen && LoginMethods.SelectedIndex == 0 && Active(attempt, session);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var api = Common.CreateSessionApi();
            var result = byPhone
                ? await api.RequestAsync(NeteaseApis.LoginCellphoneApi, new LoginCellphoneRequest
                {
                    Cellphone = address, CountryCode = country ?? "86", Password = TextBoxPassword.Password
                }, timeout.Token)
                : await api.RequestAsync(NeteaseApis.LoginEmailApi, new LoginEmailRequest
                {
                    Email = address, Password = TextBoxPassword.Password
                }, timeout.Token);
            if (!Current()) return;
            timeout.Token.ThrowIfCancellationRequested();
            if (result.IsError || result.Value?.Code != 200)
            {
                LoginHint("登录未成功，请检查账号或改用扫码登录。");
                return;
            }
            if (!await ConfirmAsync(api, attempt, session, Current) && Current())
                LoginHint("暂时无法确认账号，请重新登录。");
        }
        catch (Exception)
        {
            if (Current()) LoginHint("登录未完成，请检查网络后重试。");
        }
        finally
        {
            if (Current())
            {
                _signIn.Finish(attempt);
                DialogLogin.IsPrimaryButtonEnabled = true;
                DialogLogin.PrimaryButtonText = "登录";
                TextBoxPassword.Password = "";
            }
        }
    }

    private void ButtonCloseLoginForm_Click(object sender, ContentDialogButtonClickEventArgs args) => CancelSignIn();

    private void NavViewBack() => Common.NavigateBack();

    internal async Task<bool> ConfirmExternalAsync(NeteaseCloudMusicApiHandler candidate, Func<bool> stillVisible)
    {
        if (!stillVisible() || Common.PageBase != this || Common.Logined) return false;
        var session = Common.AccountVersion;
        var attempt = _signIn.Begin();
        try { return await ConfirmAsync(candidate, attempt, session, stillVisible); }
        finally { _signIn.Finish(attempt); }
    }

    private async Task<bool> ConfirmAsync(NeteaseCloudMusicApiHandler api, PlaybackRequests.Request attempt,
        long session, Func<bool> stillVisible, bool startup = false)
    {
        var initial = BaseFrame.Content;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(startup ? 10 : 18));
        var result = await api.RequestAsync(NeteaseApis.LoginStatusApi, timeout.Token);
        if (timeout.IsCancellationRequested || !stillVisible() || !Active(attempt, session) || result.IsError)
            return false;
        var status = result.Value;
        var account = status?.Account;
        if (account == null || !AccountSession.AcceptIdentity(status.Code, account.AnonymousUser,
                account.Id, status.Profile?.UserId)) return false;
        var profile = status.Profile?.MapToNcUser() ?? new NCUser();
        profile.id = account.Id;
        if (string.IsNullOrWhiteSpace(profile.name)) profile.name = "我的音乐";
        if (!Uri.TryCreate(profile.avatar, UriKind.Absolute, out var avatar) ||
            (avatar.Scheme != Uri.UriSchemeHttps && avatar.Scheme != Uri.UriSchemeHttp))
            avatar = new Uri("ms-appx:///Assets/icon.png");
        profile.avatar = avatar.AbsoluteUri;

        _signIn.Finish(attempt);
        if (Common.PlaybackOwner != account.Id)
        {
            HyPlayList.EndPlaybackSession();
            Common.NavigationHistory.Clear();
            BaseFrame.BackStack.Clear();
            BaseFrame.ForwardStack.Clear();
        }
        Common.AdvanceAccount();
        Common.NeteaseAPI = api;
        Common.LoginedUser = profile;
        Common.Logined = true;
        _hints.Clear();
        if (Common.BaseFrame?.Content is Search search) search.OnAccountChanged();
        if ((!startup || api.Option.Cookies.Count > 0) && !Common.Setting.RememberSession(api))
            Common.AddToTeachingTipLists("已登录，但会话未能保存。下次启动时需要重新登录。");
        NavItemLogin.Content = profile.name;
        NavItemLogin.Icon = new BitmapIcon { UriSource = avatar, ShowAsMonochrome = false };
        if (_loginOpen) DialogLogin.Hide();
        _ = LoadMyLikelist();
        _ = LoadSongList();
        HyPlayList.OnMediaEnd -= Scrobble;
        HyPlayList.OnMediaEnd += Scrobble;
        HyPlayList.LoginDoneCall();
        _ = HyPlayList.RestorePlaybackAsync();
        _ = ((App)Application.Current).InitializeJumpList();
        // A slow automatic login must leave a page the user already opened in place.
        if (!startup || initial == null && BaseFrame.Content == null)
        {
            if (NavMain.SelectedItem == NavItemLogin) Common.NavigatePage(typeof(Me));
            else NavMain.SelectedItem = NavItemLogin;
        }
        return true;
    }

    public async void Scrobble(HyPlayItem item)
    {
        // 播放数据记录
        if (!Common.Logined || Common.PageBase != this || item?.ItemType != HyPlayItemType.Netease) return;
        try
        {
            await LastFMManager.ScrobbleAsync(item);
        }
        catch (Exception ex)
        {
            Common.AddToTeachingTipLists("记录上传至Last.FM时发生错误", ex.Message);
        }
    }

    internal static async Task LoadMyLikelist()
    {
        var session = Common.AccountVersion;
        var owner = Common.PlaybackOwner;
        if (owner == "guest" || !Common.LikedSongs.BeginLoad(session)) return;
        try
        {
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.LikelistApi, new LikelistRequest { Uid = owner });
            if (session != Common.AccountVersion || owner != Common.PlaybackOwner) return;
            if (response.IsError || !Common.LikedSongs.FinishLoad(session, response.Value?.TrackIds))
            {
                Common.AddToTeachingTipLists("获取喜欢列表失败", "可稍后点击红心重试。");
                return;
            }
            HyPlayList.RefreshLike();
        }
        catch (Exception)
        {
            if (session == Common.AccountVersion) Common.AddToTeachingTipLists("喜欢列表暂时无法加载，请稍后重试。");
        }
        finally { Common.LikedSongs.FinishLoad(session, null); }
    }

    public Task LoadSongList() => RefreshDirectory(false);

    private Task RefreshDirectory(bool refresh)
    {
        var session = Common.AccountVersion;
        if (!refresh && _directorySession == session && _loadingDirectory?.IsCompleted == false)
            return _loadingDirectory;
        _directorySession = session;
        return _loadingDirectory = ReadDirectory(session);
    }

    private async Task ReadDirectory(long session)
    {
        var account = Common.PlaybackOwner;
        if (!MusicAtlasId.IsValid(account)) return;
        var request = _directoryRequests.Begin();
        bool Current() => !request.Token.IsCancellationRequested && Common.PageBase == this &&
                          session == Common.AccountVersion && account == Common.PlaybackOwner;
        try
        {
            var rows = await Api.GetPlaylistsAsync(account, request.Token);
            if (!Current()) return;
            var generation = _directoryGeneration + 1;
            var mine = new List<NCPlayList>();
            var created = new List<NavigationViewItem>();
            var saved = new List<NavigationViewItem>();
            var favorite = PlaylistDirectory.FavoriteId(rows
                .Where(x => Api.RoleOf(account, x) == PlaylistDirectory.Role.Favorites).Select(x => x.Id));
            foreach (var row in rows)
            {
                var role = Api.RoleOf(account, row);
                var owned = role is PlaylistDirectory.Role.Created or PlaylistDirectory.Role.Favorites;
                if (owned) mine.Add(row.MapToNCPlayList());
                if (row.Id == favorite) continue;
                var item = new NavigationViewItem
                {
                    Icon = new FontIcon { Glyph = row.Privacy == 0 || !owned ? "\uE142" : "\uE72E" },
                    Content = row.Name ?? "未命名歌单",
                    Tag = "Playlist" + row.Id,
                    IsRightTapEnabled = role is PlaylistDirectory.Role.Created or PlaylistDirectory.Role.Saved
                };
                if (owned && row.Privacy == 0)
                    item.Icon.Foreground = new SolidColorBrush(Color.FromArgb(255, 211, 39, 100));
                if (item.IsRightTapEnabled)
                {
                    item.RightTapped += (sender, args) =>
                    {
                        if (_editingPlaylist || Common.PageBase != this || session != Common.AccountVersion ||
                            generation != _directoryGeneration) return;
                        _directoryAction = new DirectoryAction
                        {
                            Id = row.Id, Name = row.Name ?? "未命名歌单", Session = session,
                            Role = role, IsPrivate = row.Privacy != 0
                        };
                        ItemPublicPlayList.Visibility = owned && row.Privacy != 0 ? Visibility.Visible : Visibility.Collapsed;
                        ItemDelPlayList.Text = owned ? "删除此歌单" : "取消收藏";
                        PlaylistFlyout.ShowAt((FrameworkElement)sender);
                        args.Handled = true;
                    };
                }
                (owned ? created : saved).Add(item);
            }
            if (!Current()) return;
            _directoryGeneration = generation;
            _directoryAction = null;
            Common.MySongLists.Clear();
            Common.MySongLists.AddRange(mine);
            Common.LikedPlaylistId = favorite;
            NavItemsLikeList.MenuItems.Clear();
            NavItemsMyList.MenuItems.Clear();
            foreach (var item in created) NavItemsMyList.MenuItems.Add(item);
            foreach (var item in saved) NavItemsLikeList.MenuItems.Add(item);
            NavItemsLikeList.Visibility = NavItemsAddPlaylist.Visibility = NavItemsMyList.Visibility = Visibility.Visible;
            NavItemsMyLovedPlaylist.Visibility = favorite != null ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("歌单目录未能完整加载，请稍后刷新。");
        }
        finally { _directoryRequests.Finish(request); }
    }

    private async void NavMain_OnSelectionChanged(NavigationView sender,
                                                  NavigationViewSelectionChangedEventArgs args)
    {
        if (Common.NavigatingBack) return;
        var nowitem = sender.SelectedItem as NavigationViewItem;
        if (Common.NavigationHistory.Count > 1)
            NavMain.IsBackEnabled = true;
        if (nowitem?.Tag is null) return;

        if (nowitem.Tag.ToString() == "PageMe" && !Common.Logined)
        {
            OpenLogin();
            return;
        }

        if (nowitem.Tag.ToString() == "MusicCloud") Common.NavigatePage(typeof(MusicCloudPage));

        if (nowitem.Tag.ToString() == "DailyRcmd")
            Common.NavigatePage(typeof(SongListDetail), new NCPlayList
            {
                cover = "ms-appx:/Assets/icon.png",
                creater = new NCUser
                {
                    avatar =
                                                                              "https://p1.music.126.net/KxePid7qTvt6V2iYVy-rYQ==/109951165050882728.jpg",
                    id = "1",
                    name = "网易云音乐",
                    signature = "网易云音乐官方账号 "
                },
                plid = "-666",
                subscribed = false,
                name = "每日歌曲推荐",
                desc = "根据你的口味生成，每天6:00更新"
            });

        if (nowitem.Tag.ToString() == "SonglistMyLike")
        {
            await Common.OpenLikedSongsAsync();
            return;
        }

        if (nowitem.Tag.ToString().StartsWith("Playlist"))
            Common.NavigatePage(typeof(SongListDetail), nowitem.Tag.ToString().Substring(8),
                                new EntranceNavigationTransitionInfo());

        switch (nowitem.Tag.ToString())
        {
            case "PageMe":
                Common.NavigatePage(typeof(Me), null, new EntranceNavigationTransitionInfo());
                break;
            case "PageSearch":
                Common.NavigatePage(typeof(Search), null, new EntranceNavigationTransitionInfo());
                break;
            case "PageHome":
                Common.NavigatePage(typeof(Home), null, new EntranceNavigationTransitionInfo());
                break;
            case "PageSettings":
                Common.NavigatePage(typeof(Settings), null, new EntranceNavigationTransitionInfo());
                break;
            case "PageLocal":
                Common.NavigatePage(typeof(LocalMusicPage), null, new EntranceNavigationTransitionInfo());
                break;
            case "PageHistory":
                Common.NavigatePage(typeof(History), null, new EntranceNavigationTransitionInfo());
                break;
            case "PageFavorite":
                Common.NavigatePage(typeof(PageFavorite), null, new EntranceNavigationTransitionInfo());
                break;
        }
    }

    // Invoked events of not-for-navigation items can be handled separately.
    // Meanwhile we set "SelectsOnInvoked" property of these items "False" to avoid the navigation pane indicator being set to them.
    private async void NavMain_ItemInvoked(NavigationView sender,
                                           NavigationViewItemInvokedEventArgs args)
    {
        var invokedItemTag = (args.InvokedItemContainer as NavigationViewItem)?.Tag?.ToString();
        if (invokedItemTag is null || invokedItemTag == string.Empty) return;
        switch (invokedItemTag)
        {
            case "SonglistCreate":
                {
                    await new CreateSonglistDialog().ShowAsync();
                    break;
                }
            case "PersonalFM":
                {
                    PersonalFM.InitPersonalFM();
                    break;
                }
            case "HeartBeat":
                _ = LoadHeartBeat();
                break;
        }
    }

    private async Task LoadHeartBeat()
    {
        await Api.EnterIntelligencePlay();
    }

    private void OnNavigateBack(NavigationView sender, NavigationViewBackRequestedEventArgs args)
    {
        try
        {
            NavViewBack();
        }
        catch (Exception)
        {
            //ignore
        }
    }

    private void TextBoxAccount_OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) TextBoxPassword.Focus(FocusState.Keyboard);
    }

    private void TextBoxPassword_OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) ButtonLogin_OnClick(null, null);
    }

    private void Pivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loginOpen) return;
        CancelSignIn();
        InfoBarLoginHint.IsOpen = false;
        if (LoginMethods.SelectedIndex == 1) LoadQr(null, null);
    }

    private async void LoadQr(object sender, TappedRoutedEventArgs e)
    {
        if (e != null) e.Handled = true;
        if (!_loginOpen || LoginMethods.SelectedIndex != 1) return;
        var attempt = _signIn.Begin();
        var session = Common.AccountVersion;
        bool Current() => _loginOpen && LoginMethods.SelectedIndex == 1 && !Common.Logined && Active(attempt, session);
        try
        {
            while (Current())
            {
                var api = Common.CreateSessionApi();
                InfoBarLoginHint.IsOpen = true;
                InfoBarLoginHint.Severity = InfoBarSeverity.Informational;
                InfoBarLoginHint.Title = "正在获取二维码…";
                InfoBarLoginHint.Message = "";
                QrContainer.Source = null;
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
                lifetime.CancelAfter(TimeSpan.FromMinutes(3));
                var key = await api.RequestAsync(NeteaseApis.LoginQrCodeUnikeyApi,
                    new LoginQrCodeUnikeyRequest(), lifetime.Token);
                if (!Current()) return;
                if (key.IsError || string.IsNullOrEmpty(key.Value?.Unikey)) throw new InvalidOperationException();
                nowqrkey = key.Value.Unikey;
                await ReFreshQr(nowqrkey);
                while (Current() && nowqrkey == key.Value.Unikey)
                {
                    var response = await api.RequestAsync(NeteaseApis.LoginQrCodeCheckApi,
                        new LoginQrCodeCheckRequest { Unikey = nowqrkey }, lifetime.Token);
                    if (!Current()) return;
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (response.IsError || response.Value == null) throw new InvalidOperationException();
                    var code = response.Value.Code;
                    if (code == 800) break;
                    if (code == 803)
                    {
                        InfoBarLoginHint.Title = "正在确认账号…";
                        if (!await ConfirmAsync(api, attempt, session, Current) && Current())
                            LoginHint("未能确认账号，请点击二维码重试。");
                        return;
                    }
                    if (code != 801 && code != 802) throw new InvalidOperationException();
                    InfoBarLoginHint.Title = code == 802 ? "请在手机上授权登录" : "请扫描上方二维码登录";
                    await Task.Delay(2000, lifetime.Token);
                }
                if (Current()) await Task.Delay(1000, attempt.Token);
            }
        }
        catch (Exception)
        {
            if (Current()) LoginHint("二维码暂时不可用，请点击刷新。");
        }
        finally { _signIn.Finish(attempt); }
    }

    private async Task ReFreshQr(string key)
    {
        var QrUri = new Uri("https://music.163.com/login?codekey=" + key);
        var img = new BitmapImage();

        var qrGenerator = new QRCodeGenerator();
        var qrData = qrGenerator.CreateQrCode(QrUri.ToString(), QRCodeGenerator.ECCLevel.M);
        var qrCode = new BitmapByteQRCode(qrData);
        var qrImage = qrCode.GetGraphic(20);
        using (var stream = new InMemoryRandomAccessStream())
        {
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(qrImage);
                await writer.StoreAsync();
            }

            await img.SetSourceAsync(stream);
            if (key != nowqrkey || Common.PageBase != this) return;
            QrContainer.Source = img;
        }

        InfoBarLoginHint.Title = "请扫描上方二维码登录";
    }

    private void ThirdPartyLogin_Click(object sender, RoutedEventArgs e)
    {
        if (!_loginOpen || (sender as Button)?.Tag is not string provider) return;
        _externalLogin = provider;
        CancelSignIn();
        DialogLogin.Hide();
    }

    private void NavigationViewItem_Tapped(object sender, TappedRoutedEventArgs tappedRoutedEventArgs)
    {
        NavMain.SelectedItem = sender;
    }


    private readonly SearchHints _hints = new();

    private void AutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _hints.Clear();
        sender.ItemsSource = null;
        var term = (args.ChosenSuggestion as string ?? args.QueryText)?.Trim();
        if (!string.IsNullOrEmpty(term))
            Common.NavigatePage(typeof(Search), term, new EntranceNavigationTransitionInfo());
    }

    private void SearchAutoSuggestBox_OnSuggestionChosen(AutoSuggestBox sender,
                                                         AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        _hints.Clear();
        if (args.SelectedItem is string selected) sender.Text = selected;
    }


    private void BtnScaleQrCode_Click(object sender, RoutedEventArgs e)
    {
        DialogLogin.Width = 550;
        DialogLogin.Height = Window.Current.Bounds.Height;
        QrContainer.Height = 500;
        QrContainer.Width = QrContainer.Height;
    }

    private void NavMain_DisplayModeChanged(NavigationView sender,
                                            NavigationViewDisplayModeChangedEventArgs args)
    {
        const int topIndent = 16;
        const int expandedIndent = 48;
        var minimalIndent = 104;
        if (NavMain.IsBackButtonVisible.Equals(NavigationViewBackButtonVisible
                                                   .Collapsed))
            minimalIndent = 48;

        var currMargin = AppTitleBar.Margin;
        if (sender.PaneDisplayMode == NavigationViewPaneDisplayMode.Top)
            AppTitleBar.Margin = new Thickness(topIndent, currMargin.Top, currMargin.Right, currMargin.Bottom);
        else if (sender.DisplayMode == NavigationViewDisplayMode.Minimal)
            AppTitleBar.Margin = new Thickness(minimalIndent, currMargin.Top, currMargin.Right, currMargin.Bottom);
        else
            AppTitleBar.Margin = new Thickness(expandedIndent, currMargin.Top, currMargin.Right, currMargin.Bottom);
    }

    private async void ItemPublicPlayList_Click(object sender, RoutedEventArgs e) => await EditDirectory(true);
    private async void ItemDelPlayList_Click(object sender, RoutedEventArgs e) => await EditDirectory(false);

    private async Task EditDirectory(bool requestPublic)
    {
        var action = _directoryAction;
        if (action == null || _editingPlaylist || !MusicAtlasId.IsValid(action.Id) ||
            action.Session != Common.AccountVersion || action.Id == Common.LikedPlaylistId) return;
        var command = PlaylistDirectory.ActionFor(action.Role, requestPublic, action.IsPrivate);
        if (command == PlaylistDirectory.Command.None) return;
        var title = command == PlaylistDirectory.Command.MakePublic ? "公开歌单" :
            command == PlaylistDirectory.Command.Delete ? "删除歌单" : "取消收藏";
        bool Current() => action.Session == Common.AccountVersion && ReferenceEquals(action, _directoryAction) &&
                          Common.PageBase == this;
        _editingPlaylist = true;
        try
        {
            var confirm = new ContentDialog
            {
                Title = title,
                Content = $"确定要{title}《{action.Name}》吗？",
                PrimaryButtonText = title,
                CloseButtonText = "返回",
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || !Current()) return;
            bool success;
            if (command == PlaylistDirectory.Command.MakePublic)
            {
                var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaylistPrivacyApi,
                    new PlaylistPrivacyRequest { Id = action.Id });
                success = response.IsSuccess && response.Value?.Code == 200;
            }
            else if (command == PlaylistDirectory.Command.Delete)
            {
                var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaylistDeleteApi,
                    new PlaylistDeleteRequest { Id = action.Id });
                success = response.IsSuccess && response.Value?.Code == 200;
            }
            else
            {
                var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaylistSubscribeApi,
                    new PlaylistSubscribeRequest { PlaylistId = action.Id, IsSubscribe = false });
                success = response.IsSuccess && response.Value?.Code == 200;
            }
            if (!Current()) return;
            if (!success) Common.AddToTeachingTipLists(title + "失败，请稍后重试。");
            else
            {
                Common.AddToTeachingTipLists(title + "成功。");
                await RefreshDirectory(true);
            }
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists(title + "结果未确认，请刷新目录。");
        }
        finally { _editingPlaylist = false; }
    }

    private void TheTeachingTip_OnCloseButtonClick(TeachingTip sender, object args)
    {
        Common.TeachingTipList.Clear();
    }


    private void SearchAutoSuggestBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _hints.Clear();
        ((AutoSuggestBox)sender).ItemsSource = null;
    }

    private async void SearchAutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) =>
        await Search.UpdateHintsAsync(sender, args, _hints);

    private Visibility SetVisiblePreview(int updateSource)
    {
        return updateSource == 2 ? Visibility.Visible : Visibility.Collapsed; //Canary更新就设置预览显示
    }

    private void OnChangePlayItem(HyPlayItem item)
    {
        _ = Common.Invoke(() =>
        {
            if (item?.PlayItem == null)
            {
                if (HyPlayList.NowPlayingItem?.PlayItem != null) return;
                NavItemSongName.Text = "";
                NavItemArtist.Text = "";
                NavItemImageSource.UriSource = new Uri("ms-appx:///Assets/icon.png");
            }
            else
            {
                if (!ReferenceEquals(item, HyPlayList.NowPlayingItem)) return;
                if (HyPlayList.CoverBuffer == null) NavItemImageSource.UriSource = new Uri("ms-appx:///Assets/icon.png");
                NavItemSongName.Text = item.PlayItem.Name;
                NavItemArtist.Text = item.PlayItem.ArtistString;
            }
        });
    }

    public async Task RefreshNavItemCover(int hashCode, IBuffer coverStream)
    {
        if (coverStream == null || coverStream.Length == 0 || hashCode != HyPlayList.NowPlayingHashCode) return;
        await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(coverStream);
            stream.Seek(0);
            if (NavItemBlank.Opacity != 0 && !Common.isExpanded && !Common.Setting.noImage && stream.Size != 0)
            {
                try
                {
                    if (hashCode != HyPlayList.NowPlayingHashCode) return;
                    await NavItemImageSource.SetSourceAsync(stream);
                }
                catch
                {
                }
            }
        });
    }

    public async Task RefreshNavItemCover(double collapseTime, int hashCode, IRandomAccessStream coverStream)
    {
        await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
        {
            using var stream = coverStream.CloneStream();
            var time = TimeSpan.FromSeconds(collapseTime + 0.25);
            await Task.Delay(time);
            if (NavItemBlank.Opacity != 0 && !Common.isExpanded && !Common.Setting.noImage && stream.Size != 0)
            {
                try
                {
                    if (hashCode != HyPlayList.NowPlayingHashCode) return;
                    await NavItemImageSource.SetSourceAsync(stream);
                }
                catch
                {
                }
            }
        });
    }

    private async void BaseFrame_Navigated(object sender, NavigationEventArgs e)
    {
        await Task.Delay(1000);
        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    NavMain.SelectionChanged -= NavMain_OnSelectionChanged;
                    Bindings.Update();
                    NavMain.SelectionChanged += NavMain_OnSelectionChanged;
                }
                catch
                {
                    // ignored
                }
            }
        );
    }

}