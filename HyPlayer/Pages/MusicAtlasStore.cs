using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Data.Json;

namespace HyPlayer.Pages;

internal sealed class MusicAtlasBackup
{
    public string Name { get; }
    public MusicAtlasDocument Document { get; }
    public MusicAtlasBackup(string name, MusicAtlasDocument document)
    {
        Name = name;
        Document = document;
    }
}

// One instance per app folder. Both editors and the native import preview use its revision gate.
internal sealed class MusicAtlasStore
{
    internal const string Primary = "music-atlas-state-v4.json";
    internal const string Previous = "music-atlas-previous-v4.json";
    internal const string BeforeImport = "music-atlas-before-import-v4.json";
    private readonly StorageFolder _folder;
    private readonly Func<Task<MusicAtlasDocument>> _seed;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MusicAtlasDocument _state;
    private string _persisted;
    private bool _damaged;
    public string Notice { get; private set; }
    public event Action<MusicAtlasDocument, object> Changed;

    public MusicAtlasStore(StorageFolder folder, Func<Task<MusicAtlasDocument>> seed)
    {
        _folder = folder;
        _seed = seed;
    }

    public static async Task<MusicAtlasDocument> ReadFileAsync(StorageFile file, bool importing = false)
    {
        var text = await MusicAtlasFiles.ReadTextAsync(file, MusicAtlasDocument.Limit);
        return MusicAtlasDocument.Parse(text, importing);
    }

    private async Task<StorageFile> FindAsync(string name)
    {
        var item = await _folder.TryGetItemAsync(name);
        if (item != null && !(item is StorageFile)) throw new IOException("分类文件路径已被占用。");
        return item as StorageFile;
    }

    private async Task<MusicAtlasDocument> TryBackupAsync(string name)
    {
        try
        {
            var file = await FindAsync(name);
            return file == null ? null : await ReadFileAsync(file);
        }
        catch (Exception) { return null; }
    }

    private async Task LoadAsync()
    {
        var file = await FindAsync(Primary);
        if (file != null)
        {
            try
            {
                _persisted = await MusicAtlasFiles.ReadTextAsync(file, MusicAtlasDocument.Limit);
                _state = MusicAtlasDocument.Parse(_persisted);
                return;
            }
            catch (Exception) { _damaged = true; }
        }
        var fallback = await TryBackupAsync(Previous) ?? await TryBackupAsync(BeforeImport);
        _state = fallback ?? await _seed();
        if (_damaged)
            Notice = (fallback == null ? "原分类文件无法读取，已载入初始配置。" : "原分类文件无法读取，已从本机备份恢复。") +
                     "下次保存时会单独保留原文件。";
        else if (fallback != null) Notice = "原分类文件缺失，已从本机备份恢复。";
    }

    // An external transfer tool may replace the same file while a WebView is open. A valid external
    // snapshot becomes the new baseline. Unreadable changes must never be silently overwritten.
    private async Task<bool> RefreshAsync()
    {
        var file = await FindAsync(Primary);
        if (file == null)
        {
            if (_persisted != null || _damaged)
                throw new InvalidOperationException("原分类文件已被移动，请恢复文件或重新打开应用后再保存。");
            return false;
        }
        string disk;
        try { disk = await MusicAtlasFiles.ReadTextAsync(file, MusicAtlasDocument.Limit); }
        catch when (_damaged && _persisted == null) { return false; }
        if (string.Equals(disk, _persisted, StringComparison.Ordinal)) return false;
        MusicAtlasDocument external;
        try { external = MusicAtlasDocument.Parse(disk); }
        catch { throw new InvalidOperationException("本机分类文件已改变且无法读取，未覆盖。请先检查该文件。"); }
        _persisted = disk;
        _damaged = false;
        Notice = null;
        if (external.Text == _state.Text) return false;
        _state = external;
        return true;
    }

    public async Task<JsonObject> SaveMessageAsync(JsonObject request, object source)
    {
        var requestId = request.GetNamedString("requestId", "");
        try
        {
            if (string.IsNullOrEmpty(requestId) || requestId.Length > 64 || requestId.Any(c => c < '0' || c > '9')) throw new InvalidOperationException("缺少保存编号。");
            var next = MusicAtlasDocument.FromJson(request.GetNamedObject("state"));
            var newer = await CommitAsync(next, request.GetNamedString("baseRevision"), source, false);
            return newer?.Reply("conflict", requestId) ?? next.Reply("saved", requestId);
        }
        catch (Exception error)
        {
            var response = MusicAtlasDocument.Message("saveError", requestId);
            response["message"] = JsonValue.CreateStringValue(error is InvalidOperationException
                ? error.Message : "未能写入本机，请检查存储空间。修改仍在当前页面。");
            return response;
        }
    }

    public async Task<MusicAtlasDocument> ReadAsync()
    {
        MusicAtlasDocument result;
        var notify = false;
        await _gate.WaitAsync();
        try
        {
            if (_state == null) await LoadAsync();
            else notify = await RefreshAsync();
            result = _state;
        }
        finally { _gate.Release(); }
        if (notify) Publish(result, null);
        return result;
    }

    public async Task<IReadOnlyList<MusicAtlasBackup>> BackupsAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var choices = new List<MusicAtlasBackup>();
            var before = await TryBackupAsync(BeforeImport);
            var previous = await TryBackupAsync(Previous);
            if (before != null) choices.Add(new MusicAtlasBackup("导入或重置前", before));
            if (previous != null && !choices.Any(x => x.Document.Text == previous.Text))
                choices.Add(new MusicAtlasBackup("上次保存前", previous));
            if (choices.Count == 0) throw new InvalidOperationException("暂无可读取的分类备份。");
            return choices;
        }
        finally { _gate.Release(); }
    }

    private Task ReplaceAsync(string name, string text) =>
        MusicAtlasFiles.ReplaceAsync(_folder, name, text, MusicAtlasDocument.Limit);

    // A non-null return is the newer baseline that blocked the attempted write.
    public async Task<MusicAtlasDocument> CommitAsync(MusicAtlasDocument next, string revision, object source, bool importing)
    {
        MusicAtlasDocument conflict = null;
        await _gate.WaitAsync();
        try
        {
            if (_state == null) throw new InvalidOperationException("分类尚未初始化。");
            if (revision != _state.Revision) return _state;
            if (await RefreshAsync()) conflict = _state;
            else
            {
                if (_damaged)
                {
                    var damaged = await _folder.GetFileAsync(Primary);
                    await damaged.CopyAsync(_folder, Primary + ".damaged", NameCollisionOption.GenerateUniqueName);
                }
                await ReplaceAsync(Previous, _state.Text);
                if (importing || _state.Songs > 0 && next.Songs == 0)
                    await ReplaceAsync(BeforeImport, _state.Text);
                if (await RefreshAsync()) conflict = _state;
                else
                {
                    await ReplaceAsync(Primary, next.Text);
                    _persisted = next.Text;
                    _state = next;
                    _damaged = false;
                    Notice = null;
                }
            }
        }
        finally { _gate.Release(); }
        Publish(conflict ?? next, source);
        return conflict;
    }

    private void Publish(MusicAtlasDocument document, object source)
    {
        var changed = Changed;
        if (changed == null) return;
        foreach (Action<MusicAtlasDocument, object> listener in changed.GetInvocationList())
            try { listener(document, source); } catch { /* A closed window cannot invalidate a committed edit. */ }
    }
}
