using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Playback;
using Windows.Storage;
using HyPlayer.Classes;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

public static partial class HyPlayList
{
    private static readonly SemaphoreSlim HistoryGate = new(1, 1);
    private static readonly Lazy<PlaybackJournal> Journal = new(() => new PlaybackJournal(ApplicationData.Current.LocalCacheFolder));
    private static long _queueVersion;
    private static long _restoreVersion;
    private static long _lastSavedVersion = -1;
    private static string _queueOwner;
    private static PlaybackQueueSnapshot _checkpoint;
    private static int _writtenSlot = -1;
    private static long _writtenTime;
    private static bool _writtenAdvanced;
    private static bool _suppressHistory;
    private static bool _checkpointFailed;
    private static HyPlayItem _resumeItem;
    private static TimeSpan _resumePosition;

    // UI-only selection while opening, stopped, restored or cleared. Scrobbling and the
    // listening history observe actual playback, never these previews.
    internal static event PlayItemChangeEvent OnSelectionPreview;

    internal static TimeSpan DisplayPosition =>
        _resumeItem != null && ReferenceEquals(_resumeItem, NowPlayingItem) ? _resumePosition :
        Player?.Source != null ? Player.PlaybackSession.Position : TimeSpan.Zero;

    private static void QueueChanged()
    {
        Interlocked.Increment(ref _queueVersion);
        Interlocked.Increment(ref _restoreVersion);
        if (List.Count == 0) return;
        _queueOwner = Common.PlaybackOwner;
        _suppressHistory = false;
    }

    private static void SelectionRequested(HyPlayItem target)
    {
        Interlocked.Increment(ref _restoreVersion);
        if (!ReferenceEquals(target, _resumeItem)) _resumeItem = null;
        if (_queueOwner == null) _queueOwner = Common.PlaybackOwner;
        _suppressHistory = false;
    }

    private static void OnResumeMediaOpened(MediaPlayer sender, object args)
    {
        var expected = _resumeItem;
        if (expected == null || sender.Source == null || !ReferenceEquals(sender.Source, _mediaSource) ||
            !ReferenceEquals(expected, NowPlayingItem)) return;
        try
        {
            var session = sender.PlaybackSession;
            if (_resumePosition > TimeSpan.Zero && session.CanSeek)
                session.Position = PlaybackOrder.ClampSeek(_resumePosition, session.NaturalDuration);
            _resumeItem = null;
        }
        catch (Exception)
        {
            _resumeItem = null;
            Common.AddToTeachingTipLists("无法恢复上次进度", "本次将从头播放。");
        }
    }

    // Called on the UI thread by the existing one-second clock. Do not rewrite thousands of songs
    // when only playback time changed. Pausing and suspension force a final checkpoint.
    private static void CheckpointTick()
    {
        if (_suppressHistory || _queueOwner == null || NowPlaying < 0 || NowPlaying >= List.Count) return;
        if (!_checkpointFailed || DateTimeOffset.UtcNow >= _nextWrite)
            _ = SavePlaybackAsync();
    }
    private static DateTimeOffset _nextWrite;

    private static bool OnlineItem(HyPlayItem item) => item?.ItemType == HyPlayItemType.Netease &&
        item.PlayItem != null && !item.PlayItem.IsLocalFile && MusicAtlasId.IsValid(item.PlayItem.Id);

    private static void RecordWriteResult(bool saved)
    {
        if (!saved && !_checkpointFailed)
            Common.AddToTeachingTipLists("播放队列暂未保存", "请检查本机剩余空间。将自动重试。");
        _checkpointFailed = !saved;
        _nextWrite = DateTimeOffset.UtcNow.AddSeconds(30);
    }

    internal static async Task SavePlaybackAsync(bool force = false)
    {
        if (force) await HistoryGate.WaitAsync();
        else if (!await HistoryGate.WaitAsync(0)) return;
        try
        {
            var owner = Common.PlaybackOwner;
            var version = Interlocked.Read(ref _queueVersion);
            var slot = NowPlaying;
            if (_suppressHistory || _queueOwner != owner || Common.IsInFm ||
                slot < 0 || slot >= List.Count || List.Count > PlaybackQueueSnapshot.Maximum) return;
            var current = List[slot];
            if (!OnlineItem(current)) return;
            var id = current.PlayItem.Id;
            var time = ReferenceEquals(_resumeItem, current) ? (long)_resumePosition.TotalMilliseconds :
                (Player?.Source != null && ReferenceEquals(current, NowPlayingItem)) ? (long)Player.PlaybackSession.Position.TotalMilliseconds : 0L;
            var advanced = Common.Setting.advancedMusicHistoryStorage;
            var slotInFile = slot - (_checkpoint?.FirstSlot ?? 0);
            var same = version == _lastSavedVersion && _checkpoint?.Owner == owner && advanced == _writtenAdvanced &&
                slotInFile >= 0 && slotInFile < _checkpoint.Ids.Length && _checkpoint.Ids[slotInFile] == id;
            if (same && slot == _writtenSlot && (time == _writtenTime ||
                (!force && IsPlaying && Math.Abs(time - _writtenTime) < 15000))) return;
            if (same)
            {
                if (await Journal.Value.SaveCursorAsync(_checkpoint, slotInFile, id, time))
                {
                    _writtenSlot = slot;
                    _writtenTime = time;
                    RecordWriteResult(true);
                    return;
                }
                // One full write can repair an evicted cache or outdated revision.
                if (version != Interlocked.Read(ref _queueVersion) || owner != Common.PlaybackOwner || _suppressHistory) return;
            }
            var frozen = List.ToArray();
            // Offline local-file capabilities are not serializable online IDs. Keep the last
            // online selection intact when using a local file, FM or mixed playback.
            if (frozen.Any(item => !OnlineItem(item))) return;
            var shuffle = NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating
                ? ShuffleList.ToArray() : Array.Empty<int>();
            var origin = PlaySourceId == "atlas" ? "atlas" : "online";
            var next = await Task.Run(() => PlaybackQueueSnapshot.Create(owner, origin,
                frozen.Select(item => item.PlayItem.Id).ToArray(),
                frozen.Select(item => MusicAtlasSongs.FromSong(item.ToNCSong())), shuffle, slot, time, advanced));
            if (_suppressHistory || version != Interlocked.Read(ref _queueVersion) || owner != Common.PlaybackOwner) return;
            var saved = await Journal.Value.SaveAsync(next);
            RecordWriteResult(saved);
            if (!saved || owner != Common.PlaybackOwner || version != Interlocked.Read(ref _queueVersion)) return;
            _checkpoint = next;
            _lastSavedVersion = version;
            _writtenAdvanced = advanced;
            _writtenSlot = slot;
            _writtenTime = time;
        }
        catch (Exception) { RecordWriteResult(false); }
        finally { HistoryGate.Release(); }
    }

