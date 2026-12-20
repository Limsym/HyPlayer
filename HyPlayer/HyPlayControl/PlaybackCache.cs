using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

// A cache hit is possible only after the provider authorizes this exact track and quality.
// An interrupted download is never a playable cache entry. Do not trust unscoped legacy files.
internal static class PlaybackCache
{
    internal const long MaxBytes = 256L * 1024 * 1024;
    internal const ulong MaxPreloadBytes = 48UL * 1024 * 1024;

    internal static bool Eligible(string owner, string id, string level, long size, bool trial) =>
        !trial && size > 0 && size <= MaxBytes && MusicAtlasId.IsValid(id) &&
        (owner == "guest" || MusicAtlasId.IsValid(owner)) &&
        !string.IsNullOrEmpty(level) && level.Length <= 24 &&
        level.All(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9');

    internal static async Task<StorageFile> GetAsync(StorageFolder root, string owner, string id, string level,
        long expected, bool trial, Func<StorageFile, CancellationToken, Task> download, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (root == null || !Eligible(owner, id, level, expected, trial)) return null;
        StorageFile temp = null;
        try
        {
            var cache = await root.CreateFolderAsync("HyPlayer-Audio-v2", CreationCollisionOption.OpenIfExists);
            var folder = await cache.CreateFolderAsync(owner, CreationCollisionOption.OpenIfExists);
            var name = id + "-" + level + ".cache";
            var hit = await folder.TryGetItemAsync(name) as StorageFile;
            if (hit != null && (await hit.GetBasicPropertiesAsync()).Size == (ulong)expected)
            {
                token.ThrowIfCancellationRequested();
                return hit;
            }
            token.ThrowIfCancellationRequested();
            temp = await folder.CreateFileAsync(Guid.NewGuid().ToString("N") + ".part", CreationCollisionOption.FailIfExists);
            token.ThrowIfCancellationRequested();
            await download(temp, token);
            token.ThrowIfCancellationRequested();
            if ((await temp.GetBasicPropertiesAsync()).Size != (ulong)expected) return null;
            token.ThrowIfCancellationRequested();
            await temp.RenameAsync(name, NameCollisionOption.ReplaceExisting);
            var committed = temp;
            temp = null;
            token.ThrowIfCancellationRequested();
            return committed;
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            // A full disk, unavailable folder, or failed download is not a provider rejection.
            // The caller still has the already validated URL and may stream it once.
            return null;
        }
        finally
        {
            if (temp != null)
            {
                try { await temp.DeleteAsync(StorageDeleteOption.PermanentDelete); }
                catch (Exception) { /* Only our own incomplete temporary file can remain. */ }
            }
        }
    }
}
