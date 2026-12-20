using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;

namespace HyPlayer.Pages;

// Use WinRT file handles so picker targets and the app-local folder follow the same UTF-8 rules.
internal static class MusicAtlasFiles
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static async Task<string> ReadTextAsync(StorageFile file, int limit)
    {
        using var input = await file.OpenStreamForReadAsync();
        using var data = new MemoryStream();
        var block = new byte[32768];
        while (true)
        {
            var count = await input.ReadAsync(block, 0, block.Length);
            if (count == 0) break;
            if (data.Length + count > limit) throw new InvalidOperationException("文件超过允许大小。");
            data.Write(block, 0, count);
        }
        return Utf8.GetString(data.ToArray()).TrimStart('\uFEFF');
    }

    // Publish a complete, verified file in the same directory. Never truncate the last good copy.
    public static async Task ReplaceAsync(StorageFolder folder, string name, string text, int limit)
    {
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length > limit) throw new InvalidOperationException("文件超过允许大小。");
        var staging = name + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var temp = await folder.CreateFileAsync(staging, CreationCollisionOption.FailIfExists);
        try
        {
            await FileIO.WriteBytesAsync(temp, bytes);
            if (!string.Equals(await ReadTextAsync(temp, limit), text, StringComparison.Ordinal))
                throw new IOException("保存后文件内容校验失败。");
            await temp.RenameAsync(name, NameCollisionOption.ReplaceExisting);
        }
        catch
        {
            try
            {
                if (temp.Name == staging) await temp.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch { /* Only the unique staging file is eligible for cleanup. */ }
            throw;
        }
    }
}
