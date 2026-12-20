using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.Pages;

namespace HyPlayer;

// Recent songs and search terms are scoped to the active account. Pre-6045 state is unscoped
// and may only be claimed explicitly by a signed-in user in the Recent page.
internal static class HistoryManagement
{
    private const string Imported = "history-v2-legacy-imported";
    private static readonly object Sync = new();
    private static long _clearVersion;
    private static string Key(string owner, bool songs) => "history-v2-" + owner + (songs ? "-songs" : "-queries");

    private static List<string> Read(string owner, bool songs)
    {
        lock (Sync)
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            if (!(settings[Key(owner, songs)] is ApplicationDataCompositeValue values)) return new List<string>();
            var result = new List<string>();
            for (var i = 0; i < Math.Min(32, values.Count); i++)
            {
                if (values.TryGetValue(i.ToString(), out var raw))
                    result.AddRange(PlaybackHistory.ReadRecent(raw as string, songs));
            }
            return PlaybackHistory.Clean(result, songs);
        }
    }

    private static void Write(string owner, bool songs, IEnumerable<string> items)
    {
        var parts = PlaybackHistory.EncodeRecent(items, songs);
        var value = new ApplicationDataCompositeValue();
        for (var i = 0; i < parts.Length; i++) value[i.ToString()] = parts[i];
        ApplicationData.Current.LocalSettings.Values[Key(owner, songs)] = value;
    }

    private static void Add(string text, bool songs)
    {
        try
        {
            var owner = Common.PlaybackOwner;
            lock (Sync)
            {
                var current = Read(owner, songs);
                current.Insert(0, text);
                Write(owner, songs, current);
            }
        }
        catch (Exception) { /* An unavailable settings store must not interrupt playback. */ }
    }

    public static void AddNCSongHistory(string id) => Add(id, true);
    public static void AddSearchHistory(string query) => Add(query, false);
    public static List<string> GetSearchHistory() => Read(Common.PlaybackOwner, false);

    public static async Task<bool> ClearHistory()
    {
        var owner = Common.PlaybackOwner;
        Interlocked.Increment(ref _clearVersion);
        try
        {
            lock (Sync)
            {
                var settings = ApplicationData.Current.LocalSettings.Values;
                settings.Remove(Key(owner, true));
                settings.Remove(Key(owner, false));
            }
            return await HyPlayList.ForgetPlaybackAsync();
        }
        catch { return false; }
    }

    private static async Task<List<MusicAtlasTrack>> Details(List<string> ids, CancellationToken token)
    {
        var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SongDetailApi,
            new SongDetailRequest { IdList = ids }, token);
        var result = new List<MusicAtlasTrack>();
        if (response.IsError || response.Value?.Songs == null) return result;
        foreach (var item in response.Value.Songs)
        {
            try
            {
                var track = MusicAtlasSongs.FromSong(item?.MapToNcSong());
                if (track != null) result.Add(track);
            }
            catch (Exception) { /* Preserve other songs on a partial response. */ }
        }
        return result;
    }

    public static async Task<List<NCSong>> GetNCSongHistory(CancellationToken token)
    {
        var owner = Common.PlaybackOwner;
        var session = Common.AccountVersion;
        var version = Interlocked.Read(ref _clearVersion);
        var ids = Read(owner, true);
        var results = await PlaybackHistory.ResolveAsync(ids, Details, token);
        if (session != Common.AccountVersion || owner != Common.PlaybackOwner || version != Interlocked.Read(ref _clearVersion))
            return new List<NCSong>();
        return ids.Select(id => MusicAtlasSongs.ToSong(id, results.TryGetValue(id, out var track) ? track : null)).ToList();
    }

    internal sealed class Legacy
    {
        public string Owner;
        public long Session;
        public long Version;
        public string[] Queue;
        public List<string> Recently;
        public List<string> Queries;
        public int Cursor;
        public bool Available => Session == Common.AccountVersion && Owner == Common.PlaybackOwner &&
            Version == Interlocked.Read(ref _clearVersion) && ApplicationData.Current.LocalSettings.Values[Imported] == null;
    }

    public static async Task<Legacy> InspectLegacyAsync()
    {
        if (!Common.Logined || Common.PlaybackOwner == "guest") return null;
        try
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            if (settings[Imported] != null) return null;
            var old = new Legacy
            {
                Owner = Common.PlaybackOwner, Session = Common.AccountVersion, Version = Interlocked.Read(ref _clearVersion),
                Recently = PlaybackHistory.ReadRecent(settings["songHistory"] as string, true),
                Queries = PlaybackHistory.ReadRecent(settings["searchHistory"] as string, false)
            };
            var saved = settings["curPlayingListHistory"] as string;
            int.TryParse(settings["nowSongPointer"]?.ToString(), out var cursor);
            string text = null;
            if (await ApplicationData.Current.LocalCacheFolder.TryGetItemAsync("songPlayHistory") is StorageFile file)
                text = await MusicAtlasFiles.ReadTextAsync(file, 1024 * 1024);
            old.Queue = PlaybackHistory.ReadLegacyIds(text, saved, Common.Setting.advancedMusicHistoryStorage);
            old.Cursor = cursor >= 0 && cursor < old.Queue.Length ? cursor : 0;
            if (!old.Available || old.Queue.Length + old.Recently.Count + old.Queries.Count == 0) return null;
            return old;
        }
        catch { return null; }
    }

    public static async Task<bool> ImportLegacyAsync(Legacy old, bool includeQueue, CancellationToken token)
    {
        var intent = HyPlayList.RestoreVersion;
        if (old == null || !old.Available) return false;
        PlaybackQueueSnapshot queue = null;
        if (includeQueue && old.Queue.Length > 0)
        {
            var advanced = Common.Setting.advancedMusicHistoryStorage;
            var selection = PlaybackQueueSnapshot.Create(old.Owner, "online", old.Queue, null, null, old.Cursor, 0, advanced);
            var results = await PlaybackHistory.ResolveAsync(selection.Ids, Details, token);
            if (!old.Available || intent != HyPlayList.RestoreVersion) return false;
            queue = PlaybackQueueSnapshot.Create(old.Owner, "online", selection.Ids, results.Values, null, selection.Index, 0, true);
        }
        token.ThrowIfCancellationRequested();
        if (!old.Available || (queue != null && intent != HyPlayList.RestoreVersion)) return false;
        lock (Sync)
        {
            if (old.Recently.Count > 0) Write(old.Owner, true, Read(old.Owner, true).Concat(old.Recently));
            if (old.Queries.Count > 0) Write(old.Owner, false, Read(old.Owner, false).Concat(old.Queries));
        }
        if (queue != null)
        {
            if (!HyPlayList.PresentQueue(queue, intent)) return false;
            await HyPlayList.SavePlaybackAsync(true);
        }
        if (!old.Available) return false;
        ApplicationData.Current.LocalSettings.Values[Imported] = true;
        return true;
    }
}
