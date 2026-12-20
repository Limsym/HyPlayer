using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Provider;
using Windows.UI.Xaml.Controls;

namespace HyPlayer.Pages;

internal static class MusicAtlasTransfer
{
    public static async Task<string> RunAsync(string action, CancellationToken token)
    {
        var current = await MusicAtlasState.ReadAsync();
        token.ThrowIfCancellationRequested();
        if (action == "export")
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = "HyPlayer-分类-" + DateTime.Now.ToString("yyyy-MM-dd")
            };
            picker.FileTypeChoices.Add("JSON 分类文件", new List<string> { ".json" });
            var target = await picker.PickSaveFileAsync();
            if (target == null) return "";
            token.ThrowIfCancellationRequested();
            current = await MusicAtlasState.ReadAsync();
            token.ThrowIfCancellationRequested();
            CachedFileManager.DeferUpdates(target);
            FileUpdateStatus status;
            try { await FileIO.WriteTextAsync(target, current.Text); }
            finally { status = await CachedFileManager.CompleteUpdatesAsync(target); }
            if (status != FileUpdateStatus.Complete && status != FileUpdateStatus.CompleteAndRenamed)
                throw new InvalidOperationException("未完成导出，请检查目标位置。");
            return $"已导出 {current.Songs} 首歌曲的人工分类，不含账号和音频。";
        }
        var restore = action == "restoreBackup";
        MusicAtlasDocument incoming;
        var origin = "文件";
        if (restore)
        {
            var backups = await MusicAtlasState.BackupsAsync();
            token.ThrowIfCancellationRequested();
            var selectedIndex = 0;
            if (backups.Count > 1)
            {
                var which = new ContentDialog
                {
                    Title = "选择要预览的备份",
                    Content = $"{backups[0].Name}，{backups[0].Document.Songs} 首人工分类。\n" +
                              $"{backups[1].Name}，{backups[1].Document.Songs} 首人工分类。",
                    PrimaryButtonText = backups[0].Name,
                    SecondaryButtonText = backups[1].Name,
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Close
                };
                var decision = await which.ShowAsync();
                if (decision == ContentDialogResult.None) return "";
                if (decision == ContentDialogResult.Secondary) selectedIndex = 1;
            }
            origin = backups[selectedIndex].Name + "的备份";
            incoming = backups[selectedIndex].Document;
        }
        else
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".json");
            var input = await picker.PickSingleFileAsync();
            if (input == null) return "";
            token.ThrowIfCancellationRequested();
            incoming = await MusicAtlasState.ReadFileAsync(input, true);
        }
        token.ThrowIfCancellationRequested();
        var merged = current.Merge(incoming, out var added, out var conflicts);
        var preview = new ContentDialog
        {
            Title = restore ? "恢复分类备份" : "导入音乐地图分类",
            Content = $"本机 {current.Songs} 首，{origin} {incoming.Songs} 首，含 {incoming.Cleared} 个手动清空的维度。\n\n" +
                      $"合并会补入 {added} 项新分类，保留本机 {conflicts} 项冲突值和原有主页设置。继续前会自动备份。",
            PrimaryButtonText = "合并分类",
            SecondaryButtonText = "全部替换…",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = added > 0
        };
        var choice = await preview.ShowAsync();
        if (choice == ContentDialogResult.None) return "";
        token.ThrowIfCancellationRequested();
        var replace = choice == ContentDialogResult.Secondary;
        if (replace)
        {
            var confirm = new ContentDialog
            {
                Title = "替换全部分类与主页设置？",
                Content = "只保留所选文件中的分类，文件中没有的本机修改也会被移除。可从本次操作前的自动备份恢复。",
                PrimaryButtonText = "全部替换",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return "";
        }
        token.ThrowIfCancellationRequested();
        var selected = replace ? incoming : merged;
        var newer = await MusicAtlasState.CommitAsync(selected, current.Revision, null, true);
        if (newer != null) throw new InvalidOperationException("分类已在另一窗口变更，请重新预览。");
        return $"分类已更新，共 {selected.Songs} 首。已保留操作前的备份。";
    }
}