    internal static async Task<bool> ForgetPlaybackAsync()
    {
        var owner = Common.PlaybackOwner;
        Interlocked.Increment(ref _restoreVersion);
        Interlocked.Increment(ref _queueVersion);
        _suppressHistory = true;
        _checkpoint = null;
        await HistoryGate.WaitAsync();
        try { return await Journal.Value.ClearAsync(owner); }
        catch { return false; }
        finally { HistoryGate.Release(); }
    }

    internal static void EndPlaybackSession()
    {
        Interlocked.Increment(ref _restoreVersion);
        Interlocked.Increment(ref _queueVersion);
        _queueOwner = null;
        _checkpoint = null;
        _resumeItem = null;
        _suppressHistory = true;
        // Radio entries and DJ introductions can contain account-scoped URLs even without song IDs.
        bool Local(HyPlayItem item) => item?.PlayItem != null &&
            (item.PlayItem.IsLocalFile || item.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive);
        var playing = NowPlayingItem;
        if (List.All(Local) && (playing?.PlayItem == null || Local(playing))) return;
        Loads.Invalidate();
        var keepLocal = Local(playing) && List.Contains(playing);
        if (!keepLocal && Player != null) DetachSource();
        List.RemoveAll(item => !Local(item));
        DiscardFeed();
        NowPlaying = keepLocal ? List.IndexOf(playing) : -1;
        ShuffleList.Clear();
        ShufflingIndex = -1;
        PlaySourceId = List.Count == 0 ? "" : "local";
        if (!keepLocal)
        {
            ClearPresentation(false);
            OnSongRemoveAll?.Invoke();
            OnSelectionPreview?.Invoke(NowPlayingItem);
        }
        if (NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating && List.Count > 0)
            CreateShufflePlayLists();
        else OnPlayListAddDone?.Invoke();
        // The next account must issue a new selection before any of its history can be saved.
        _queueOwner = null;
        _suppressHistory = true;
    }

    internal static long RestoreVersion => Interlocked.Read(ref _restoreVersion);

    internal static async Task RestorePlaybackAsync()
    {
        if (Player == null || Player.Source != null || List.Count != 0 || PlaySourceId == "local" || Common.IsInFm ||
            System.Threading.Volatile.Read(ref _localOpens) != 0) return;
        var intent = Interlocked.Increment(ref _restoreVersion);
        var owner = Common.PlaybackOwner;
        try
        {
            var row = await Journal.Value.LoadAsync(owner, Common.Setting.advancedMusicHistoryStorage);
            if (row == null || List.Count != 0 || Player.Source != null || PlaySourceId == "local") return;
            PresentQueue(row, intent);
        }
        catch (Exception) { /* An unavailable cache must not block login or user playback. */ }
    }

    internal static bool PresentQueue(PlaybackQueueSnapshot row, long intent)
    {
        if (row == null || intent != RestoreVersion || row.Owner != Common.PlaybackOwner) return false;
        var next = row.Ids.Select(id => LoadNcPlayItem(NCSongToPlayItem(MusicAtlasSongs.ToSong(id, row.Find(id))))).ToList();
        if (intent != RestoreVersion || row.Owner != Common.PlaybackOwner) return false;
        Loads.Invalidate();
        Failures.Reset();
        DetachSource();
        ClearPresentation(false);
        List.Clear();
        List.AddRange(next);
        NowPlaying = row.Index;
        _resumeItem = next[row.Index];
        _resumePosition = TimeSpan.FromMilliseconds(row.PositionMs);
        DiscardFeed();
        PlaySourceId = row.Origin == "atlas" ? "atlas" : "restored";
        ShuffleList.Clear();
        ShufflingIndex = -1;
        var shuffle = NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating;
        if (shuffle)
        {
            if (PlaybackQueueSnapshot.Permutation(row.Shuffle, next.Count)) ShuffleList.AddRange(row.Shuffle);
            else lock (QueueRandom) ShuffleList.AddRange(PlaybackOrder.Shuffle(next.Count, row.Index, QueueRandom));
            ShufflingIndex = ShuffleList.IndexOf(row.Index);
        }
        QueueChanged();
        OnPlayListAddDone?.Invoke(shuffle);
        OnSelectionPreview?.Invoke(_resumeItem);
        return true;
    }
}
