#region

using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Search;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class LocalMusicPage : Page, INotifyPropertyChanged, IDisposable
{
    private static readonly string[] supportedFormats = { ".flac", ".mp3", ".ncm", ".ape", ".m4a", ".wav" };
    private readonly ObservableCollection<HyPlayItem> localHyItems = new();
    private readonly PlaybackFilter<HyPlayItem> _filter = new(Matches);
    private ObservableCollection<HyPlayItem> VisibleItems => _filter.Rows;
    private string _notificationText = "扫描音乐文件夹，或手动选择要播放的文件。";
    private int _filterVersion;
    private bool _uploading;
    private Task CurrentFileScanTask;
    private CancellationTokenSource _scan;
    private bool disposedValue = false;

    public LocalMusicPage()
    {
        InitializeComponent();
        _filter.Bind(localHyItems);
    }

    private static bool Matches(HyPlayItem row, string term)
    {
        bool Contains(string value) => value?.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
        var item = row?.PlayItem;
        return item != null && (Contains(item.Name) || Contains(item.ArtistString) || Contains(item.Album?.name));
    }

    private async void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        var version = ++_filterVersion;
        await Task.Delay(150);
        if (!disposedValue && version == _filterVersion) ApplyFilter();
    }

    private void Filter_Submit(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!disposedValue) ApplyFilter();
    }

    private void ApplyFilter()
    {
        ++_filterVersion;
        _filter.Submit(LocalFilter.Text);
        Playall.Content = _filter.Query.Length == 0 ? "播放全部" : "播放筛选";
        OnPropertyChanged(nameof(NotificationText));
    }

    public string NotificationText
    {
        get => _filter.Query.Length == 0 ? _notificationText : $"匹配 {VisibleItems.Count} 首  ·  {_notificationText}";
        set
        {
            _notificationText = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Dispose();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DownloadPageFrame.Navigate(typeof(DownloadPage));
        if (e.Parameter as string == "library") LibraryTabs.SelectedIndex = 1;
    }

    private void Playall_Click(object sender, RoutedEventArgs e)
    {
        if (disposedValue) return;
        ApplyFilter();
        if (VisibleItems.Count == 0)
        {
            Common.AddToTeachingTipLists(localHyItems.Count == 0
                ? "请先扫描本地歌曲或手动添加音频。" : "没有匹配的本地歌曲，请更换关键词。");
            return;
        }
        HyPlayList.PlayLocalRows(VisibleItems, 0);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (disposedValue) return;
        if (CurrentFileScanTask != null && !CurrentFileScanTask.IsCompleted)
        {
            NotificationText = "正在停止扫描…";
            _scan?.Cancel();
            return;
        }
        CurrentFileScanTask = LoadLocalMusic();
    }

    private async Task LoadLocalMusic()
    {
        using var scan = new CancellationTokenSource();
        _scan = scan;
        var token = scan.Token;
        var received = 0;
        NotificationText = "正在扫描本地文件…";
        Refresh.Content = "停止扫描";
        FileLoadingIndicateRing.Visibility = Visibility.Visible;
        FileLoadingIndicateRing.IsActive = true;
        try
        {
            var progressive = Common.Setting.localProgressiveLoad;
            var directory = Common.Setting.searchingDir;
            var folder = string.IsNullOrWhiteSpace(directory) ? KnownFolders.MusicLibrary :
                await StorageFolder.GetFolderFromPathAsync(directory).AsTask(token);
            token.ThrowIfCancellationRequested();
            var query = folder.CreateFileQueryWithOptions(new QueryOptions(CommonFileQuery.DefaultQuery, supportedFormats)
                { FolderDepth = FolderDepth.Deep });
            var skipped = await LocalAudioCatalog.ScanAsync(
                async (offset, count, ct) => await query.GetFilesAsync(offset, count).AsTask(ct),
                (file, ct) => progressive ? Task.FromResult(Placeholder(file)) : HyPlayList.LoadStorageFile(file, false, ct),
                row =>
                {
                    if (disposedValue || token.IsCancellationRequested) return;
                    if (received++ == 0) localHyItems.Clear();
                    localHyItems.Add(row);
                    if (received == 1 || received % 32 == 0) NotificationText = $"已找到 {received} 首";
                }, token);
            token.ThrowIfCancellationRequested();
            if (received == 0 && skipped == 0) localHyItems.Clear();
            NotificationText = skipped == 0 ? $"共 {received} 首" : $"已加载 {received} 首，跳过 {skipped} 个文件";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!disposedValue) NotificationText = $"已停止，保留 {localHyItems.Count} 首";
        }
        catch (Exception)
        {
            if (!disposedValue) NotificationText = "扫描未完成，请检查文件夹权限后重试。";
        }
        finally
        {
            if (ReferenceEquals(scan, _scan)) _scan = null;
            if (!disposedValue)
            {
                Refresh.Content = "重新扫描";
                FileLoadingIndicateRing.IsActive = false;
                FileLoadingIndicateRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static HyPlayItem Placeholder(StorageFile file) => new()
    {
        ItemType = HyPlayItemType.LocalProgressive,
        PlayItem = new PlayItem
        {
            Album = new NCAlbum { AlbumType = HyPlayItemType.LocalProgressive, name = "播放时载入专辑" },
            Artist = [new NCArtist { name = "播放时载入歌手", Type = HyPlayItemType.LocalProgressive }],
            DontSetLocalStorageFile = file,
            IsLocalFile = true,
            Name = file.DisplayName,
            CDName = "01",
            SubExt = file.FileType,
            InfoTag = "本地歌曲",
            Type = HyPlayItemType.LocalProgressive,
            Url = file.Path
        }
    };

    private void LocalMusic_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (disposedValue || e.ClickedItem is not HyPlayItem row) return;
        ApplyFilter();
        var index = VisibleItems.IndexOf(row);
        if (index >= 0) HyPlayList.PlayLocalRows(VisibleItems, index);
    }

    private async void UploadCloud_Click(object sender, RoutedEventArgs e)
    {
        if (_uploading || disposedValue || (sender as Button)?.Tag is not PlayItem song) return;
        if (Common.PlaybackOwner == "guest")
        {
            Common.AddToTeachingTipLists("请先登录，再上传到自己的音乐云盘。");
            return;
        }
        var session = Common.AccountVersion;
        _uploading = true;
        try
        {
            var dialog = new ContentDialog
            {
                Title = "上传到音乐云盘",
                Content = $"将《{song.Name}》上传到当前账号的网易云音乐云盘？",
                PrimaryButtonText = "上传",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
                disposedValue || session != Common.AccountVersion) return;
            var file = song.DontSetLocalStorageFile ?? await StorageFile.GetFileFromPathAsync(song.Url);
            if (!disposedValue && session == Common.AccountVersion) await CloudUpload.UploadMusic(file);
        }
        catch (Exception)
        {
            if (!disposedValue && session == Common.AccountVersion)
                Common.AddToTeachingTipLists("无法完成上传，请检查文件权限和网络连接。");
        }
        finally { _uploading = false; }
    }

    private void Add_Local(object sender, RoutedEventArgs e)
    {
        _ = HyPlayList.PickLocalFile();
    }

    private void OnPropertyChanged([CallerMemberName] string propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        if (disposedValue) return;
        disposedValue = true;
        _scan?.Cancel();
        _filter.Dispose();
        CurrentFileScanTask = null;
        localHyItems.Clear();
    }
}