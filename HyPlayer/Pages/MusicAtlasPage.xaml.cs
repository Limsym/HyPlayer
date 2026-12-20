#nullable enable annotations

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using Microsoft.Web.WebView2.Core;

namespace HyPlayer.Pages;

// Only metadata and validated song IDs cross this bridge. Playback stays in HyPlayer.
public sealed partial class MusicAtlasPage : Page
{
    private const string AtlasUrl = MusicAtlasBrowser.Url;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly MusicAtlasPlaylistCache _cache = new();
    private NCPlayList? _playlist;
    private MusicAtlasSnapshot? _snapshot;
    private bool _initialized;
    private bool _loading;
    private bool _playing;
    private bool _ready;
    private bool _transfer;
    private bool _pending;
    private bool _askingToLeave;
    private bool _leaving;
    private DateTimeOffset _checkedAt;
    private bool _directoryFailed;
    private bool _closed;
    private readonly MusicAtlasGenres _genres = new();
    private bool _genreLoading;
    private bool _viewFailed;
    private bool _saveFailed;
    private bool _tagSaveFailed;
    private bool _tagsPaused;
    private CancellationTokenSource? _lookup;
    private MusicAtlasIndex<MusicAtlasTrack>? _index;
    private string _owner = "";
    private static string Owner => Common.Logined && !string.IsNullOrEmpty(Common.LoginedUser?.id)
        ? Common.LoginedUser.id : "guest";
    private string _phase = "initialize";
    private MusicAtlasAppearance? _appearance;

