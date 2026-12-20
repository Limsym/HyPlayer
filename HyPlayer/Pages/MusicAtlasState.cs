using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Storage;

namespace HyPlayer.Pages;

// Both WebViews share this gate. A stale editor receives the current document and cannot replace it.
internal static class MusicAtlasState
{
    private static readonly MusicAtlasStore Store = new(ApplicationData.Current.LocalFolder, async () =>
    {
        var source = await Package.Current.InstalledLocation.GetFileAsync(@"Assets\MusicAtlas\classifications.json");
        return await MusicAtlasStore.ReadFileAsync(source);
    });

    public static event Action<MusicAtlasDocument, object> Changed
    {
        add => Store.Changed += value;
        remove => Store.Changed -= value;
    }

    public static Task<MusicAtlasDocument> ReadAsync() => Store.ReadAsync();
    public static Task<MusicAtlasDocument> ReadFileAsync(StorageFile file, bool importing = false) =>
        MusicAtlasStore.ReadFileAsync(file, importing);
    public static Task<IReadOnlyList<MusicAtlasBackup>> BackupsAsync() => Store.BackupsAsync();
    public static Task<MusicAtlasDocument> CommitAsync(MusicAtlasDocument next, string revision, object source, bool importing) =>
        Store.CommitAsync(next, revision, source, importing);

    public static JsonObject Configuration(MusicAtlasDocument document)
    {
        var reply = document.Reply();
        if (!string.IsNullOrEmpty(Store.Notice)) reply["notice"] = JsonValue.CreateStringValue(Store.Notice);
        return reply;
    }

    public static Task<JsonObject> SaveAsync(JsonObject request, object source) =>
        Store.SaveMessageAsync(request, source);
}
