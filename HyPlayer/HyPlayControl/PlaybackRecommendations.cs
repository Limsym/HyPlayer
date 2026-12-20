using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Classes;

namespace HyPlayer.HyPlayControl;

public static partial class HyPlayList
{
    private static PlaybackFeed<HyPlayItem> _feed;
    private static int _requestingFeed;

    // Starting the feed is a source change. Fetch a valid song before publishing. At the end
    // of the last row, obtain another batch instead of wrapping to the beginning and playing it twice.
    internal static async Task RequestFeedAsync(bool enter)
    {
        if (enter && Common.IsInFm)
        {
            if (!CanPause && !_waitingForFeed) await SongFadeRequest(SongFadeEffectType.PlayFadeIn);
            return;
        }
        if (!enter && !Common.IsInFm) return;
        if (!enter && NowPlaying >= 0 && NowPlaying + 1 < List.Count)
        {
            SongMoveTo(NowPlaying + 1);
            return;
        }
        if (!enter && Sources.Loading) return;
        if (Interlocked.Exchange(ref _requestingFeed, 1) != 0) return;
        var account = Common.AccountVersion;
        var intent = PlaybackIntent;
        var queue = RestoreVersion;
        var session = _feed;
        var request = Sources.Begin();
        var dj = Common.Setting.useAiDj;
        bool Current() => !request.Token.IsCancellationRequested && account == Common.AccountVersion &&
            intent == PlaybackIntent && queue == RestoreVersion && Common.IsInFm != enter && ReferenceEquals(session, _feed);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var rows = await PersonalFM.FetchAsync(enter, dj, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (!Current()) return;
            var batch = PlaybackFeed<HyPlayItem>.Prepare(rows, row => row.PlayItem?.Id,
                enter ? null : NowPlayingItem?.PlayItem?.Id);
            if (batch.Count == 0)
            {
                Common.AddToTeachingTipLists("私人 FM 暂无新歌，已保留当前队列。");
                return;
            }
            if (!Current()) return;
            if (enter)
            {
                _feed = new PlaybackFeed<HyPlayItem>(List, ShuffleList, NowPlaying, DisplayPosition,
                    PlaySourceId, account, _suppressHistory);
                List.Clear();
            }
            Common.IsInFm = true;
            PlaySourceId = "fm";
            ShuffleList.Clear();
            ShufflingIndex = -1;
            NowPlaying = PlaybackFeed<HyPlayItem>.Append(List, batch);
            QueueChanged();
            _ = Common.Invoke(() => OnPlayListAddDone?.Invoke());
            SongMoveTo(NowPlaying);
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("私人 FM 未能载入，请稍后重试。");
        }
        finally
        {
            Sources.Finish(request);
            Interlocked.Exchange(ref _requestingFeed, 0);
        }
    }

    private static bool _waitingForFeed => Volatile.Read(ref _requestingFeed) != 0;

    private static void DiscardFeed()
    {
        _feed = null;
        Common.IsInFm = false;
    }

    internal static void ExitFeed()
    {
        if (!Common.IsInFm) return;
        var previous = _feed;
        Sources.Invalidate();
        DiscardFeed();
        Loads.Invalidate();
        Failures.Reset();
        _resumeItem = null;
        DetachSource();
        List.Clear();
        ShuffleList.Clear();
        ShufflingIndex = NowPlaying = -1;
        PlaySourceId = "";
        if (previous != null && previous.Account == Common.AccountVersion)
        {
            List.AddRange(previous.Previous);
            NowPlaying = previous.Index;
            PlaySourceId = previous.Origin;
            if (NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating)
            {
                if (previous.Order.Length == List.Count) ShuffleList.AddRange(previous.Order);
                else lock (QueueRandom) ShuffleList.AddRange(PlaybackOrder.Shuffle(List.Count, NowPlaying, QueueRandom));
                ShufflingIndex = ShuffleList.IndexOf(NowPlaying);
            }
        }
        QueueChanged();
        _suppressHistory = previous?.HistorySuppressed ?? true;
        if (NowPlaying >= 0 && NowPlaying < List.Count) PreviewSlot(NowPlaying, previous.Position);
        else
        {
            ClearPresentation(false);
            OnSongRemoveAll?.Invoke();
            OnSelectionPreview?.Invoke(NowPlayingItem);
        }
        _ = Common.Invoke(() => OnPlayListAddDone?.Invoke(ShuffleList.Count > 0));
    }
}