    public MusicAtlasPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _playlist = e.Parameter as NCPlayList;
    }

    private async void Atlas_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized || _closed) return;
        try
        {
            await Atlas.EnsureCoreWebView2Async();
            if (_closed) return;
            var core = Atlas.CoreWebView2;
            MusicAtlasBrowser.Configure(core, Path.Combine(Package.Current.InstalledLocation.Path,
                "Assets", "MusicAtlas"), () => _ready = false);
            core.WebMessageReceived += OnMessage;
            core.NavigationCompleted += (_, args) =>
            {
                if (_closed || MusicAtlasBrowser.IsCanceled(args)) return;
                _viewFailed = !args.IsSuccess;
                if (_viewFailed) ShowError("地图页面加载失败：" + args.WebErrorStatus);
                else UpdateStatus();
            };
            _initialized = true;
            _appearance = new MusicAtlasAppearance(this, () => Atlas.CoreWebView2);
            MusicAtlasState.Changed += SendState;
            HyPlayList.OnPlayItemChange += SendPlaying;
            HyPlayList.OnSelectionPreview += SendPlaying;
            await _genres.InitializeAsync();
            if (_closed) return;
            core.Navigate(AtlasUrl);
            await LoadPlaylistAsync();
        }
        catch (Exception ex) { if (!_closed) ReportError(ex); }
    }

    private void CheckOwner()
    {
        _lifetime.Token.ThrowIfCancellationRequested();
        if (_owner == Owner) return;
        _index = null;
        _snapshot = null;
        if (!_closed) Atlas.CoreWebView2.Navigate(AtlasUrl);
        throw new InvalidOperationException("账号已更换，请重新打开歌单。");
    }

    private async Task<bool> RefreshIndexAsync()
    {
        if (!string.IsNullOrEmpty(_owner)) CheckOwner();
        _owner = Owner;
        _phase = "playlist-cache";
        _directoryFailed = true;
        var cached = await _cache.ReadAsync(_playlist.plid, _owner);
        CheckOwner();
        if (!cached.Legacy && cached.Ids.Length > 0 && _snapshot == null)
        {
            _index = new MusicAtlasIndex<MusicAtlasTrack>(cached.Ids, cached.Ids.Length, cached.Songs,
                cached.Fresh, cached.Pending, song => song.Id);
            _checkedAt = cached.SavedAt;
            _snapshot = new MusicAtlasSnapshot(_playlist.plid, _playlist.name, _index, _genres);
            SendSnapshot();
            Status.Text = $"{_playlist.name} · {_index.Count} 首 · 已显示缓存，正在检查歌单变化…";
        }
        _phase = "playlist-index";
        var detail = await Common.NeteaseAPI.RequestAsync(NeteaseApis.PlaylistTracksGetApi,
            new PlaylistTracksGetRequest { Id = _playlist.plid }, _lifetime.Token);
        CheckOwner();
        if (detail.IsError) throw new InvalidOperationException("暂时无法更新歌单，请检查网络和访问权限。");
        var source = detail.Value?.Playlist;
        if (source?.TrackIds == null || (!string.IsNullOrEmpty(source.Id) && source.Id != _playlist.plid))
            throw new InvalidOperationException("未返回所请求歌单的完整目录。");
        var ids = source.TrackIds.Select(x => x?.Id).ToList();
        // In-memory rows may be newer than disk if the previous save was interrupted.
        var old = _index;
        var age = DateTimeOffset.UtcNow - _checkedAt;
        var fresh = old != null && age >= TimeSpan.Zero && age < TimeSpan.FromDays(7);
        var incoming = new MusicAtlasIndex<MusicAtlasTrack>(ids, source.TrackCount, old?.Ordered ?? cached.Songs,
            fresh, old?.Pending ?? cached.Pending, song => song.Id);
        var title = string.IsNullOrWhiteSpace(source.Name) ? _playlist.name : source.Name.Trim();
        var changed = _snapshot == null || !_snapshot.Matches(incoming) || _playlist.name != title;
        if (_playlist.name != title) _playlist = new NCPlayList { name = title, plid = _playlist.plid };
        if (!fresh) _checkedAt = DateTimeOffset.UtcNow;
        _index = incoming;
        if (changed)
        {
            _snapshot = new MusicAtlasSnapshot(_playlist.plid, _playlist.name, incoming, _genres);
            SendSnapshot();
        }
        _directoryFailed = false;
        return !cached.VersionTwo || changed || !fresh || _saveFailed;
    }

    private async Task LoadPlaylistAsync(bool onlyMissing = false)
    {
        if (_loading || _closed || _genreLoading) return;
        _loading = true;
        Retry.Visibility = Tags.Visibility = Visibility.Collapsed;
        Status.Text = onlyMissing ? "正在补查歌曲详情…" : "正在加载完整歌单…";
        try
        {
            if (_playlist == null || !MusicAtlasId.IsValid(_playlist.plid))
                throw new InvalidOperationException("请从歌单页打开音乐地图。");
            var write = _saveFailed;
            if (!onlyMissing || _index == null || _directoryFailed) write = await RefreshIndexAsync();
            CheckOwner();
            var fetchIds = _index.Pending;
            var consecutive = 0;
            for (var offset = 0; offset < fetchIds.Length; offset += 500)
            {
                CheckOwner();
                var batch = fetchIds.Skip(offset).Take(500).ToList();
                _phase = "song-details";
                var mapped = new List<MusicAtlasTrack>(batch.Count);
                try
                {
                    var result = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SongDetailApi,
                        new SongDetailRequest { IdList = batch }, _lifetime.Token);
                    if (!result.IsError && result.Value?.Songs != null)
                    {
                        foreach (var entry in result.Value.Songs)
                        {
                            try
                            {
                                var song = MusicAtlasSongs.FromSong(entry?.MapToNcSong());
                                if (song != null) mapped.Add(song);
                            }
                            catch (Exception) { /* A malformed response must not discard the other 499 songs. */ }
                        }
                    }
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { throw; }
                catch (Exception) { /* Keep this batch pending and try the next page. */ }
                CheckOwner();
                var accepted = _index.Merge(batch, mapped);
                consecutive = accepted.Length == 0 ? consecutive + 1 : 0;
                if (accepted.Length > 0)
                {
                    write = true;
                    foreach (var id in accepted) _snapshot.ApplyDetails(id, _index.Find(id));
                    SendSnapshot(accepted);
                }
                Status.Text = $"{_playlist.name} · 已读取 {_index.Known} / {_index.Count} 首 · 还需核对 {_index.Missing} 首";
                if (consecutive >= 3) break;
                if (offset + 500 < fetchIds.Length) await Task.Delay(250, _lifetime.Token);
            }
            CheckOwner();
            _phase = "playlist-cache-write";
            if (write) _saveFailed = !await _cache.SaveAsync(_playlist.plid, _owner, _index, _checkedAt);
            CheckOwner();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            if (!_closed && _snapshot != null && _directoryFailed && _owner == Owner)
            {
                Status.Text = $"{_playlist.name} · {_snapshot.Count} 首 · 正在显示上次缓存，歌单未能更新";
                Retry.Content = "重试更新";
                Retry.Visibility = Visibility.Visible;
            }
            else if (!_closed) ReportError(ex);
            return;
        }
        finally { _loading = false; }
        UpdateStatus();
        if (!_tagsPaused) await LoadGenresAsync();
    }

    private void UpdateStatus(string progress = "")
    {
        if (_closed || _playlist == null || _viewFailed || _snapshot == null || _loading) return;
        var pending = _index?.Missing ?? 0;
        var failures = _snapshot.TagFailures;
        var text = $"{_playlist.name} · {_snapshot.Count} 首";
        if (_directoryFailed) text += " · 正在显示缓存，歌单未能更新";
        if (pending > 0) text += $" · {pending} 首详情待补";
        if (failures > 0) text += $" · {failures} 首标签失败";
        if (_saveFailed || _tagSaveFailed) text += " · 缓存未写入";
        if (!string.IsNullOrEmpty(progress)) text += " · " + progress;
        else if (_tagsPaused) text += " · 标签已暂停";
        Status.Text = text;
        Retry.Content = _directoryFailed ? "重试更新" : pending > 0 ? "补查详情" : "刷新";
        Retry.Visibility = _genreLoading ? Visibility.Collapsed : Visibility.Visible;
        Tags.Content = _genreLoading ? "暂停标签" : _tagsPaused ? "继续标签" : failures > 0 ? "重试标签" : "保存缓存";
        Tags.Visibility = !_directoryFailed && (_genreLoading || _tagsPaused || failures > 0 || _tagSaveFailed)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SendSnapshot(IEnumerable<string> changed = null)
    {
        if (!_closed && _ready && _snapshot != null && _owner == Owner)
            Atlas.CoreWebView2.PostWebMessageAsJson(_snapshot.Message(changed).Stringify());
    }

    private async Task LoadGenresAsync()
    {
        if (_genreLoading || _closed || _snapshot == null || _loading || _directoryFailed) return;
        _genreLoading = true;
        _tagsPaused = false;
        _phase = "song-tags";
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _lookup = lookup;
        var changed = new List<string>();
        var nextUpdate = DateTimeOffset.MinValue;
        var nextSave = DateTimeOffset.UtcNow.AddSeconds(30);
        Exception error = null;
        try
        {
            CheckOwner();
            var pending = _snapshot.PendingTags();
            var failures = 0;
            for (var offset = 0; offset < pending.Length; offset += 3)
            {
                CheckOwner();
                lookup.Token.ThrowIfCancellationRequested();
                UpdateStatus($"正在查询标签 {offset}/{pending.Length}");
                var batch = pending.Skip(offset).Take(3).ToArray();
                var jobs = batch.Select(id => _genres.FetchAsync(id, lookup.Token)).ToArray();
                try { await Task.WhenAll(jobs); }
                finally
                {
                    // Even if the user pauses, publish the completed part of the last batch.
                    if (!_closed && _snapshot != null && _owner == Owner)
                    {
                        for (var i = 0; i < batch.Length; i++)
                        {
                            if (jobs[i].Status != TaskStatus.RanToCompletion) continue;
                            _snapshot.ApplyTags(batch[i], !jobs[i].Result);
                            changed.Add(batch[i]);
                        }
                    }
                }
                CheckOwner();
                lookup.Token.ThrowIfCancellationRequested();
                if (DateTimeOffset.UtcNow >= nextUpdate || changed.Count >= 15)
                {
                    SendSnapshot(changed);
                    changed.Clear();
                    nextUpdate = DateTimeOffset.UtcNow.AddMilliseconds(1500);
                }
                if (DateTimeOffset.UtcNow >= nextSave)
                {
                    _tagSaveFailed = !await _genres.SaveAsync();
                    nextSave = DateTimeOffset.UtcNow.AddSeconds(30);
                }
                failures = jobs.Any(x => x.Result) ? 0 : failures + 1;
                if (failures >= 3) { _tagsPaused = true; break; }
                if (offset + 3 < pending.Length) await Task.Delay(350, lookup.Token);
            }
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; _tagsPaused = true; }
        finally
        {
            _lookup = null;
            if (changed.Count > 0)
            {
                try { SendSnapshot(changed); }
                catch (Exception ex) { error = ex; _tagsPaused = true; }
            }
            _tagSaveFailed = !await _genres.SaveAsync();
            _genreLoading = false;
            if (!_closed && error != null) ReportError(error);
            else if (!_closed && _owner == Owner) UpdateStatus();
        }
    }

    private async void Tags_Click(object sender, RoutedEventArgs e)
    {
        if (_genreLoading)
        {
            _tagsPaused = true;
            _lookup?.Cancel();
            Tags.Content = "正在暂停…";
        }
        else if (!_loading) await LoadGenresAsync();
    }

    private async void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_closed || args.Source != AtlasUrl) return;
        var ownsPlayback = false;
        var requestId = "";
        var type = "";
        try
        {
            var message = MusicAtlasDocument.ReadMessage(args.WebMessageAsJson);
            requestId = message.GetNamedString("requestId", "");
            type = message.GetNamedString("type", "");
            if (type == "ready")
            {
                _appearance?.Send();
                var state = await MusicAtlasState.ReadAsync();
                if (_closed) return;
                _ready = true;
                SendState(state);
                SendSnapshot();
                SendPlaying(HyPlayList.NowPlayingItem);
                return;
            }
            if (!_ready) return;
            if (type == "pending") { _pending = message.GetNamedBoolean("value"); return; }
            if (type == "saveState")
            {
                var reply = await MusicAtlasState.SaveAsync(message, this);
                if (!_closed) sender.PostWebMessageAsJson(reply.Stringify());
                return;
            }
            if (type == "export" || type == "import" || type == "restoreBackup")
            {
                if (_transfer || _pending) { Notice("请先完成正在进行的编辑或文件操作。"); return; }
                _transfer = true;
                try { Notice(await MusicAtlasTransfer.RunAsync(type, _lifetime.Token)); }
                catch (OperationCanceledException) { }
                catch (Exception error) { Notice(error is InvalidOperationException ? error.Message : "无法完成操作，请检查文件格式和读写权限。"); }
                finally { _transfer = false; }
                return;
            }
            if (type != "play" || _playing) return;
            CheckOwner();
            if (_index == null || _snapshot == null) throw new InvalidOperationException("请先等待歌单目录加载。");
            var ids = _snapshot.Select(message, out var first);
            _playing = true;
            ownsPlayback = true;
            var queue = ids.Select(x => MusicAtlasSongs.ToSong(x, _index.Find(x))).ToList();
            HyPlayList.PlayAtlasSelection(queue, first);
            if (!_closed) sender.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = JsonValue.CreateStringValue("accepted"),
                ["requestId"] = JsonValue.CreateStringValue(requestId),
                ["title"] = JsonValue.CreateStringValue(_index.Find(first)?.Name ?? ("歌曲 " + first))
            }.Stringify());
        }
        catch (Exception ex)
        {
            if (_closed) return;
            if (type == "ready") { _viewFailed = true; ReportError(ex); return; }
            var error = MusicAtlasDocument.Message("error", requestId);
            error["message"] = JsonValue.CreateStringValue(ex is InvalidOperationException ? ex.Message : "操作失败，请重试。");
            sender.PostWebMessageAsJson(error.Stringify());
        }
        finally { if (ownsPlayback) _playing = false; }
    }

    private void ShowError(string message)
    {
        Status.Text = "加载失败：" + message;
        Retry.Content = "重试";
        Retry.Visibility = Visibility.Visible;
    }

    private void SendState(MusicAtlasDocument state, object source = null)
    {
        if (_closed || !_ready || source == this) return;
        Atlas.CoreWebView2.PostWebMessageAsJson(MusicAtlasState.Configuration(state).Stringify());
    }

    private void Notice(string text)
    {
        if (_closed || !_ready || string.IsNullOrWhiteSpace(text)) return;
        var notice = MusicAtlasDocument.Message("notice");
        notice["message"] = JsonValue.CreateStringValue(text);
        Atlas.CoreWebView2.PostWebMessageAsJson(notice.Stringify());
    }

    private async void SendPlaying(HyPlayItem item)
    {
        if (_closed || !_ready) return;
        try
        {
            var id = item?.ItemType == HyPlayItemType.Netease && item.PlayItem != null
                ? "ncm-song-" + item.PlayItem.Id : "";
            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                if (_closed || !_ready || !ReferenceEquals(item?.PlayItem, HyPlayList.NowPlayingItem?.PlayItem)) return;
                var message = MusicAtlasDocument.Message("playback");
                message["id"] = JsonValue.CreateStringValue(id);
                Atlas.CoreWebView2.PostWebMessageAsJson(message.Stringify());
            });
        }
        catch (Exception) { /* The view can close between a track change and dispatcher delivery. */ }
    }

    private async void ReportError(Exception error)
    {
        ShowError(error.Message);
        try
        {
            var file = await Windows.Storage.ApplicationData.Current.LocalFolder.CreateFileAsync("music-atlas-error.txt", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            await Windows.Storage.FileIO.WriteTextAsync(file, _phase + "\n" + error.GetType().FullName + "\n" + error.StackTrace);
        }
        catch { }
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (!_initialized) Atlas_Loaded(sender, e);
        else if (_viewFailed) { _viewFailed = false; Atlas.CoreWebView2.Navigate(AtlasUrl); }
        else if (!_directoryFailed && _index?.Missing > 0) await LoadPlaylistAsync(true);
        else await LoadPlaylistAsync();
    }

    private void Header_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Status == null || _closed) return;
        var compact = e.NewSize.Width < 550;
        Grid.SetRow(Status, compact ? 1 : 0);
        Grid.SetColumn(Status, compact ? 0 : 1);
        Grid.SetColumnSpan(Status, compact ? 4 : 1);
        Status.TextWrapping = compact ? TextWrapping.Wrap : TextWrapping.NoWrap;
        Status.MaxLines = compact ? 2 : 1;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        void ReturnToPlaylist()
        {
            if (Frame == Common.BaseFrame && Common.Setting.forceMemoryGarbage && Common.NavigationHistory.Count > 1)
                Common.NavigateBack();
            else if (Frame.CanGoBack) Frame.GoBack();
            else if (_playlist != null) Frame.Navigate(typeof(SongListDetail), _playlist);
        }
        if (!DeferNavigation(ReturnToPlaylist)) ReturnToPlaylist();
    }

    // Called before Common mutates its custom navigation stack, including mouse/gamepad Back.
    internal bool DeferNavigation(Action navigate)
    {
        if (_closed || _leaving) return false;
        if (_askingToLeave || _transfer) return true;
        if (!_pending) return false;
        _askingToLeave = true;
        _ = AskToLeaveAsync(navigate);
        return true;
    }

    private async Task AskToLeaveAsync(Action navigate)
    {
        try
        {
            // Let the current Frame.Navigating event unwind, and let an in-flight save acknowledge.
            await Task.Delay(150, _lifetime.Token);
            if (_closed || Frame.Content != this) return;
            if (_pending)
            {
                var confirm = new ContentDialog
                {
                    Title = "还有修改未确认保存",
                    Content = "离开后尚未保存的分类可能丢失。可先留在这里完成保存。",
                    PrimaryButtonText = "仍然离开", CloseButtonText = "继续编辑", DefaultButton = ContentDialogButton.Close
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            }
            if (_closed || Frame.Content != this) return;
            _leaving = true;
            navigate();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_closed) Notice("请先完成当前操作，再尝试离开。"); }
        finally { _askingToLeave = _leaving = false; }
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (e.Cancel || _closed || _leaving || (!_transfer && !_pending && !_askingToLeave)) return;
        var mode = e.NavigationMode;
        var page = e.SourcePageType;
        var parameter = e.Parameter;
        e.Cancel = DeferNavigation(() =>
        {
            if (mode == NavigationMode.Back && Frame.CanGoBack) Frame.GoBack();
            else if (mode == NavigationMode.Forward && Frame.CanGoForward) Frame.GoForward();
            else if (mode == NavigationMode.New) Frame.Navigate(page, parameter);
        });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _closed = true;
        _appearance?.Dispose();
        _lifetime.Cancel();
        _genres.Dispose();
        MusicAtlasState.Changed -= SendState;
        HyPlayList.OnPlayItemChange -= SendPlaying;
        HyPlayList.OnSelectionPreview -= SendPlaying;
        if (_initialized) Atlas.CoreWebView2.WebMessageReceived -= OnMessage;
        Atlas.Close();
        base.OnNavigatedFrom(e);
    }
}
