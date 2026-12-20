using HyPlayer.Classes;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.User;
using HyPlayer.NeteaseApi.Bases;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace HyPlayer.Pages;

public sealed partial class History : Page, IDisposable
{
    private readonly ObservableCollection<NCSong> Songs = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource _view;
    private HistoryManagement.Legacy _legacy;
    private bool _closed;
    private bool _importing;

    public History()
    {
        InitializeComponent();
        HisModeNavView.SelectedItem = SongHis;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var old = await HistoryManagement.InspectLegacyAsync();
        if (_closed || old?.Available != true) return;
        _legacy = old;
        ImportLegacy.Visibility = Visibility.Visible;
    }

    private async void ImportLegacy_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _importing || _legacy?.Available != true) return;
        var old = _legacy;
        var hasQueue = old.Queue.Length > 0;
        var alsoHistory = old.Recently.Count + old.Queries.Count > 0;
        _importing = true;
        ImportLegacy.IsEnabled = false;
        try
        {
            var confirm = new ContentDialog
            {
                Title = "导入这台电脑的旧版记录",
                Content = $"旧版没有标记所属账号。请仅在这些记录属于你时导入当前账号。\n\n" +
                          $"最近歌曲 {old.Recently.Count} 首，搜索记录 {old.Queries.Count} 条，队列 {old.Queue.Length} 首。" +
                          (hasQueue ? "\n恢复队列会替换当前列表并保持暂停。歌曲详情将通过网易云查询。" : "") +
                          (hasQueue && !Common.Setting.advancedMusicHistoryStorage && old.Queue.Length > 100
                              ? "\n根据存储设置，将保留上次播放位置附近的 100 首。" : "") +
                          "\n旧版原文件会保留。此次选择后不再显示导入入口。",
                PrimaryButtonText = hasQueue ? "导入并恢复队列" : "导入记录",
                SecondaryButtonText = hasQueue && alsoHistory ? "只导入记录" : "",
                CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
            };
            var decision = await confirm.ShowAsync();
            if (_closed || decision == ContentDialogResult.None) return;
            HistoryStatus.Text = "正在导入旧版记录…";
            if (!await HistoryManagement.ImportLegacyAsync(old, decision == ContentDialogResult.Primary, _lifetime.Token))
            {
                if (!_closed) HistoryStatus.Text = "账号或播放队列已变更，请确认后重试。";
                return;
            }
            if (_closed) return;
            ImportLegacy.Visibility = Visibility.Collapsed;
            if (HisModeNavView.SelectedItem != SongHis) HisModeNavView.SelectedItem = SongHis;
            else await RefreshAsync();
            Common.AddToTeachingTipLists("旧版记录已导入", hasQueue && decision == ContentDialogResult.Primary
                ? "队列已恢复，按播放继续。" : "已保留当前队列。");
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_closed) HistoryStatus.Text = "导入未完成，旧版原文件仍保留。"; }
        finally
        {
            _importing = false;
            if (!_closed) ImportLegacy.IsEnabled = true;
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Dispose();
        base.OnNavigatedFrom(e);
    }

    private async void NavigationView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        => await RefreshAsync();

    private async void RefreshHistory_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_closed || HisModeNavView?.SelectedItem == null) return;
        _view?.Cancel();
        using var load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _view = load;
        var owner = Common.PlaybackOwner;
        var session = Common.AccountVersion;
        var selection = HisModeNavView.SelectedItem;
        bool Current() => !_closed && !load.IsCancellationRequested && _view == load && owner == Common.PlaybackOwner &&
            session == Common.AccountVersion && selection == HisModeNavView.SelectedItem;
        try
        {
            Songs.Clear();
            HistoryStatus.Text = "正在读取记录…";
            var result = new List<NCSong>();
            if (selection == SongHis) result = await HistoryManagement.GetNCSongHistory(load.Token);
            else if (!Common.Logined)
            {
                HistoryStatus.Text = "登录后可查看听歌排行。";
                return;
            }
            else if (selection == SongRankWeek)
            {
                var response = await Common.NeteaseAPI.RequestAsync<UserRecordWeekResponse, UserRecordRequest, UserRecordResponse, ErrorResultBase, UserRecordActualRequest>(NeteaseApis.UserRecordApi,
                    new UserRecordRequest { UserId = owner, RecordType = UserRecordType.WeekData }, load.Token);
                if (!Current()) return;
                if (response.IsError) throw new InvalidOperationException();
                var rows = response.Value?.WeekData;
                if (rows != null)
                    foreach (var row in rows)
                        try { if (row?.Song != null) result.Add(row.Song.MapNcSong()); } catch (Exception) { }
            }
            else
            {
                var response = await Common.NeteaseAPI.RequestAsync<UserRecordAllResponse, UserRecordRequest, UserRecordResponse, ErrorResultBase, UserRecordActualRequest>(NeteaseApis.UserRecordApi,
                    new UserRecordRequest { UserId = owner, RecordType = UserRecordType.All }, load.Token);
                if (!Current()) return;
                if (response.IsError) throw new InvalidOperationException();
                var rows = response.Value?.AllData;
                if (rows != null)
                    foreach (var row in rows)
                        try { if (row?.Song != null) result.Add(row.Song.MapNcSong()); } catch (Exception) { }
            }
            if (!Current()) return;
            foreach (var song in result.Where(song => song != null))
            {
                song.Order = Songs.Count;
                Songs.Add(song);
            }
            var pending = Songs.Count(s => s.DetailPending);
            HistoryStatus.Text = Songs.Count == 0 ? "暂无播放记录" : $"{Songs.Count} 首" +
                (pending > 0 ? $" · {pending} 首详情待补，可刷新重试" : "");
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception) { if (Current()) HistoryStatus.Text = "暂时无法读取，请检查网络或登录状态后刷新。"; }
        finally { if (_view == load) _view = null; }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        Songs.Clear();
        _legacy = null;
    }
}