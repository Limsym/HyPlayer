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
using Windows.UI.Xaml.Navigation;

namespace HyPlayer.Pages;

public sealed partial class Home : Page, IDisposable
{
    private readonly PlaybackRequests _refresh = new();
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private bool _subscribed;

    public Home()
    {
        InitializeComponent();
        Loaded += Home_Loaded;
        Unloaded += Home_Unloaded;
    }

    private void Home_Loaded(object sender, RoutedEventArgs args)
    {
        if (_disposed || _subscribed) return;
        _subscribed = true;
        HyPlayList.OnLoginDone += Refresh;
        Refresh();
    }

    private void Home_Unloaded(object sender, RoutedEventArgs args)
    {
        _subscribed = false;
        HyPlayList.OnLoginDone -= Refresh;
        _refresh.Invalidate();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Dispose();
        base.OnNavigatedFrom(e);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private async void Refresh()
    {
        if (_disposed || !_subscribed) return;
        var request = _refresh.Begin();
        var session = Common.AccountVersion;
        var signedIn = Common.Logined;
        var api = Common.NeteaseAPI;
        bool Current() => !_disposed && _subscribed && !request.Token.IsCancellationRequested &&
            session == Common.AccountVersion && _refresh.Version == request.Version;
        RefreshButton.IsEnabled = false;
        AccountActions.Visibility = Suggestions.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        TbHelloUserName.Text = signedIn ? Common.LoginedUser?.name ?? "我的音乐" : "登录后可查看推荐和喜欢的音乐";
        UserImageRect.ImageSource = signedIn ? new UserDisplay(Common.LoginedUser).AvatarSource : null;
        if (!signedIn) RecommendSongListContainer.Children.Clear();

        async Task LoadAsync(StackPanel panel, TextBlock status, Func<CancellationToken, Task<IEnumerable<NCPlayList>>> load)
        {
            var fresh = panel.Children.Count == 0;
            status.Text = fresh ? "正在加载…" : "正在更新…";
            status.Visibility = Visibility.Visible;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                var source = await load(timeout.Token);
                if (!Current()) return;
                timeout.Token.ThrowIfCancellationRequested();
                if (source == null) throw new InvalidOperationException();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var cards = source.Where(x => MusicAtlasId.IsValid(x?.plid) && seen.Add(x.plid))
                    .Select(x => new PlaylistItem(x)).ToList();
                panel.Children.Clear();
                foreach (var card in cards) panel.Children.Add(card);
                status.Text = cards.Count == 0 ? "暂无歌单" : "";
                status.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception)
            {
                if (Current()) status.Text = fresh ? "暂时无法加载，请点击上方刷新。" : "更新失败，已保留上次结果。";
            }
        }

        var charts = LoadAsync(RankList, RankStatus, async token =>
        {
            var result = await api.RequestAsync(NeteaseApis.ToplistApi, token);
            return result.IsError ? null : result.Value?.List?.Select(x => x?.MapToNCPlayList());
        });
        var recommendations = !signedIn ? Task.CompletedTask : LoadAsync(RecommendSongListContainer,
            SuggestionStatus, async token =>
            {
                var result = await api.RequestAsync(NeteaseApis.RecommendResourceApi, token);
                return result.IsError ? null : result.Value?.Recommends?.Select(x => x?.MapToNCPlayList());
            });
        try { await Task.WhenAll(charts, recommendations); }
        finally
        {
            if (Current()) RefreshButton.IsEnabled = true;
            _refresh.Finish(request);
        }
    }

    private void dailyRcmTapped(object sender, RoutedEventArgs e)
    {
        if (_disposed || !Common.Logined) return;
        Common.NavigatePage(typeof(SongListDetail), new NCPlayList
        {
            cover = "ms-appx:///Assets/icon.png",
            creater = new NCUser
            {
                avatar = "https://p1.music.126.net/KxePid7qTvt6V2iYVy-rYQ==/109951165050882728.jpg",
                id = "1",
                name = "网易云音乐",
                signature = "网易云音乐官方账号 "
            },
            plid = "-666",
            subscribed = false,
            name = "每日歌曲推荐",
            desc = "根据你的口味生成，每天6:00更新"
        });
    }

    private void FMTapped(object sender, RoutedEventArgs e)
    {
        if (!_disposed && Common.Logined) PersonalFM.InitPersonalFM();
    }

    private void LikedSongListTapped(object sender, RoutedEventArgs e)
    {
        if (!_disposed) _ = Common.OpenLikedSongsAsync();
    }

    private void HeartBeatTapped(object sender, RoutedEventArgs e)
    {
        if (!_disposed && Common.Logined) _ = Api.EnterIntelligencePlay(_lifetime.Token);
    }

    private void UserTapped(object sender, RoutedEventArgs e)
    {
        if (!_disposed && Common.Logined) Common.NavigatePage(typeof(Me));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Home_Unloaded(this, null);
        Loaded -= Home_Loaded;
        Unloaded -= Home_Unloaded;
        _lifetime.Cancel();
        _lifetime.Dispose();
        RecommendSongListContainer.Children.Clear();
        RankList.Children.Clear();
        UserImageRect.ImageSource = null;
    }
}
