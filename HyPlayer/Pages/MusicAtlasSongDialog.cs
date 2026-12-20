#nullable enable annotations

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using WebView2 = Microsoft.UI.Xaml.Controls.WebView2;

namespace HyPlayer.Pages;

internal sealed class MusicAtlasSongDialog : ContentDialog
{
    private const string Url = MusicAtlasBrowser.Url;
    private readonly WebView2 _web = new() { MinWidth = 260, MinHeight = 300, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly MusicAtlasGenres _genres = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly NCSong _song;
    private bool _closed;
    private bool _loaded;
    private bool _fetchFailed;
    private bool _fetching;
    private bool _ready;
    private bool _pending;
    private static bool _showing;
    private MusicAtlasAppearance? _appearance;

    public static async Task ShowCurrentAsync()
    {
        if (_showing) return;
        var item = HyPlayList.NowPlayingItem;
        if (item?.PlayItem == null || item.ItemType != HyPlayItemType.Netease)
        {
            await new ContentDialog { Title = "曲目分类", Content = "目前支持网易云歌曲的分类编辑。", CloseButtonText = "关闭" }.ShowAsync();
            return;
        }
        _showing = true;
        try { await new MusicAtlasSongDialog(item.ToNCSong()).ShowAsync(); }
        finally { _showing = false; }
    }

    private MusicAtlasSongDialog(NCSong song)
    {
        _song = song; // Frozen identity: playback may advance while this dialog remains open.
        Title = "曲目分类";
        CloseButtonText = "完成";
        DefaultButton = ContentDialogButton.Close;
        var bounds = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().VisibleBounds;
        Content = new Grid { Width = Math.Max(260, Math.Min(500, bounds.Width - 90)), Height = Math.Max(300, Math.Min(520, bounds.Height - 180)), Children = { _web } };
        _web.Loaded += Load;
        Closing += (_, args) =>
        {
            if (!_pending || args.Result == ContentDialogResult.Secondary) return;
            args.Cancel = true;
            Title = "请等待分类保存，或重试后再完成";
            SecondaryButtonText = "放弃未保存的修改";
        };
        Closed += (_, __) =>
        {
            _closed = true;
            _appearance?.Dispose();
            _lifetime.Cancel();
            MusicAtlasState.Changed -= SendState;
            if (_web.CoreWebView2 != null) _web.CoreWebView2.WebMessageReceived -= OnMessage;
            _genres.Dispose();
            _web.Close();
        };
    }

    private async void Load(object sender, RoutedEventArgs e)
    {
        if (_loaded || _closed) return;
        _loaded = true;
        try
        {
            await _web.EnsureCoreWebView2Async();
            if (_closed) return;
            var core = _web.CoreWebView2;
            MusicAtlasBrowser.Configure(core, Path.Combine(Package.Current.InstalledLocation.Path,
                "Assets", "MusicAtlas"), () => _ready = false);
            core.NavigationCompleted += (_, args) =>
            {
                if (!_closed && !args.IsSuccess && !MusicAtlasBrowser.IsCanceled(args))
                    Title = "分类页面加载失败，请重新打开";
            };
            core.WebMessageReceived += OnMessage;
            _appearance = new MusicAtlasAppearance(this, () => _web.CoreWebView2);
            MusicAtlasState.Changed += SendState;
            await _genres.InitializeAsync();
            if (_closed) return;
            core.Navigate(Url);
            await RefreshAsync();
        }
        catch (Exception error) { if (!_closed) Title = "分类加载失败：" + error.Message; }
    }

    private async Task RefreshAsync()
    {
        if (_closed || _fetching || _genres.IsFresh(_song.sid)) return;
        _fetching = true;
        try
        {
            _fetchFailed = !await _genres.FetchAsync(_song.sid, _lifetime.Token);
            SendSong(true);
            if (!await _genres.SaveAsync() && !_closed && !_pending) Title = "曲目分类 · 标签缓存未写入";
        }
        catch (OperationCanceledException) { }
        finally { _fetching = false; }
    }

    private void SendSong(bool update = false)
    {
        if (_closed || !_ready) return;
        var track = new JsonObject
        {
            ["id"] = JsonValue.CreateStringValue("ncm-song-" + _song.sid),
            ["title"] = JsonValue.CreateStringValue(_song.songname ?? ""),
            ["detailPending"] = JsonValue.CreateBooleanValue(_song.DetailPending),
            ["artist"] = JsonValue.CreateStringValue(_song.Artist == null ? "" : string.Join(" / ", _song.Artist.Select(x => x.name))),
            ["album"] = JsonValue.CreateStringValue(_song.Album?.name ?? ""),
            ["styles"] = _genres.Styles(_song.sid), ["emotions"] = _genres.Emotions(_song.sid),
            ["genreState"] = JsonValue.CreateStringValue(_fetchFailed ? "failed" : _genres.Has(_song.sid) ? "known" : "pending"),
            ["emotionState"] = JsonValue.CreateStringValue(_fetchFailed ? "failed" : _genres.HasEmotions(_song.sid) ? "known" : "pending")
        };
        _web.CoreWebView2.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = JsonValue.CreateStringValue(update ? "genres" : "playlist"), ["editor"] = JsonValue.CreateBooleanValue(true),
            ["snapshotId"] = JsonValue.CreateStringValue("song:" + _song.sid),
            ["playlistId"] = JsonValue.CreateStringValue("song:" + _song.sid), ["name"] = JsonValue.CreateStringValue(_song.songname ?? ""),
            ["tracks"] = new JsonArray { track }
        }.Stringify());
    }

    private void SendState(MusicAtlasDocument state, object source = null)
    {
        if (_closed || !_ready || source == this) return;
        _web.CoreWebView2.PostWebMessageAsJson(MusicAtlasState.Configuration(state).Stringify());
    }

    private async void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_closed || args.Source != Url) return;
        try
        {
            var message = MusicAtlasDocument.ReadMessage(args.WebMessageAsJson);
            switch (message.GetNamedString("type", ""))
            {
                case "ready":
                    _appearance?.Send();
                    var state = await MusicAtlasState.ReadAsync();
                    if (_closed) return;
                    _ready = true;
                    SendState(state);
                    SendSong();
                    break;
                case "pending" when _ready:
                    _pending = message.GetNamedBoolean("value");
                    if (!_pending) { Title = "曲目分类"; SecondaryButtonText = ""; }
                    break;
                case "saveState" when _ready:
                    var reply = await MusicAtlasState.SaveAsync(message, this);
                    if (!_closed) sender.PostWebMessageAsJson(reply.Stringify());
                    break;
                case "retryTags" when _ready: await RefreshAsync(); break;
            }
        }
        catch (Exception error) { if (!_closed) Title = "分类保存失败：" + error.Message; }
    }
}
