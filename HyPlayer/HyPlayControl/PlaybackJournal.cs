using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

// The full selection is written only after a structural change. Small progress checkpoints are
// independent, atomic and generation-bound. Neither file contains playable URLs or a session.
internal sealed class PlaybackJournal
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StorageFolder _folder;
    private readonly Dictionary<string, string> _current = new(StringComparer.Ordinal);
    private const int CursorLimit = 2048;
    internal PlaybackJournal(StorageFolder folder) => _folder = folder ?? throw new ArgumentNullException(nameof(folder));

    internal static string FileName(string owner, bool cursor)
    {
        if (!PlaybackQueueSnapshot.ValidOwner(owner)) throw new InvalidOperationException("无效的播放历史账号。");
        return "hyplayer-queue-v1-" + owner + (cursor ? "-cursor" : "") + ".json";
    }

    private async Task<string> ReadFileAsync(string name, int limit)
    {
        var entry = await _folder.TryGetItemAsync(name);
        return entry is StorageFile file ? await MusicAtlasFiles.ReadTextAsync(file, limit) : null;
    }

    public async Task<PlaybackQueueSnapshot> LoadAsync(string owner, bool advanced)
    {
        await _gate.WaitAsync();
        try
        {
            var text = await ReadFileAsync(FileName(owner, false), MusicAtlasPlaylistCache.Limit);
            if (text == null) return null;
            string cursor = null;
            try { cursor = await ReadFileAsync(FileName(owner, true), CursorLimit); }
            catch (Exception) { /* Recover the position stored in the main file. */ }
            var entry = await Task.Run(() => PlaybackQueueSnapshot.Decode(owner, text, cursor, advanced));
            if (entry.RequiresRewrite) _current.Remove(owner);
            else _current[owner] = entry.Revision;
            return entry;
        }
        catch { return null; }
        finally { _gate.Release(); }
    }

    public async Task<bool> SaveAsync(PlaybackQueueSnapshot entry)
    {
        await _gate.WaitAsync();
        try
        {
            var text = await Task.Run(entry.Encode);
            await MusicAtlasFiles.ReplaceAsync(_folder, FileName(entry.Owner, false), text, MusicAtlasPlaylistCache.Limit);
            _current[entry.Owner] = entry.Revision;
            return true;
        }
        catch { return false; }
        finally { _gate.Release(); }
    }

    public async Task<bool> SaveCursorAsync(PlaybackQueueSnapshot entry, int slot, string id, long positionMs)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_current.TryGetValue(entry.Owner, out var revision) || revision != entry.Revision) return false;
            var cursor = entry.Cursor(slot, id, positionMs).Stringify();
            await MusicAtlasFiles.ReplaceAsync(_folder, FileName(entry.Owner, true), cursor, CursorLimit);
            return true;
        }
        catch { return false; }
        finally { _gate.Release(); }
    }

    public async Task<bool> ClearAsync(string owner)
    {
        await _gate.WaitAsync();
        try
        {
            _current.Remove(owner);
            foreach (var cursor in new[] { false, true })
            {
                var name = FileName(owner, cursor);
                if (await _folder.TryGetItemAsync(name) is StorageFile file)
                    await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            return true;
        }
        catch { return false; }
        finally { _gate.Release(); }
    }
}
