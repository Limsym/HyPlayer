using System;
using System.Threading;
using HyPlayer.Classes;
using HyPlayer.Pages;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace HyPlayer.Controls;

public sealed partial class PlaylistEntry : UserControl
{
    public PlaylistEntry() => InitializeComponent();

    private CancellationTokenSource _transfer;

    private void Entry_Unloaded(object sender, RoutedEventArgs args) => _transfer?.Cancel();

    private async void File_Click(object sender, RoutedEventArgs e)
    {
        if (_transfer != null || (sender as MenuFlyoutItem)?.Tag is not string action ||
            action is not ("import" or "export" or "restoreBackup")) return;
        using var pending = new CancellationTokenSource();
        _transfer = pending;
        Files.IsEnabled = false;
        try
        {
            var detail = await MusicAtlasTransfer.RunAsync(action, pending.Token);
            if (!pending.IsCancellationRequested && !string.IsNullOrWhiteSpace(detail)) Common.AddToTeachingTipLists(detail);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!pending.IsCancellationRequested)
                Common.AddToTeachingTipLists(ex is InvalidOperationException ? ex.Message : "文件操作未完成，请检查文件格式和权限。");
        }
        finally
        {
            Files.IsEnabled = true;
            _transfer = null;
        }
    }

    private void Entry_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Actions.Orientation = e.NewSize.Width < 370 ? Orientation.Vertical : Orientation.Horizontal;

    private void Address_Changed(object sender, TextChangedEventArgs e)
    {
        if (Hint != null) Hint.Visibility = Visibility.Collapsed;
    }

    private void Address_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        Open(true);
    }

    private void Map_Click(object sender, RoutedEventArgs e) => Open(true);
    private void Playlist_Click(object sender, RoutedEventArgs e) => Open(false);
    private void Example_Click(object sender, RoutedEventArgs e) => OpenMap("3778678");

    private void Open(bool map)
    {
        var id = PlaylistAddress.Parse(Address.Text);
        if (id == null)
        {
            Hint.Visibility = Visibility.Visible;
            Address.Focus(FocusState.Programmatic);
            return;
        }
        if (map) OpenMap(id);
        else Common.NavigatePage(typeof(SongListDetail), id);
    }

    private static void OpenMap(string id) => Common.NavigatePage(typeof(MusicAtlasPage), new NCPlayList
    {
        plid = id, name = id == "3778678" ? "热歌榜" : "歌单 " + id
    });
}
