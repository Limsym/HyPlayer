#region

using ALRC.Converters;
using AudioEffectComponent;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi.ApiContracts;
using Kawazu;
using LyricParser.Abstraction;
using LyricParser.Implementation;
using Microsoft.Toolkit.Uwp.Helpers;
using Microsoft.Toolkit.Uwp.Notifications;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using SemaphoreSlim = System.Threading.SemaphoreSlim;
using Interlocked = System.Threading.Interlocked;
using System.Threading.Tasks;
using System.Timers;
using Windows.Devices.Enumeration;
using Windows.Foundation.Collections;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using HyPlayer.NeteaseApi.ApiContracts.Album;
using HyPlayer.NeteaseApi.ApiContracts.Artist;
using HyPlayer.NeteaseApi.ApiContracts.DjChannel;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using Buffer = Windows.Storage.Streams.Buffer;
using LrcConverter = ALRC.Converters.LrcConverter;

#endregion

namespace HyPlayer.HyPlayControl;

public static partial class HyPlayList
{
    public delegate void LoginDoneEvent();

    public delegate void LyricChangeEvent();

    public delegate void LyricColorChangeEvent();

    public delegate void ManualSeekEvent(TimeSpan position);

    public delegate void LyricLoadedEvent();

    public delegate void MediaEndEvent(HyPlayItem hpi);

    //public delegate void PlayItemAddEvent(HyPlayItem playItem);
    //public static event PlayItemAddEvent OnPlayItemAdd; //此方法因为效率原因废弃
    public delegate void PauseEvent();

    public delegate void PlayEvent();


    /********        事件        ********/
    public delegate void PlayItemChangeEvent(HyPlayItem playItem);

    public delegate void PlayListAddDoneEvent(bool isShuffleTrigger = false);

    public delegate void PlayModeChangedEvent(PlayMode mode);

    public delegate void PlayPositionChangeEvent(TimeSpan position);

    public delegate void SongBufferEndEvent();

    public delegate void SongBufferStartEvent();

    public delegate void SongMoveNextEvent();

    public delegate void SongRemoveAllEvent();

    public delegate void TimerTicked();

    public delegate void VolumeChangeEvent(double newVolume);

    public delegate void SongLikeStatusChanged(bool isLiked);

    public delegate Task SongCoverChanged(int hashCode, IBuffer coverStream);

    public static int NowPlaying;
    private static readonly System.Timers.Timer SecTimer = new(1000); // 公用秒表
    public static readonly List<HyPlayItem> List = new();
    public static readonly List<int> ShuffleList = new();
    public static int ShufflingIndex = -1;
    public static LyricInfo LyricInfo = new();
    public static TimeSpan LyricOffset = TimeSpan.Zero;
    public static PropertySet AudioEffectsProperties = new PropertySet();

    /********        API        ********/
    public static MediaPlayer Player;
    public static SystemMediaTransportControls MediaSystemControls;
    private static SystemMediaTransportControlsDisplayUpdater _controlsDisplayUpdater;
    public static InMemoryRandomAccessStream CoverStream = new InMemoryRandomAccessStream();
    public static IBuffer CoverBuffer;

    public static RandomAccessStreamReference CoverStreamReference =
        RandomAccessStreamReference.CreateFromStream(CoverStream);

    public static int NowPlayingHashCode = 0;
    private static int _presentationGeneration;

    private static void ClearPresentation(bool loading)
    {
        NowPlayingHashCode = 0;
        LyricPos = 0;
        LyricInfo = new LyricInfo();
        if (loading) LyricInfo.Lyrics.Add(SongLyric.LoadingLyric);
        CoverBuffer = null;
        var old = CoverStream;
        CoverStream = new InMemoryRandomAccessStream();
        CoverStreamReference = RandomAccessStreamReference.CreateFromStream(CoverStream);
        try { old?.Dispose(); } catch (Exception) { }
        try
        {
            _controlsDisplayUpdater?.ClearAll();
            _controlsDisplayUpdater?.Update();
        }
        catch (Exception) { }
    }
    private static InMemoryRandomAccessStream _ncmPlayableStream = new();
    private static string _ncmPlayableStreamMIMEType = string.Empty;
    private static MediaSource _mediaSource;
    private static readonly SemaphoreSlim LoaderGate = new(1, 1);
    private static readonly Random QueueRandom = new();
    private static readonly PlaybackFailures Failures = new();
    private static readonly PlaybackRequests Loads = new();
    private static long _seekVersion;

    public static int LyricPos;

    public static string PlaySourceId;
    private static double _playerOutgoingVolume;

    private static PlaybackControls Transport;
    private static PlaybackFade Fade => Transport.Fade;
    public static bool FadeProcessStatus => Fade.Moving;
    public static bool AutoFadeProcessing => Fade.Automatic;
    public static FadeInOutState CurrentFadeInOutState => Fade.Rising ? FadeInOutState.FadeIn : FadeInOutState.FadeOut;
    internal static bool CanPause => Transport?.CanPause == true;
    internal static bool Preparing => Loads.Loading && Player?.Source == null;

    private static void PauseSelection()
    {
        if (Player.Source != null || NowPlaying < 0 || NowPlaying >= List.Count) return;
        var item = List[NowPlaying];
        if (!ReferenceEquals(item, _resumeItem)) _resumePosition = TimeSpan.Zero;
        _resumeItem = item;
        ClearPresentation(false);
        OnSelectionPreview?.Invoke(item);
    }

    public enum FadeInOutState
    {
        FadeIn = 0,
        FadeOut = 1
    };

    public enum SongChangeType
    {
        Previous = 0,
        Next = 1,
        None = -1
    }

    public enum SongFadeEffectType
    {
        PauseFadeOut = 1,
        PlayFadeIn = 2,
        AutoNextFadeOut = 3,
        UserNextFadeOut = 4,
        NextFadeIn = 5,
        AdvFadeOut = 6
    }

    public static double PlayerOutgoingVolume
    {
        get => _playerOutgoingVolume;
        set
        {
            _playerOutgoingVolume = PlaybackFade.Unit(value);
            Common.Setting.Volume = (int)(_playerOutgoingVolume * 100);
            OnVolumeChange?.Invoke(_playerOutgoingVolume);
            VolumeChangeProcess();
        }
    }


    /*********        基本       ********/
    public static PlayMode NowPlayType
    {
        private set
        {
            Common.Setting.songRollType = (int)value;
        }

        get => Common.IsInFm ? PlayMode.DefaultRoll : (PlayMode)Common.Setting.songRollType;
    }

    public static bool IsPlaying => Player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;

    public static StorageFile NowPlayingStorageFile { get; private set; }


    public static HyPlayItem NowPlayingItem
    {
        get
        {
            var source = _mediaSource;
            if (source != null && ReferenceEquals(Player?.Source, source) && source.IsOpen &&
                source.CustomProperties.TryGetValue("nowPlayingItem", out var current) && current is HyPlayItem playing)
                return playing;

            if (List.Count <= NowPlaying || NowPlaying < 0)
                return new HyPlayItem { ItemType = HyPlayItemType.Netease };
            return List[NowPlaying];
        }
    }

    public static event PlayItemChangeEvent OnPlayItemChange;

    public static event PauseEvent OnPause;

    public static event PlayEvent OnPlay;

    public static event PlayPositionChangeEvent OnPlayPositionChange;

    public static event VolumeChangeEvent OnVolumeChange;

    public static event PlayListAddDoneEvent OnPlayListAddDone;
    public static event PlayModeChangedEvent OnPlayModeChanged;

    public static event LyricLoadedEvent OnLyricLoaded;

    public static event LyricChangeEvent OnLyricChange;
    public static event LyricColorChangeEvent OnLyricColorChange;
    public static event ManualSeekEvent OnManualSeek;

    public static event MediaEndEvent OnMediaEnd;

    public static event LyricChangeEvent OnSongMoveNext;

    public static event LoginDoneEvent OnLoginDone;

    public static event TimerTicked OnTimerTicked;

    public static event SongRemoveAllEvent OnSongRemoveAll;

    public static event SongLikeStatusChanged OnSongLikeStatusChange;

    public static event SongCoverChanged OnSongCoverChanged;

    public static void InitializeHyPlaylist()
    {
        Player = new MediaPlayer
        {
            AutoPlay = false,
            IsLoopingEnabled = false
        };
        Transport = new PlaybackControls(Player, Loads, () => _playerOutgoingVolume);
        MediaSystemControls = SystemMediaTransportControls.GetForCurrentView();
        _controlsDisplayUpdater = MediaSystemControls.DisplayUpdater;
        Player.CommandManager.IsEnabled = Common.Setting.ancientSMTC;
        MediaSystemControls.IsPlayEnabled = true;
        MediaSystemControls.IsPauseEnabled = true;
        MediaSystemControls.IsNextEnabled = true;
        MediaSystemControls.IsPreviousEnabled = true;
        MediaSystemControls.IsEnabled = true;
        MediaSystemControls.ButtonPressed += SystemControls_ButtonPressed;
        MediaSystemControls.PlaybackStatus = MediaPlaybackStatus.Closed;
        Player.MediaOpened += OnResumeMediaOpened;
        Player.MediaEnded += Player_MediaEnded;
        Player.PlaybackSession.PlaybackStateChanged += Player_CurrentStateChanged;
        //Player.VolumeChanged += Player_VolumeChanged;
        Player.PlaybackSession.PositionChanged += PlaybackSession_PositionChanged;
        if (Common.Setting.progressInSMTC)
        {
            MediaSystemControls.PlaybackPositionChangeRequested += MediaSystemControls_PlaybackPositionChangeRequested;
            Player.PlaybackSession.PositionChanged += UpdateSmtcPosition;
        }

        Player.MediaFailed += PlayerOnMediaFailed;
        Player.SourceChanged += Player_SourceChanged;
        SecTimer.Elapsed += (sender, args) =>
        {
            if (Common.IsInBackground) CheckpointTick();
            else _ = Common.Invoke(() => OnTimerTicked?.Invoke());
        };
        SecTimer.Start();
        if (Common.Setting.highPreciseLyricTimer)
        {
            highTimer.Elapsed += (_, _) => { LoadLyricChange(); };
            highTimer.Start();
        }

        OnTimerTicked -= CheckpointTick;
        OnTimerTicked += CheckpointTick;
        if (!Common.Setting.EnableAudioGain) AudioEffectsProperties["AudioGain_Disabled"] = true;
        Player.AddAudioEffect(typeof(AudioGainEffect).FullName, true, AudioEffectsProperties);
        Common.IsInFm = false;
    }

    public static void Seek(TimeSpan targetTimeSpan)
    {
        Interlocked.Increment(ref _seekVersion);
        Transport.CancelTail();
        if (Player.Source == null && _resumeItem != null && ReferenceEquals(_resumeItem, NowPlayingItem))
        {
            _resumePosition = PlaybackOrder.ClampSeek(targetTimeSpan, TimeSpan.FromMilliseconds(_resumeItem.PlayItem.LengthInMilliseconds));
            OnManualSeek?.Invoke(_resumePosition);
            return;
        }
        var position = PlaybackOrder.ClampSeek(targetTimeSpan, Player.PlaybackSession.NaturalDuration);
        Player.PlaybackSession.Position = position;
        OnManualSeek?.Invoke(position);
    }

    public static void FireLyricColorChangeEvent()
    {
        OnLyricColorChange?.Invoke();
    }

    public static void UpdateSmtcPosition(MediaPlaybackSession sender, object args)
    {
        MediaSystemControls.PlaybackRate = Player.PlaybackSession.PlaybackRate;
        MediaSystemControls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            Position = Player.PlaybackSession.Position,
            MinSeekTime = TimeSpan.Zero,
            MaxSeekTime = Player.PlaybackSession.NaturalDuration,
            EndTime = Player.PlaybackSession.NaturalDuration
        });
    }

    public static void MediaSystemControls_PlaybackPositionChangeRequested(SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        Seek(args.RequestedPlaybackPosition);
    }


    public static void ChangePlayMode(PlayMode playMode)
    {
        NowPlayType = playMode;
        if (playMode == PlayMode.Shuffled)
        {
            if (Common.Setting.shuffleNoRepeating)
            {
                CreateShufflePlayLists(NowPlayingItem?.PlayItem?.Id ?? "-1");
            }
            else
            {
                ShuffleList.Clear();
                ShuffleList.AddRange(Enumerable.Range(0, List.Count));
            }
        }
        else
        {
            ShuffleList.Clear();
        }

        if (playMode != PlayMode.Shuffled || !Common.Setting.shuffleNoRepeating)
        {
            ShufflingIndex = -1;
            QueueChanged();
            _ = Common.Invoke(() => OnPlayListAddDone?.Invoke());
        }
        OnPlayModeChanged?.Invoke(playMode);
    }

    public static void LoginDoneCall()
    {
        _ = Common.Invoke(() => { OnLoginDone?.Invoke(); });
    }


    private sealed class TrialOnlyException : InvalidOperationException
    {
        public TrialOnlyException() : base("当前歌曲仅提供试听。") { }
    }

    private static void ReportPlaybackFailure(HyPlayItem item, string reason, bool canAdvance)
    {
        if (NowPlaying < 0 || NowPlaying >= List.Count || !ReferenceEquals(List[NowPlaying], item)) return;
        var title = item?.PlayItem?.Name ?? "当前歌曲";
        var current = NowPlaying;
        var shuffled = ShufflingIndex;
        var move = false;
        if (canAdvance && NowPlayType != PlayMode.SinglePlay && List.Count > 1)
        {
            MoveSongPointer(true);
            move = Failures.MayAdvance(current, NowPlaying, List.Count);
            if (!move) { NowPlaying = current; ShufflingIndex = shuffled; }
        }
        Common.ErrorMessageList.Add($"歌曲播放失败: {title}\n{reason}");
        Common.AddToTeachingTipLists(move ? "未能播放，已切至下一首" : "未能播放，已停止自动切歌", $"{title}\n{reason}");
        if (!move)
        {
            // Preserve a usable retry target instead of leaving the previous title above a dead source.
            var position = ReferenceEquals(item, _resumeItem) ? _resumePosition :
                Player.Source != null && ReferenceEquals(item, NowPlayingItem) ? Player.PlaybackSession.Position : TimeSpan.Zero;
            PreviewSlot(current, position);
            return;
        }
        OnSongMoveNext?.Invoke();
        if (NowPlaying >= 0 && NowPlaying < List.Count) _ = LoadPlayerSong(List[NowPlaying]);
    }

    private static async void PlayerOnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        var source = _mediaSource;
        if (source == null || !ReferenceEquals(sender.Source, source) || Loads.Paused || Loads.Recovering) return;
        var version = Loads.Version;
        var seek = Interlocked.Read(ref _seekVersion);
        var item = NowPlayingItem;
        bool Current() => version == Loads.Version && !Loads.Paused && ReferenceEquals(Player.Source, source) &&
                          ReferenceEquals(NowPlayingItem, item) && NowPlaying >= 0 && NowPlaying < List.Count &&
                          ReferenceEquals(List[NowPlaying], item);
        if (!Current()) return;
        var code = unchecked((uint)(args.ExtendedErrorCode?.HResult ?? 0));
        if (code == 0xC00D36FA)
        {
            ReportPlaybackFailure(item, "无法创建媒体接收器，请检查声音输出设备。", false);
            return;
        }
        if ((code == 0x80004004 || code == 0xC00D36BB || code == 0x80004005) && Loads.TryRecover(version))
        {
            try
            {
                var position = Player.PlaybackSession.Position;
                await Task.Delay(750);
                if (!Current() || seek != Interlocked.Read(ref _seekVersion)) return;
                Player.Source = source;
                if (!Current()) return;
                if (Player.PlaybackSession.CanSeek)
                    Player.PlaybackSession.Position = PlaybackOrder.ClampSeek(position, Player.PlaybackSession.NaturalDuration);
                if (Current()) Player.Play();
                return;
            }
            catch (Exception) { /* One attempt per selection. */ }
            finally { Loads.FinishRecovery(version); }
        }
        if (Current()) ReportPlaybackFailure(item, "音频播放错误，请检查网络或输出设备。", false);
    }

    public static async Task PickLocalFile()
    {
        var fop = new FileOpenPicker();
        fop.FileTypeFilter.Add(".flac");
        fop.FileTypeFilter.Add(".mp3");
        fop.FileTypeFilter.Add(".ncm");
        fop.FileTypeFilter.Add(".ape");
        fop.FileTypeFilter.Add(".m4a");
        fop.FileTypeFilter.Add(".wav");


        try
        {
            var files = await fop.PickMultipleFilesAsync();
            if (files != null && files.Count > 0) await OpenLocalFilesAsync(files, append: true);
        }
        catch (Exception) { Common.AddToTeachingTipLists("未能打开文件选择器，请稍后重试。"); }
    }

    private static int _localOpens;

    internal static async Task OpenLocalFilesAsync(IEnumerable<StorageFile> files, bool append)
    {
        if (files == null) return;
        var chosen = files.Where(file => file != null).ToList();
        if (chosen.Count == 0) return;
        var pending = Sources.Begin();
        var queue = Interlocked.Increment(ref _restoreVersion);
        var intent = PlaybackIntent;
        bool Current() => !pending.Token.IsCancellationRequested && queue == RestoreVersion && intent == PlaybackIntent;
        var prepared = new List<HyPlayItem>(chosen.Count);
        Interlocked.Increment(ref _localOpens);
        try
        {
            foreach (var file in chosen)
            {
                if (!Current()) return;
                try
                {
                    prepared.Add(await ReadSelectedFile(file, pending.Token));
                }
                catch (Exception) when (!Current()) { return; }
                catch (Exception) { /* A missing file does not discard the other selections. */ }
            }
            if (!Current()) return;
            prepared.RemoveAll(item => item?.PlayItem == null);
            if (prepared.Count == 0)
            {
                Common.AddToTeachingTipLists("没有可读的音频文件，已保留原播放队列。");
                return;
            }
            if (prepared.Count != chosen.Count)
                Common.AddToTeachingTipLists($"已跳过 {chosen.Count - prepared.Count} 个无法读取的文件。");
            PlayLocalRows(prepared, 0, append);
        }
        finally
        {
            Interlocked.Decrement(ref _localOpens);
            Sources.Finish(pending);
        }
    }

    private static async Task<HyPlayItem> ReadSelectedFile(StorageFile file, System.Threading.CancellationToken token)
    {
        if (Path.GetExtension(file.Path) == ".ncm")
        {
            //脑残Music
            using var stream = await file.OpenStreamForReadAsync();
            if (NCMFile.IsCorrectNCMFile(stream))
            {
                var Info = NCMFile.GetNCMMusicInfo(stream);
                var hyitem = new HyPlayItem
                {
                    ItemType = HyPlayItemType.Netease,
                    PlayItem = new PlayItem
                    {
                        DontSetLocalStorageFile = file,
                        Album = new NCAlbum
                        {
                            name = Info.album,
                            id = Info.albumId.ToString(),
                            cover = Info.albumPic
                        },
                        Url = file.Path,
                        SubExt = Info.format,
                        Bitrate = Info.bitrate,
                        IsLocalFile = true,
                        Type = HyPlayItemType.Netease,
                        LengthInMilliseconds = Info.duration,
                        Id = Info.musicId.ToString(),
                        TrackId = -1,
                        CDName = "01",
                        Artist = null,
                        /*
                        size = sf.GetBasicPropertiesAsync()
                            .GetAwaiter()
                            .GetResult()
                            .Size.ToString(),
                        */
                        Name = Info.musicName,
                        InfoTag = file.Provider.DisplayName + " NCM"
                    }
                };
                hyitem.PlayItem.Artist = Info.artist.Select(t => new NCArtist
                        { name = t[0].ToString(), id = t[1].ToString() })
                    .ToList();

                return hyitem;
            }
        }
        else
        {
            var item = await LoadStorageFile(file, false, token);
            // A temporary picker grant may not be reopenable by file system path.
            item.PlayItem.DontSetLocalStorageFile = file;
            return item;
        }
        return null;
    }

    internal static void PlayLocalRows(IList<HyPlayItem> rows, int selected, bool append = false)
    {
        if (rows == null || selected < 0 || selected >= rows.Count ||
            rows.Any(row => row?.PlayItem == null || !row.PlayItem.IsLocalFile)) return;
        var next = rows.ToList();
        if (append && Common.IsInFm) ExitFeed();
        var keep = !append && ReferenceEquals(NowPlayingItem, next[selected]) && Player.Source != null &&
                   ReferenceEquals(Player.Source, _mediaSource) &&
                   Player.PlaybackSession.PlaybackState is MediaPlaybackState.Playing or MediaPlaybackState.Paused;
        if (!keep) Loads.Invalidate();
        Failures.Reset();
        _resumeItem = null;
        if (!append) List.Clear();
        NowPlaying = List.Count + selected;
        List.AddRange(next);
        PlaySourceId = "local";
        SongAppendDone();
        if (!keep) SongMoveTo(NowPlaying);
        else if (!IsPlaying || Loads.Paused) _ = SongFadeRequest(SongFadeEffectType.PlayFadeIn);
    }

    private static async Task LoadLocalFile(HyPlayItem targetItem)
    {
        // 此处可以改进
        if (targetItem.PlayItem.DontSetLocalStorageFile?.FileType == ".ncm") throw new ArgumentException();
        if (targetItem.PlayItem.DontSetLocalStorageFile != null)
        {
            if (targetItem.ItemType != HyPlayItemType.LocalProgressive)
            {
                NowPlayingStorageFile = targetItem.PlayItem.DontSetLocalStorageFile;
            }
            else
            {
                NowPlayingStorageFile = targetItem.PlayItem.DontSetLocalStorageFile;
                var item = await LoadStorageFile(targetItem.PlayItem.DontSetLocalStorageFile);
                targetItem.ItemType = HyPlayItemType.Local;
                targetItem.PlayItem = item.PlayItem;
                targetItem.PlayItem.DontSetLocalStorageFile = NowPlayingStorageFile;
            }
        }
        else
        {
            NowPlayingStorageFile = await StorageFile.GetFileFromPathAsync(targetItem.PlayItem.Url);
        }


        //Player_SourceChanged(null, null);
    }

    public async static Task LoadNCMFile(HyPlayItem targetItem)
    {
        // 脑残Music解析
        using var stream = await targetItem.PlayItem.DontSetLocalStorageFile.OpenStreamForReadAsync();
        if (NCMFile.IsCorrectNCMFile(stream))
        {
            var info = NCMFile.GetNCMMusicInfo(stream);
            var coverArray = NCMFile.GetCoverByteArray(stream);
            var buffer = coverArray.AsBuffer();
            CoverBuffer = buffer;
            await CoverStream.WriteAsync(buffer);
            using var encStream = NCMFile.GetEncryptedStream(stream);
            encStream.Seek(0, SeekOrigin.Begin);
            var songDataStream = new InMemoryRandomAccessStream();
            var targetSongDataStream = songDataStream.AsStream();
            encStream.CopyTo(targetSongDataStream);
            _ncmPlayableStream = songDataStream;
            NowPlayingStorageFile = targetItem.PlayItem.DontSetLocalStorageFile;
            _ncmPlayableStreamMIMEType = MIMEHelper.GetNCMFileMimeType(info.format);
        }
    }

    /********        方法         ********/
    public static void SongAppendDone(string currentSongId = "-1")
    {
        DiscardFeed();
        QueueChanged();
        if (NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating)
        {
            CreateShufflePlayLists(currentSongId);
        }
        else
            _ = Common.Invoke(() => OnPlayListAddDone?.Invoke());
    }

    public static void SongMoveNext()
    {
        Failures.Reset();
        OnSongMoveNext?.Invoke();
        if (Common.IsInFm) { _ = RequestFeedAsync(false); return; }
        if (List.Count == 0) return;
        MoveSongPointer(true);
        if (NowPlaying >= 0 && NowPlaying < List.Count) _ = LoadPlayerSong(List[NowPlaying]);
    }

    public static void SongMovePrevious()
    {
        if (Common.IsInFm) { ExitFeed(); return; }
        if (List.Count == 0) return;
        Failures.Reset();
        if (NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating)
        {
            if (ShuffleList.Count != List.Count) CreateShufflePlayLists();
            if (--ShufflingIndex < 0) ShufflingIndex = ShuffleList.Count - 1;
            NowPlaying = ShuffleList[ShufflingIndex];
        }
        else NowPlaying = NowPlaying <= 0 ? List.Count - 1 : NowPlaying - 1;
        if (NowPlaying >= 0 && NowPlaying < List.Count) _ = LoadPlayerSong(List[NowPlaying]);
    }

    public static void SongMoveTo(int index)
    {
        if (index < 0 || index >= List.Count) return;
        Failures.Reset();
        NowPlaying = index;
        if (NowPlayType == PlayMode.Shuffled && Common.Setting.shuffleNoRepeating)
            ShufflingIndex = ShuffleList.IndexOf(index);
        _ = LoadPlayerSong(List[NowPlaying]);
    }

    private static int[] CurrentOrder()
    {
        if (NowPlayType != PlayMode.Shuffled || !Common.Setting.shuffleNoRepeating) return null;
        if (ShuffleList.Count != List.Count) CreateShufflePlayLists();
        return ShuffleList.ToArray();
    }

    private static void ApplyQueueEdit(QueueEdit<HyPlayItem> edit)
    {
        List.Clear();
        List.AddRange(edit.Items);
        NowPlaying = edit.Current;
        ShuffleList.Clear();
        if (edit.Shuffle != null) ShuffleList.AddRange(edit.Shuffle);
        ShufflingIndex = edit.ShuffledCurrent;
        Failures.Reset();
        QueueChanged();
        _ = Common.Invoke(() => OnPlayListAddDone?.Invoke(edit.Shuffle != null));
    }

    public static void ReverseQueue()
    {
        if (List.Count <= 1) return;
        ApplyQueueEdit(QueueEdit<HyPlayItem>.Reverse(List, CurrentOrder(), NowPlaying));
    }

    public static void PlayNext(IEnumerable<NCSong> songs)
    {
        var requested = songs.Where(song => song != null && song.IsAvailable)
            .Select(song => LoadNcPlayItem(NCSongToPlayItem(song))).ToList();
        if (requested.Count == 0) return;
        if (Common.IsInFm) ExitFeed();
        var current = NowPlaying >= 0 && NowPlaying < List.Count ? NowPlaying : -1;
        var change = QueueEdit<HyPlayItem>.PlayNext(List, CurrentOrder(), current, requested, item =>
            item?.PlayItem == null || item.PlayItem.IsLocalFile ? null : item.ItemType + ":" + item.PlayItem.Id);
        ApplyQueueEdit(change);
        if (current < 0 && List.Count > 0) PreviewSlot(0);
    }

    private static void PreviewSlot(int slot, TimeSpan position = default)
    {
        Loads.Pause();
        DetachSource();
        ClearPresentation(false);
        NowPlaying = slot;
        ShufflingIndex = ShuffleList.IndexOf(slot);
        _resumePosition = position;
        _resumeItem = List[slot];
        OnSelectionPreview?.Invoke(_resumeItem);
    }

    public static void RemoveSong(int index)
    {
        if (index < 0 || index >= List.Count) return;
        if (List.Count == 1) { ManualRemoveAllSong(); return; }
        var playingRemoved = index == NowPlaying;
        var paused = Loads.Paused || _resumeItem != null || Player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused;
        ApplyQueueEdit(QueueEdit<HyPlayItem>.Remove(List, CurrentOrder(), NowPlaying, index));
        if (!playingRemoved || NowPlaying < 0 || NowPlaying >= List.Count) return;
        if (paused) PreviewSlot(NowPlaying);
        else _ = LoadPlayerSong(List[NowPlaying]);
    }

    public static void ManualRemoveAllSong()
    {
        if (Common.IsInFm) { ExitFeed(); return; }
        RemoveAllSong();
        _ = ForgetPlaybackAsync();
    }

    public static void RemoveAllSong(bool resetPlaying = true)
    {
        Loads.Invalidate();
        Failures.Reset();
        _resumeItem = null;
        Interlocked.Increment(ref _restoreVersion);
        if (List.Count == 0) return;
        List.Clear();
        ShuffleList.Clear();
        ShufflingIndex = -1;
        if (resetPlaying)
        {
            DetachSource();
            ClearPresentation(false);
        }
        NowPlaying = -1;
        OnSongRemoveAll?.Invoke();
        if (resetPlaying) OnSelectionPreview?.Invoke(NowPlayingItem);
        SongAppendDone();
    }

    internal static void RefreshLike()
    {
        var id = NowPlayingItem?.PlayItem?.Id;
        OnSongLikeStatusChange?.Invoke(Common.LikedSongs.Contains(id));
    }

    public static async void LikeSong()
    {
        var item = NowPlayingItem;
        var song = item?.PlayItem?.Id;
        var owner = Common.PlaybackOwner;
        var session = Common.AccountVersion;
        if (item?.ItemType != HyPlayItemType.Netease || !Pages.MusicAtlasId.IsValid(song))
        {
            Common.AddToTeachingTipLists("当前曲目不支持红心。");
            return;
        }
        if (owner == "guest")
        {
            Common.AddToTeachingTipLists("请先登录再收藏歌曲。");
            return;
        }
        if (!Common.LikedSongs.Ready)
        {
            await Pages.BasePage.LoadMyLikelist();
            if (session != Common.AccountVersion || owner != Common.PlaybackOwner || !ReferenceEquals(item, NowPlayingItem)) return;
            if (!Common.LikedSongs.Ready)
            {
                Common.AddToTeachingTipLists("喜欢列表尚未就绪，请稍后重试。");
                return;
            }
        }

        var change = Common.LikedSongs.BeginChange(session, song);
        if (change == null) return;
        var success = false;
        try { success = await Api.LikeSong(change.Song, change.Like, owner); }
        catch (Exception) { /* Failure leaves the last confirmed state unchanged. */ }
        if (!Common.LikedSongs.Complete(change, success) && session == Common.AccountVersion && !success)
            Common.AddToTeachingTipLists("喜欢状态未更新，请稍后重试。");
        if (session == Common.AccountVersion && owner == Common.PlaybackOwner && NowPlayingItem?.PlayItem?.Id == song)
            RefreshLike();
    }

    /********        相关事件处理        ********/

    private static async void SystemControls_ButtonPressed(SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        switch (args.Button)
        {
            case SystemMediaTransportControlsButton.Play:
                //Player.Play();
                await SongFadeRequest(SongFadeEffectType.PlayFadeIn);
                break;
            case SystemMediaTransportControlsButton.Pause:
                //Player.Pause();
                await SongFadeRequest(SongFadeEffectType.PauseFadeOut);
                break;
            case SystemMediaTransportControlsButton.Previous:
                //SongMovePrevious();
                await SongFadeRequest(SongFadeEffectType.UserNextFadeOut, SongChangeType.Previous);
                break;
            case SystemMediaTransportControlsButton.Next:
                //SongMoveNext();
                await SongFadeRequest(SongFadeEffectType.UserNextFadeOut, SongChangeType.Next);
                break;
        }
    }

    private static void MoveSongPointer(bool realNext = false)
    {
        if (List.Count == 0) { NowPlaying = -1; return; }
        //首先切换指针到下一首要播放的歌
        switch (NowPlayType)
        {
            case PlayMode.DefaultRoll:
                //正常Roll的话,id++
                if (NowPlaying + 1 >= List.Count)
                    NowPlaying = 0;
                else
                    NowPlaying++;

                break;
            case PlayMode.Shuffled:
                // 随机播放
                if (Common.Setting.shuffleNoRepeating)
                {
                    // 新版乱序算法
                    if (ShuffleList.Count != List.Count) CreateShufflePlayLists();
                    if (++ShufflingIndex > List.Count - 1)
                        ShufflingIndex = 0;
                    NowPlaying = ShuffleList[ShufflingIndex];
                }
                else
                {
                    lock (QueueRandom) NowPlaying = QueueRandom.Next(List.Count);
                }

                break;
            case PlayMode.SinglePlay:
                if (realNext)
                {
                    if (NowPlaying + 1 >= List.Count)
                        NowPlaying = 0;
                    else
                        NowPlaying++;
                }

                break;
        }
    }

    private static void Player_MediaEnded(MediaPlayer sender, object args)
    {
        if (Loads.Paused || Loads.Loading || List.Count == 0 || sender.Source == null ||
            !ReferenceEquals(sender.Source, _mediaSource) || NowPlaying < 0 || NowPlaying >= List.Count ||
            !ReferenceEquals(List[NowPlaying], NowPlayingItem)) return;
        var version = Loads.Version;
        if (!Transport.Complete(_mediaSource, NowPlayingHashCode) || version != Loads.Version) return;
        OnMediaEnd?.Invoke(NowPlayingItem);
        if (version != Loads.Version || List.Count == 0) return;
        Failures.Reset();
        if (Common.IsInFm) { _ = RequestFeedAsync(false); return; }
        MoveSongPointer();
        if (NowPlaying >= 0 && NowPlaying < List.Count) _ = LoadPlayerSong(List[NowPlaying]);
    }

    public static void VolumeChangeProcess() => Transport?.RefreshVolume();

    internal static void PauseNow()
    {
        Transport.PauseNow();
        PauseSelection();
        _ = SavePlaybackAsync(true);
    }

    public static async Task SongFadeRequest(SongFadeEffectType effect,
        SongChangeType songChangeType = SongChangeType.Next)
    {
        if (Player == null) return;
        switch (effect)
        {
            case SongFadeEffectType.PauseFadeOut:
                if (await Transport.PauseAsync(Common.Setting.fadePauseTime))
                {
                    PauseSelection();
                    _ = SavePlaybackAsync(true);
                }
                break;
            case SongFadeEffectType.PlayFadeIn:
                if (Player.Source != null) await Transport.PlayAsync(false, Common.Setting.fadePauseTime);
                else if (!Loads.Loading && NowPlaying >= 0 && NowPlaying < List.Count)
                    await LoadPlayerSong(List[NowPlaying]);
                break;
            case SongFadeEffectType.NextFadeIn:
                await Transport.PlayAsync(true, Common.Setting.fadeNextTime);
                break;
            case SongFadeEffectType.UserNextFadeOut:
                if (songChangeType == SongChangeType.None || List.Count == 0) return;
                var seconds = Common.Setting.disableFadeWhenChangingSongManually ? 0 : Common.Setting.fadeNextTime;
                if (!await Transport.PrepareSkipAsync(seconds)) return;
                if (songChangeType == SongChangeType.Next) SongMoveNext();
                else SongMovePrevious();
                break;
            case SongFadeEffectType.AutoNextFadeOut:
            case SongFadeEffectType.AdvFadeOut:
                await Transport.UpdateTailAsync(Common.Setting.fadeNextTime, effect == SongFadeEffectType.AdvFadeOut);
                break;
        }
    }

    public static async Task LoadPlayerSong(HyPlayItem targetItem)
    {
        if (targetItem?.PlayItem == null) return;
        SelectionRequested(targetItem);
        var request = Loads.Begin();
        Fade.Reset(1);
        try
        {
            await LoaderGate.WaitAsync(request.Token);
            try
            {
                if (request.Version != Loads.Version || NowPlaying < 0 || NowPlaying >= List.Count ||
                    !ReferenceEquals(List[NowPlaying], targetItem)) return;
                await LoadMediaSource(targetItem, request);
            }
            finally { LoaderGate.Release(); }
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            // A newer selection can cancel a waiter before it ever acquires the player.
        }
        finally { Loads.Finish(request); }
    }

    private static async Task LoadMediaSource(HyPlayItem targetItem, PlaybackRequests.Request request)
    {
        var version = request.Version;
        var token = request.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            Player.Source = null;
            ReleaseMedia();
            ClearPresentation(true);
            if (OnlineItem(targetItem)) targetItem.PlayItem.QualityTag = null;
            OnSelectionPreview?.Invoke(targetItem);
            token.ThrowIfCancellationRequested();
            _ncmPlayableStream?.Dispose();
            _ncmPlayableStream = null;
            _ncmPlayableStreamMIMEType = string.Empty;
            AudioEffectsProperties["AudioGain_GainValue"] = 0f;

            switch (targetItem.ItemType)
            {
                case HyPlayItemType.Netease:
                case HyPlayItemType.Radio: //FM伪加载为普通歌曲
                    if (!targetItem.PlayItem.IsLocalFile)
                    {
                        await OpenOnlineSourceAsync(targetItem, request);
                        break;
                    }
                    goto case HyPlayItemType.Local;
                case HyPlayItemType.Local:
                case HyPlayItemType.LocalProgressive:
                    if (targetItem.PlayItem.DontSetLocalStorageFile == null && targetItem.PlayItem.Url != null)
                    {
                        targetItem.PlayItem.DontSetLocalStorageFile =
                            await StorageFile.GetFileFromPathAsync(targetItem.PlayItem.Url).AsTask(token);
                    }
                    token.ThrowIfCancellationRequested();
                    if (targetItem.PlayItem.DontSetLocalStorageFile == null)
                        throw new PlaybackMessage("本地文件不可用，请重新选择。");

                    if (targetItem.PlayItem.DontSetLocalStorageFile.FileType == ".ncm")
                    {
                        await LoadNCMFile(targetItem);
                        _mediaSource = MediaSource.CreateFromStream(_ncmPlayableStream, _ncmPlayableStreamMIMEType);
                    }
                    else
                    {
                        await LoadLocalFile(targetItem);
                        _mediaSource = MediaSource.CreateFromStorageFile(NowPlayingStorageFile);
                    }

                    break;
                default:
                    _mediaSource = null;
                    break;
            }

            token.ThrowIfCancellationRequested();
            if (_mediaSource == null) throw new PlaybackMessage("未找到可播放的音源。");
            if (!_mediaSource.IsOpen) await _mediaSource.OpenAsync().AsTask(token);
            token.ThrowIfCancellationRequested();
            if (version != Loads.Version || NowPlaying < 0 || NowPlaying >= List.Count ||
                !ReferenceEquals(List[NowPlaying], targetItem))
            {
                ReleaseMedia();
                return;
            }
            _mediaSource.CustomProperties.Add("nowPlayingItem", targetItem);
            var duration = _mediaSource.Duration?.TotalMilliseconds;
            if (duration > 0) targetItem.PlayItem.LengthInMilliseconds = duration.Value;
            NowPlayingHashCode = Interlocked.Increment(ref _presentationGeneration);
            MediaSystemControls.IsEnabled = true;
            Player.Source = _mediaSource;
        }
        catch (Exception e)
        {
            ReleaseMedia();
            if (version != Loads.Version || token.IsCancellationRequested) return;
            Player.Source = null;
            var local = targetItem.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive ||
                        targetItem.PlayItem.IsLocalFile;
            var reason = e is PlaybackMessage or TrialOnlyException ? e.Message :
                local ? "无法读取本地音频，请检查文件和访问权限。" :
                e is OperationCanceledException ? "音源加载超时，请重试。" : "音源加载失败，请检查网络或音频格式。";
            ReportPlaybackFailure(targetItem, reason, e is TrialOnlyException || local);
        }
    }

    private sealed class PlaybackMessage : InvalidOperationException
    {
        public PlaybackMessage(string message) : base(message) { }
    }

    public static async void Player_SourceChanged(MediaPlayer sender, object args)
    {
        var source = _mediaSource;
        if (source == null || !ReferenceEquals(sender.Source, source) || NowPlaying < 0 || NowPlaying >= List.Count) return;
        var current = NowPlayingItem;
        var song = current?.PlayItem;
        if (song == null || !ReferenceEquals(List[NowPlaying], current)) return;
        var generation = NowPlayingHashCode;
        bool Active() => ReferenceEquals(sender.Source, source) && ReferenceEquals(_mediaSource, source) &&
                         generation == NowPlayingHashCode && ReferenceEquals(current, NowPlayingItem);
        if (!Active() || !Transport.Attach(source, generation)) return;
        _ = SongFadeRequest(SongFadeEffectType.NextFadeIn);
        try
        {
            _controlsDisplayUpdater.Type = MediaPlaybackType.Music;
            var properties = _controlsDisplayUpdater.MusicProperties;
            properties.Artist = song.ArtistString ?? "";
            properties.AlbumTitle = song.AlbumString ?? "";
            properties.Title = song.Name ?? "";
            properties.TrackNumber = (uint)NowPlaying + 1;
            properties.AlbumTrackCount = (uint)List.Count;
            properties.Genres.Clear();
            _controlsDisplayUpdater.Thumbnail = null;
            if (current.ItemType == HyPlayItemType.Netease) properties.Genres.Add("NCM-" + song.Id);
            _controlsDisplayUpdater.Update();
        }
        catch (Exception) { /* SMTC is optional during suspension or audio device changes. */ }

        if (!Active()) return;
        AnnouncePlaying();
        // A slow or unavailable cover must not delay synchronized lyrics.
        _ = LoadLyrics(current, source);
        try
        {
            var stream = CoverStream;
            if (stream.Size == 0 && !Common.Setting.noImage) await RefreshAlbumCover();
            if (!Active() || !ReferenceEquals(stream, CoverStream)) return;
            if (stream.Size != 0 && CoverBuffer != null && !Common.Setting.noImage)
            {
                stream.Seek(0);
                _ = OnSongCoverChanged?.Invoke(generation, CoverBuffer);
            }
            stream.Seek(0);
            await RefreshTile(generation, current, stream);
            if (!Active() || !ReferenceEquals(stream, CoverStream) || stream.Size == 0 || Common.Setting.noImage) return;
            stream.Seek(0);
            _controlsDisplayUpdater.Thumbnail = CoverStreamReference;
            _controlsDisplayUpdater.Update();
        }
        catch (Exception) { /* The source may have changed while its image was loading. */ }
    }

    public static async Task RefreshAlbumCover()
    {
        var current = NowPlayingItem;
        var source = _mediaSource;
        var stream = CoverStream;
        var file = NowPlayingStorageFile;
        const int limit = 12 * 1024 * 1024;
        bool Active() => source != null && ReferenceEquals(Player.Source, source) && ReferenceEquals(stream, CoverStream) &&
                         ReferenceEquals(current, NowPlayingItem);
        try
        {
            if (current?.PlayItem == null || !Active()) return;
            IBuffer buffer;
            if (current.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive)
            {
                var pictures = current.PlayItem.LocalFileTag?.Pictures;
                if (Common.Setting.useTaglibPicture && pictures != null && pictures.Length > 0)
                {
                    var bytes = pictures[0].Data.Data;
                    if (bytes.Length == 0 || bytes.Length > limit) return;
                    buffer = bytes.AsBuffer();
                }
                else
                {
                    if (file == null) return;
                    using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 1024);
                    if (thumbnail == null || thumbnail.Size == 0 || thumbnail.Size > limit) return;
                    buffer = await thumbnail.ReadAsync(new Buffer((uint)thumbnail.Size), (uint)thumbnail.Size, InputStreamOptions.None);
                }
            }
            else
            {
                var url = current.PlayItem.Album?.cover;
                if (string.IsNullOrWhiteSpace(url)) return;
                var param = Common.IsInImmersiveMode ? StaticSource.PICSIZE_IMMERSIVEMODE_COVER : StaticSource.PICSIZE_AUDIO_PLAYER_COVER;
                var link = new Uri(url + (url.Contains("?") ? "&param=" : "?param=") + param);
                if ((link.Scheme != "https" && link.Scheme != "http") || !string.IsNullOrEmpty(link.UserInfo)) return;
                using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(12));
                using var response = await Common.HttpClient.GetAsync(link,
                    System.Net.Http.HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!Active() || !response.IsSuccessStatusCode || response.Content.Headers.ContentLength > limit) return;
                using var input = await response.Content.ReadAsStreamAsync();
                using var bytes = new MemoryStream();
                var block = new byte[32768];
                while (Active())
                {
                    var length = await input.ReadAsync(block, 0, block.Length, timeout.Token);
                    if (length <= 0) break;
                    if (bytes.Length + length > limit) return;
                    bytes.Write(block, 0, length);
                }
                if (bytes.Length == 0 || !Active()) return;
                buffer = bytes.ToArray().AsBuffer();
            }
            if (!Active() || buffer == null || buffer.Length == 0) return;
            stream.Size = 0;
            stream.Seek(0);
            await stream.WriteAsync(buffer);
            if (Active()) CoverBuffer = buffer;
        }
        catch (Exception) { /* No cover is preferable to the previous track's cover. */ }
    }

    private static void AnnouncePlaying()
    {
        var source = _mediaSource;
        var generation = NowPlayingHashCode;
        var item = NowPlayingItem;
        if (item?.PlayItem == null || NowPlaying < 0 || NowPlaying >= List.Count ||
            !ReferenceEquals(List[NowPlaying], item) || !Transport.FirstPlay(source, generation)) return;
        if (OnlineItem(item) && _queueOwner == Common.PlaybackOwner)
            HistoryManagement.AddNCSongHistory(item.PlayItem.Id);
        OnPlayItemChange?.Invoke(item);
    }

    public static async Task RefreshTile(int hashCode, HyPlayItem targetItem, IRandomAccessStream coverStream)
    {
        try
        {
            if (targetItem?.PlayItem == null || !Common.Setting.enableTile) return;
            string fileName = targetItem.PlayItem.IsLocalFile
                ? null
                : targetItem.PlayItem.Album.id;
            bool coverStreamIsAvailable = coverStream.Size != 0 && fileName != null && fileName != "0" &&
                                          NowPlayingHashCode == hashCode;
            bool localCoverIsAvailable = false;
            string downloadLink = string.Empty;
            if (Common.Setting.saveTileBackgroundToLocalFolder
                && Common.Setting.tileBackgroundAvailability
                && !targetItem.PlayItem.IsLocalFile
                && coverStreamIsAvailable)
            {
                downloadLink = targetItem.PlayItem.Album.cover;
                StorageFolder storageFolder =
                    await ApplicationData.Current.TemporaryFolder.CreateFolderAsync("LocalTileBackground",
                        CreationCollisionOption.OpenIfExists);
                var storageFile =
                    await storageFolder.CreateFileAsync(fileName + ".jpg", CreationCollisionOption.OpenIfExists);
                var properties = await storageFile.GetBasicPropertiesAsync();
                if (properties.Size == 0)
                {
                    using var outputStream = await storageFile.OpenAsync(FileAccessMode.ReadWrite);
                    BitmapDecoder decoder = await BitmapDecoder.CreateAsync(coverStream);
                    using var softwareBitmap = await decoder.GetSoftwareBitmapAsync();
                    BitmapEncoder encoder =
                        await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outputStream);
                    encoder.SetSoftwareBitmap(softwareBitmap);
                    await encoder.FlushAsync();
                    if (hashCode != NowPlayingHashCode)
                    {
                        await storageFile.DeleteAsync();
                    }
                    else
                    {
                        localCoverIsAvailable = true;
                    }
                }
                else
                {
                    localCoverIsAvailable = true;
                }
            }

            var cover = Common.Setting.tileBackgroundAvailability && !targetItem.PlayItem.IsLocalFile &&
                        localCoverIsAvailable
                ? new TileBackgroundImage()
                {
                    Source = Common.Setting.saveTileBackgroundToLocalFolder && coverStreamIsAvailable
                        ? "ms-appdata:///temp/LocalTileBackground/" + fileName + ".jpg"
                        : downloadLink,
                    HintOverlay = 50
                }
                : null;
            var tileContent = new TileContent()
            {
                Visual = new TileVisual()
                {
                    DisplayName = "HyPlayer 正在播放",
                    TileSmall = new TileBinding()
                    {
                        Content = new TileBindingContentAdaptive()
                        {
                            BackgroundImage = cover,
                        }
                    },
                    TileMedium = new TileBinding()
                    {
                        Branding = TileBranding.NameAndLogo,
                        Content = new TileBindingContentAdaptive()
                        {
                            BackgroundImage = cover,
                            Children =
                            {
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.Name,
                                    HintStyle = AdaptiveTextStyle.Base
                                },
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.ArtistString,
                                    HintStyle = AdaptiveTextStyle.CaptionSubtle,
                                    HintWrap = true,
                                    HintMaxLines = 2
                                },
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.AlbumString,
                                    HintStyle = AdaptiveTextStyle.CaptionSubtle,
                                    HintWrap = true,
                                    HintMaxLines = 2
                                }
                            }
                        }
                    },
                    TileWide = new TileBinding()
                    {
                        Branding = TileBranding.NameAndLogo,
                        Content = new TileBindingContentAdaptive()
                        {
                            BackgroundImage = cover,
                            Children =
                            {
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.Name,
                                    HintStyle = AdaptiveTextStyle.Base
                                },
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.ArtistString,
                                    HintStyle = AdaptiveTextStyle.CaptionSubtle,
                                    HintWrap = true,
                                    HintMaxLines = 3
                                },
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.AlbumString,
                                    HintStyle = AdaptiveTextStyle.CaptionSubtle
                                }
                            }
                        }
                    },
                    TileLarge = new TileBinding()
                    {
                        Branding = TileBranding.NameAndLogo,
                        Content = new TileBindingContentAdaptive()
                        {
                            BackgroundImage = cover,
                            Children =
                            {
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.Name,
                                    HintStyle = AdaptiveTextStyle.Base
                                },
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.ArtistString,
                                    HintStyle = AdaptiveTextStyle.CaptionSubtle,
                                    HintWrap = true,
                                    HintMaxLines = 3
                                },
                                new AdaptiveText()
                                {
                                    Text = targetItem?.PlayItem.AlbumString,
                                    HintStyle = AdaptiveTextStyle.CaptionSubtle
                                }
                            }
                        }
                    }
                }
            };

            // Create the tile notification
            var tileNotif = new TileNotification(tileContent.GetXml());

            // A delayed encoder may have completed after the next selection.
            if (hashCode == NowPlayingHashCode && ReferenceEquals(targetItem, NowPlayingItem))
                TileUpdateManager.CreateTileUpdaterForApplication().Update(tileNotif);
        }
        catch (Exception ex)
        {
            Common.AddToTeachingTipLists("更新磁贴时发生错误", ex.Message);
        }
    }

    private static async void PlaybackSession_PositionChanged(MediaPlaybackSession sender, object args)
    {
        if (sender.Position >= TimeSpan.FromSeconds(5) && IsPlaying) Failures.Reset();
        OnPlayPositionChange?.Invoke(Player.PlaybackSession.Position);
        LoadLyricChange();
        await CheckMediaTimeRemaining();
    }

    public static Task CheckMediaTimeRemaining() =>
        Transport.UpdateTailAsync(Common.Setting.fadeNextTime, Common.Setting.advFade);

    static Timer highTimer = new Timer(10);

    private static void LoadLyricChange()
    {
        var song = LyricInfo;
        var lines = song.Lyrics;
        if (lines.Count == 0 || Player?.Source == null) return;
        var previous = LyricPos;
        var next = PlaybackTimeline.Active(lines, line => line.LyricLine.StartTime,
            Player.PlaybackSession.Position - LyricOffset, previous);
        if (previous == next || !ReferenceEquals(song, LyricInfo)) return;
        LyricPos = next;
        OnLyricChange?.Invoke();
    }

    private static void Player_CurrentStateChanged(MediaPlaybackSession sender, object args)
    {
        if (!ReferenceEquals(Player?.PlaybackSession, sender)) return;
        var state = sender.PlaybackState;
        try
        {
            MediaSystemControls.PlaybackStatus = state switch
            {
                MediaPlaybackState.Playing => MediaPlaybackStatus.Playing,
                MediaPlaybackState.Paused => MediaPlaybackStatus.Paused,
                MediaPlaybackState.Opening or MediaPlaybackState.Buffering => MediaPlaybackStatus.Changing,
                _ => MediaPlaybackStatus.Stopped
            };
        }
        catch (Exception) { /* A suspended view can temporarily lack system controls. */ }
        if (state == MediaPlaybackState.Playing)
        {
            AnnouncePlaying();
            OnPlay?.Invoke();
        }
        else if (state == MediaPlaybackState.Paused) OnPause?.Invoke();
    }

    private static async Task LoadLyrics(HyPlayItem hpi, MediaSource source)
    {
        bool Current() => ReferenceEquals(Player.Source, source) && ReferenceEquals(_mediaSource, source) &&
                          ReferenceEquals(NowPlayingItem, hpi);

        void Present(PureLyricInfo parsed, List<SongLyric> lines)
        {
            if (!Current()) return;
            if (lines.Count == 0) lines.Add(SongLyric.NoLyric);
            if (lines[0].LyricLine.StartTime > TimeSpan.Zero)
                lines.Insert(0, new SongLyric { LyricLine = new LrcLyricsLine("", TimeSpan.Zero) });
            var next = new LyricInfo
            {
                Lyrics = lines, LyricMetadata = parsed.LyricMetadata,
                SongMetadata = parsed.SongMetadata, PureLyricInfo = parsed
            };
            if (!Current()) return;
            LyricPos = 0;
            LyricInfo = next;
            LyricPos = PlaybackTimeline.Active(lines, line => line.LyricLine.StartTime,
                Player.PlaybackSession.Position - LyricOffset, 0);
            OnLyricLoaded?.Invoke();
            OnLyricChange?.Invoke();
        }

        if (!Current()) return;
        var parsed = new PureLyricInfo();
        try
        {
            if (hpi.ItemType == HyPlayItemType.Netease)
                parsed = await LoadNcLyric(hpi);
            else if (hpi.ItemType == HyPlayItemType.Local && !string.IsNullOrEmpty(hpi.PlayItem.Url))
                parsed.PureLyrics = await FileIO.ReadTextAsync(
                    await StorageFile.GetFileFromPathAsync(Path.ChangeExtension(hpi.PlayItem.Url, "lrc")));
            if (!Current()) return;

            var lines = new List<SongLyric>();
            if (parsed is KaraokLyricInfo && Common.Setting.karaokLyric)
                try { lines = Utils.ConvertKaraok(parsed); }
                catch (Exception) { /* A malformed word track should not suppress ordinary LRC. */ }
            var karaoke = lines.Count != 0;
            if (!karaoke) lines = Utils.ConvertPureLyric(parsed.PureLyrics, hpi.ItemType == HyPlayItemType.Local);

            if (lines.Count != 0)
            {
                try
                {
                    if (karaoke && parsed is KaraokLyricInfo timed && !string.IsNullOrWhiteSpace(timed.YrTrLyrics))
                        Utils.ConvertYrcTranslation(timed, lines);
                    else Utils.ConvertTranslation(parsed.TrLyrics, lines);
                }
                catch (Exception) { /* Translations are optional. */ }
                try { await Utils.ConvertRomaji(parsed, lines); }
                catch (Exception) { /* Missing transliteration must not hide the original. */ }
            }
            Present(parsed, lines);
        }
        catch (Exception)
        {
            if (Current()) Present(new PureLyricInfo(), new List<SongLyric> { SongLyric.NoLyric });
        }

        try
        {
            if (Current() && Common.Setting.enableAmllTtmlDb && hpi.ItemType == HyPlayItemType.Netease)
            {
                var ttml = await Common.HttpClient!.GetStringAsync(
                    $"https://gcore.jsdelivr.net/gh/Steve-xmh/amll-ttml-db@main/ncm-lyrics/{hpi.PlayItem.Id}.ttml");
                if (!Current()) return;
                var ttmlConverter = new AppleSyllableConverter();
                var lrcConverter = new LrcConverter();
                var lrcTranslationConverter = new LrcTranslationEnhancer();
                var alrc = ttmlConverter.Convert(ttml);
                var lrc = lrcConverter.ConvertBack(alrc);
                var trLrc = lrcTranslationConverter.Enhance(alrc);
                ALRCLyricInfo ttmlLyric = new ALRCLyricInfo()
                {
                    PureLyrics = lrc,
                    TrLyrics = trLrc,
                    alrc = alrc,
                    LyricMetadata =
                    [
                        new LyricInfoMetadata
                        {
                            Key = "lyric_user",
                            Value = alrc.LyricInfo?.Author,
                            DisplayName = "歌词作者",
                            ActionUri = $"https://github.com/{alrc.LyricInfo?.Author}"
                        },
                        new LyricInfoMetadata
                        {
                            Key = "source",
                            Value = "amll-ttml-db",
                            DisplayName = "歌词来源",
                            ActionUri =
                                $"https://github.com/Steve-xmh/amll-ttml-db/blob/main/ncm-lyrics/{hpi.PlayItem.Id}.ttml"
                        }
                    ],
                    SongMetadata = []
                };

                var enhanced = Utils.ConvertPureLyric(ttmlLyric.PureLyrics, true);
                if (enhanced.Count > 0)
                {
                    Utils.ConvertTranslation(ttmlLyric.TrLyrics, enhanced);
                    Present(ttmlLyric, enhanced);
                }
            }
        }
        catch
        {
            // ignore
        }
    }


    private static async Task<PureLyricInfo> LoadNcLyric(HyPlayItem ncp)
    {
        try
        {
            if (ncp.ItemType != HyPlayItemType.Netease ||
                ncp.PlayItem == null)
                return new PureLyricInfo
                {
                    PureLyrics = "[00:00.000] 无歌词 请欣赏",
                    TrLyrics = null
                };
            try
            {
                PureLyricInfo res = new PureLyricInfo();
                var lyricRequest = new LyricRequest() { Id = ncp.PlayItem.Id };
                var lyricResult = await Common.NeteaseAPI!.RequestAsync(NeteaseApis.LyricApi, lyricRequest);
                string lrc, romaji, karaoklrc, translrc, yrromaji, yrtranslrc;
                if (lyricResult.IsError)
                {
                    Common.AddToTeachingTipLists("获取歌词失败", lyricResult.Error.Message);
                    return new PureLyricInfo
                    {
                        PureLyrics = "[00:00.000] 歌词获取失败",
                        TrLyrics = null
                    };
                }

                if (lyricResult.Value?.Lyric is null && lyricResult.Value?.YunLyric is null)
                {
                    return new PureLyricInfo
                    {
                        PureLyrics = "[00:00.000] 无歌词 请欣赏",
                        TrLyrics = null
                    };
                }

                string CleanLrc(string text)
                {
                    if (string.IsNullOrEmpty(text)) return "";
                    return string.Join('\n',
                        text.Split("\n")
                            .Where(t => !t.StartsWith("{")).ToArray());
                }


                if (string.IsNullOrWhiteSpace(lyricResult.Value?.YunLyric?.Lyric))
                {
                    lrc = CleanLrc(lyricResult.Value?.Lyric?.Lyric);
                    romaji = lyricResult.Value?.RomajiLyric?.Lyric;
                    translrc = lyricResult.Value?.TranslationLyric?.Lyric;
                    res = new PureLyricInfo()
                    {
                        PureLyrics = lrc,
                        TrLyrics = translrc,
                        NeteaseRomaji = romaji,
                    };
                }
                else
                {
                    lrc = CleanLrc(lyricResult.Value?.Lyric?.Lyric);
                    karaoklrc = CleanLrc(lyricResult.Value?.YunLyric?.Lyric);
                    yrromaji = lyricResult.Value?.YunRomajiLyric?.Lyric;
                    yrtranslrc = lyricResult.Value?.YunTranslationLyric?.Lyric;
                    romaji = lyricResult.Value?.RomajiLyric?.Lyric;
                    translrc = lyricResult.Value?.TranslationLyric?.Lyric;
                    res = new KaraokLyricInfo()
                    {
                        PureLyrics = lrc,
                        TrLyrics = translrc,
                        YrNeteaseRomaji = yrromaji,
                        YrTrLyrics = yrtranslrc,
                        NeteaseRomaji = romaji,
                        KaraokLyric = karaoklrc
                    };
                }

                // add metadata
                // 添加翻译作词信息
                if (lyricResult.Value?.LyricUser?.UserId is not null)
                {
                    res.LyricMetadata.Add(new LyricInfoMetadata()
                    {
                        Key = "lyric_user",
                        Value = lyricResult.Value.LyricUser.Nickname,
                        ActionUri = $"hyplayer://us{lyricResult.Value.LyricUser.UserId}",
                        DisplayName = "歌词贡献者"
                    });
                }

                if (lyricResult.Value?.TranslationUser?.UserId is not null)
                {
                    res.LyricMetadata.Add(new LyricInfoMetadata()
                    {
                        Key = "translation_user",
                        Value = lyricResult.Value.TranslationUser.Nickname,
                        ActionUri = $"hyplayer://us{lyricResult.Value.TranslationUser.UserId}",
                        DisplayName = "翻译贡献者"
                    });
                }

                return res;
            }
            catch (Exception ex)
            {
                Common.AddToTeachingTipLists(ex.Message, (ex.InnerException ?? new Exception()).Message);
            }
        }
        catch
        {
            return new PureLyricInfo();
        }

        return new PureLyricInfo();
    }

    public static async Task OnAudioRenderDeviceChangedOrInitialized()
    {
        try
        {
            if (string.IsNullOrEmpty(Common.Setting.AudioRenderDevice)) Player.AudioDevice = null;
            else Player.AudioDevice = await DeviceInformation.CreateFromIdAsync(Common.Setting.AudioRenderDevice);
        }
        catch (Exception ex)
        {
            Common.AddToTeachingTipLists("在切换输出设备时发生错误", ex.Message);
            Player.AudioDevice = null;
        }
    }
    /********        播放文件相关        ********/

    public static HyPlayItem AppendNcSong(NCSong ncSong, int position = -1)
    {
        var hpi = LoadNcSong(ncSong);
        if (hpi?.PlayItem == null) return null;
        if (Common.IsInFm) ExitFeed();
        var existing = List.FirstOrDefault(item => item?.PlayItem != null && !item.PlayItem.IsLocalFile &&
            item.ItemType == hpi.ItemType && item.PlayItem.Id == hpi.PlayItem.Id);
        if (existing != null) return existing;

        if (position < 0)
            position = List.Count;
        if (position > List.Count) position = List.Count;
        if (position <= NowPlaying && NowPlaying < List.Count) NowPlaying++;
        if (List.Count == 0) NowPlaying = -1;
        List.Insert(position, hpi);
        SongAppendDone();
        return hpi;
    }

    public static List<HyPlayItem> AppendNcSongRange(List<NCSong> ncSongs, int position = -1)
    {
        if (ncSongs == null || !ncSongs.Any(s => s?.IsAvailable == true)) return new List<HyPlayItem>();
        if (Common.IsInFm) ExitFeed();
        if (position < 0)
            position = List.Count;
        var known = new HashSet<string>(List.Where(item => item?.PlayItem != null && !item.PlayItem.IsLocalFile)
            .Select(item => item.ItemType + ":" + item.PlayItem.Id), StringComparer.Ordinal);
        var insertList = ncSongs.Where(song => song != null && song.IsAvailable && known.Add(song.Type + ":" + song.sid))
            .Select(LoadNcSong).Where(item => item?.PlayItem != null).ToList();
        if (insertList.Count == 0) return insertList;
        if (position > List.Count) position = List.Count;
        if (position <= NowPlaying && NowPlaying < List.Count) NowPlaying += insertList.Count;
        if (List.Count == 0) NowPlaying = -1;
        List.InsertRange(position, insertList);
        SongAppendDone();
        return insertList;
    }

    public static HyPlayItem LoadNcSong(NCSong ncSong)
    {
        try
        {
            var ncp = NCSongToPlayItem(ncSong);
            return LoadNcPlayItem(ncp);
        }
        catch (Exception ex)
        {
            Common.AddToTeachingTipLists(ex.Message, (ex.InnerException ?? new Exception()).Message);
        }

        return null;
    }

    public static void AppendNcPlayItem(PlayItem ncp)
    {
        var hpi = LoadNcPlayItem(ncp);
        List.Add(hpi);
    }

    private static HyPlayItem LoadNcPlayItem(PlayItem ncp)
    {
        var hpi = new HyPlayItem
        {
            ItemType = ncp.Type,
            PlayItem = ncp
        };
        return hpi;
    }

    public static PlayItem NCSongToPlayItem(NCSong ncSong)
    {
        return new PlayItem
        {
            Type = ncSong.Type,
            InfoTag = ncSong.alias,
            DetailPending = ncSong.DetailPending,
            Album = ncSong.Album,
            Artist = ncSong.Artist,
            //SubExt = token["type"].ToString(),
            Id = ncSong.sid,
            Translation = ncSong.transname,
            Name = ncSong.songname,
            TrackId = ncSong.TrackId,
            CDName = ncSong.CDName,
            //url = token["url"].ToString(),
            LengthInMilliseconds = ncSong.LengthInMilliseconds
            //size = token["size"].ToString(),
            //md5 = token["md5"].ToString()
        };
    }

    /// <summary>Commit an already validated, ordered map selection without reloading a common current song.</summary>
    public static void PlayAtlasSelection(IList<NCSong> selected, string firstId) =>
        PlayOrderedSelection(selected, firstId, "atlas");

    internal static long PlaybackIntent => Loads.Version;
    internal static void PlayOrderedSelection(IList<NCSong> selected, string firstId, string origin)
    {
        if (selected == null || selected.Count == 0) throw new InvalidOperationException("请选择歌曲。");
        var next = new List<HyPlayItem>(selected.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var song in selected)
        {
            if (!Pages.MusicAtlasId.IsValid(song?.sid) || !seen.Add(song.sid)) throw new InvalidOperationException("选曲中包含无效或重复的歌曲。");
            next.Add(LoadNcPlayItem(NCSongToPlayItem(song)));
        }
        var index = next.FindIndex(x => x.PlayItem?.Id == firstId);
        if (index < 0) throw new InvalidOperationException("所选歌曲不在当前分类中。");

        var current = NowPlayingItem;
        var player = Player.PlaybackSession;
        var same = OnlineItem(current) && current.PlayItem.Id == firstId &&
                   (_queueOwner == null || _queueOwner == Common.PlaybackOwner);
        var keep = same && Player.Source != null && ReferenceEquals(Player.Source, _mediaSource) &&
                   _mediaSource.IsOpen && (player.NaturalDuration <= TimeSpan.Zero || player.Position < player.NaturalDuration) &&
                   player.PlaybackState is MediaPlaybackState.Playing or MediaPlaybackState.Paused or MediaPlaybackState.Buffering;
        var loading = same && Player.Source == null && Loads.Loading;
        var resume = same && Player.Source == null && ReferenceEquals(current, _resumeItem);
        if ((keep || loading) && PlaySourceId == origin && NowPlaying == index &&
            List.Select(x => x?.PlayItem?.Id).SequenceEqual(next.Select(x => x.PlayItem.Id)))
        {
            if (keep && (!IsPlaying || Loads.Paused)) _ = SongFadeRequest(SongFadeEffectType.PlayFadeIn);
            return;
        }

        // Commit once. Preserve a live decoder or an in-flight request, and carry a silent
        // restore cursor to the new slot even when the map has more complete metadata.
        if (!keep && !loading) Loads.Invalidate();
        Failures.Reset();
        if (keep || loading || resume && next[index].PlayItem.DetailPending) next[index] = current;
        if (resume) _resumeItem = next[index];
        List.Clear();
        List.AddRange(next);
        PlaySourceId = origin;
        NowPlaying = index;
        SongAppendDone(firstId);
        if (keep)
        {
            if (!IsPlaying || Loads.Paused) _ = SongFadeRequest(SongFadeEffectType.PlayFadeIn);
        }
        else if (!loading) SongMoveTo(index);
    }

    public static void AppendNcSongs(IList<NCSong> ncSongs, bool needRemoveList = true, bool resetPlaying = true,
        string currentSongId = "-1")
    {
        if (ncSongs == null) return;
        if (needRemoveList)
            RemoveAllSong(resetPlaying);
        try
        {
            foreach (var ncSong in ncSongs)
            {
                var ncp = NCSongToPlayItem(ncSong);
                AppendNcPlayItem(ncp);
            }

            SongAppendDone(currentSongId);
        }
        catch (Exception ex)
        {
            Common.AddToTeachingTipLists(ex.Message, (ex.InnerException ?? new Exception()).Message);
        }
    }

    public static async Task<bool> AppendStorageFile(StorageFile sf, bool nocheck163 = false)
    {
        List.Add(await LoadStorageFile(sf, nocheck163));
        return true;
    }

    public static async Task<HyPlayItem> LoadStorageFile(StorageFile sf, bool nocheck163 = false,
        System.Threading.CancellationToken token = default)
    {
        if (sf == null) throw new ArgumentNullException(nameof(sf));
        var ensureAccess = Common.Setting.safeFileAccess || sf.Provider?.Id == "network" || string.IsNullOrWhiteSpace(sf.Path);
        var item = await LocalAudioCatalog.ReadAsync(sf, tagFile => MapLocalTags(sf, tagFile, nocheck163), token);
        if (ensureAccess) item.PlayItem.DontSetLocalStorageFile = sf;
        return item;
    }

    private static HyPlayItem MapLocalTags(StorageFile sf, TagLib.File tagFile, bool nocheck163)
    {
        if (nocheck163 || !The163KeyHelper.TryGetMusicInfo(tagFile.Tag, out var mi) ||
            string.IsNullOrWhiteSpace(mi?.musicName))
        {
            var songPerformersList = (tagFile.Tag.Performers ?? Array.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name)).Select(t => new NCArtist { name = t, Type = HyPlayItemType.Local }).ToList();
            if (songPerformersList.Count == 0)
            {
                songPerformersList.Add(new NCArtist { name = "未知歌手", Type = HyPlayItemType.Local });
            }

            var hyPlayItem = new HyPlayItem
            {
                PlayItem = new PlayItem
                {
                    IsLocalFile = true,
                    LocalFileTag = tagFile.Tag,
                    Bitrate = tagFile.Properties.AudioBitrate,
                    InfoTag = sf.Provider?.DisplayName ?? "本地音乐",
                    Id = null,
                    Name = string.IsNullOrWhiteSpace(tagFile.Tag.Title) ? sf.DisplayName : tagFile.Tag.Title,
                    Type = HyPlayItemType.Local,
                    Artist = songPerformersList,
                    Album = new NCAlbum
                    {
                        name = string.IsNullOrWhiteSpace(tagFile.Tag.Album) ? "未知专辑" : tagFile.Tag.Album
                    },
                    TrackId = (int)tagFile.Tag.Track,
                    CDName = "01",
                    Url = sf.Path,
                    SubExt = sf.FileType,
                    Size = "0",
                    LengthInMilliseconds = tagFile.Properties.Duration.TotalMilliseconds
                },
                ItemType = HyPlayItemType.Local
            };
            return hyPlayItem;
        }

        var hpi = new PlayItem
        {
            Album = new NCAlbum
            {
                name = mi.album,
                id = mi.albumId.ToString(),
                cover = mi.albumPic
            },
            Url = sf.Path,
            SubExt = sf.FileType,
            LocalFileTag = tagFile.Tag,
            Bitrate = mi.bitrate,
            IsLocalFile = true,
            Type = HyPlayItemType.Netease,
            LengthInMilliseconds = tagFile.Properties.Duration.TotalMilliseconds,
            Id = mi.musicId.ToString(),
            Artist = null,
            Name = mi.musicName,
            TrackId = (int)tagFile.Tag.Track,
            CDName = "01",
            InfoTag = sf.Provider?.DisplayName ?? "本地音乐"
        };
        hpi.Artist = mi.artist
            .Select(t => new NCArtist { name = t[0].ToString(), id = t[1].ToString() })
            .ToList();
        return new HyPlayItem
        {
            ItemType = HyPlayItemType.Local,
            PlayItem = hpi
        };
    }

    public static Task CreateShufflePlayLists(string currentSongId = "-1")
    {
        var pinned = currentSongId == "-1" ? -1 : List.FindIndex(item => item?.PlayItem?.Id == currentSongId);
        int[] indices;
        lock (QueueRandom) indices = PlaybackOrder.Shuffle(List.Count, pinned, QueueRandom);
        ShuffleList.Clear();
        ShuffleList.AddRange(indices);
        ShufflingIndex = pinned >= 0 ? 0 : ShuffleList.IndexOf(NowPlaying);
        QueueChanged();
        _ = Common.Invoke(() => OnPlayListAddDone?.Invoke(true));
        return Task.CompletedTask;
    }

    public static void CheckABTimeRemaining(TimeSpan currentTime)
    {
        if (currentTime >= Common.Setting.ABEndPoint && Common.Setting.ABEndPoint != TimeSpan.Zero &&
            Common.Setting.ABEndPoint > Common.Setting.ABStartPoint)
            Seek(Common.Setting.ABStartPoint);
    }

    public static async void UpdateLastFMNowPlayingAsync(HyPlayItem NowPlayingItem)
    {
        if (NowPlayingItem?.PlayItem != null && NowPlayingItem.ItemType == HyPlayItemType.Netease)
        {
            try
            {
                await LastFMManager.UpdateNowPlayingAsync(NowPlayingItem);
            }
            catch (Exception ex)
            {
                Common.AddToTeachingTipLists("同步Last.FM正在播放信息时发生错误", ex.Message);
            }
        }
    }
}

public enum PlayMode
{
    DefaultRoll,
    SinglePlay,
    Shuffled
}

public static class Utils
{
    public static List<SongLyric> ConvertPureLyric(string lyricAllText, bool hasTranslationsInLyricText = false)
    {
        return PlaybackTimeline.Parse(lyricAllText, true).Select(row => new SongLyric
        {
            LyricLine = new LrcLyricsLine(row.Text, TimeSpan.FromMilliseconds(row.Time))
        }).ToList();
    }

    public static void ConvertTranslation(string lyricAllText, List<SongLyric> lyrics)
    {
        if (string.IsNullOrWhiteSpace(lyricAllText) || lyrics.Count == 0) return;
        var matches = PlaybackTimeline.Align(lyrics.Select(line => (long)line.LyricLine.StartTime.TotalMilliseconds).ToArray(),
            PlaybackTimeline.Parse(lyricAllText));
        for (var i = 0; i < lyrics.Count; i++)
            if (matches[i] != null && matches[i] != lyrics[i].LyricLine.CurrentLyric) lyrics[i].Translation = matches[i];
    }

    public static void ConvertYrcTranslation(KaraokLyricInfo lyricInfo, List<SongLyric> lyrics)
    {
        using var targetLyrics = LrcParser.ParseLrc(lyricInfo.YrTrLyrics.AsSpan());
        if (Common.Setting.MigrateLyrics)
        {
            using var sourceLyrics = LrcParser.ParseLrc(lyricInfo.TrLyrics.AsSpan());
            var migrated = MigrationTool.Migrate(targetLyrics, sourceLyrics);
            foreach (var lyricsLine in migrated.Lines)
            {
                foreach (var lyric in lyrics.Where(t =>
                             t.LyricLine.StartTime == lyricsLine.StartTime ||
                             t.LyricLine?.PossibleStartTime == lyricsLine.StartTime).ToList())
                {
                    lyric.Translation = lyricsLine.CurrentLyric;
                    break;
                }
            }
        }
        else
        {
            foreach (var lyricsLine in targetLyrics.Lines)
            {
                foreach (var lyric in lyrics.Where(t =>
                             t.LyricLine.StartTime == lyricsLine.StartTime ||
                             t.LyricLine?.PossibleStartTime == lyricsLine.StartTime).ToList())
                {
                    lyric.Translation = lyricsLine.CurrentLyric;
                    break;
                }
            }
        }
    }

    public static void ConvertNeteaseRomaji(string lyricAllText, List<SongLyric> lyrics)
    {
        if (string.IsNullOrEmpty(lyricAllText)) return;
        using var parsedlyrics = LrcParser.ParseLrc(lyricAllText.AsSpan());
        foreach (var lyricsLine in parsedlyrics.Lines)
        foreach (var songLyric in lyrics.Where(songLyric =>
                     songLyric.LyricLine.StartTime == lyricsLine.StartTime ||
                     songLyric.LyricLine?.PossibleStartTime == lyricsLine.StartTime))
        {
            songLyric.Romaji = lyricsLine.CurrentLyric;
            break;
        }
    }

    public static void ConvertYrcNeteaseRomaji(KaraokLyricInfo lyricInfo, List<SongLyric> lyrics)
    {
        if (string.IsNullOrEmpty(lyricInfo.NeteaseRomaji) && string.IsNullOrEmpty(lyricInfo.YrNeteaseRomaji)) return;
        using var targetLyrics = LrcParser.ParseLrc(lyricInfo.YrNeteaseRomaji.AsSpan());
        if (Common.Setting.MigrateLyrics)
        {
            using var sourceLyrics = LrcParser.ParseLrc(lyricInfo.NeteaseRomaji.AsSpan());
            var migrated = MigrationTool.Migrate(targetLyrics, sourceLyrics);
            foreach (var lyricsLine in migrated.Lines)
            {
                foreach (var lyric in lyrics.Where(t =>
                             t.LyricLine.StartTime == lyricsLine.StartTime ||
                             t.LyricLine?.PossibleStartTime == lyricsLine.StartTime).ToList())
                {
                    lyric.Romaji = lyricsLine.CurrentLyric;
                    break;
                }
            }
        }
        else
        {
            foreach (var lyricsLine in targetLyrics.Lines)
            {
                foreach (var lyric in lyrics.Where(t =>
                             t.LyricLine.StartTime == lyricsLine.StartTime ||
                             t.LyricLine?.PossibleStartTime == lyricsLine.StartTime).ToList())
                {
                    lyric.Romaji = lyricsLine.CurrentLyric;
                    break;
                }
            }
        }
    }

    public static async Task ConvertKawazuRomaji(List<SongLyric> lyrics)
    {
        if (Common.KawazuConv is null) return;
        foreach (var lyricItem in lyrics)
        {
            if (!string.IsNullOrWhiteSpace(lyricItem.LyricLine.CurrentLyric))
            {
                if (!Utilities.HasKana(lyricItem.LyricLine.CurrentLyric)) continue;
                lyricItem.Romaji =
                    await Common.KawazuConv.Convert(lyricItem.LyricLine.CurrentLyric, To.Romaji, Mode.Separated);
                if (lyricItem.LyricLine is not KaraokeLyricsLine klyric) continue;
                var list = await Common.KawazuConv.GetDivisions(lyricItem.LyricLine.CurrentLyric, To.Romaji,
                    Mode.Separated, RomajiSystem.Hepburn, "", "");
                SetRomajiKaraoke(list, klyric.WordInfos.ToList());
            }
        }
    }

    public static void SetRomajiKaraoke(List<Division> romajiInfo, List<KaraokeWordInfo> wordInfo)
    {
        var elements = new List<JapaneseElement>();
        foreach (var division in romajiInfo)
        {
            elements.AddRange(division);
        }

        int delta = 0;
        for (var i = 0; i < elements.Count; i++)
        {
            var curElement = elements[i].Element;
            var curHiraNotation = elements[i].HiraNotation;
            parseOneChar:
            if (i + delta >= wordInfo.Count)
            {
                if (!string.IsNullOrWhiteSpace(curHiraNotation))
                {
                    wordInfo[wordInfo.Count - 1].Transliteration +=
                        Utilities.ToRawRomaji(curHiraNotation, RomajiSystem.Hepburn, true);
                }

                break;
            }

            if (curElement.Contains(wordInfo[i + delta].CurrentWords.Trim()))
            {
                wordInfo[i + delta].Transliteration =
                    Utilities.ToRawRomaji(curHiraNotation, RomajiSystem.Hepburn, true);
                if (!string.IsNullOrWhiteSpace(wordInfo[i + delta].CurrentWords))
                {
                    var trimmedWord = wordInfo[i + delta].CurrentWords.Trim();
                    var idx = curElement.IndexOf(trimmedWord, StringComparison.Ordinal);
                    if (idx >= 0)
                        curElement = curElement.Remove(idx, trimmedWord.Length);
                }

                if (curElement.Trim().Length > 0)
                {
                    wordInfo[i + delta].Transliteration =
                        Utilities.ToRawRomaji(curHiraNotation.Substring(0, 1), RomajiSystem.Hepburn, true);
                    curHiraNotation = curHiraNotation.Substring(1);
                    delta++;
                    goto parseOneChar;
                }
            }
        }
    }

    public static async Task ConvertRomaji(PureLyricInfo pureLyricInfo, List<SongLyric> lyrics)
    {
        switch (Common.Setting.LyricRomajiSource)
        {
            case RomajiSource.None:
                break;
            case RomajiSource.AutoSelect:
                if (!string.IsNullOrEmpty(pureLyricInfo.NeteaseRomaji))
                    if (pureLyricInfo is KaraokLyricInfo karaokLyricInfo)
                        ConvertYrcNeteaseRomaji(karaokLyricInfo, lyrics);
                    else ConvertNeteaseRomaji(pureLyricInfo.NeteaseRomaji, lyrics);
                else
                    await ConvertKawazuRomaji(lyrics);
                break;
            case RomajiSource.NeteaseOnly:
                if (!string.IsNullOrEmpty(pureLyricInfo.NeteaseRomaji))
                    if (pureLyricInfo is KaraokLyricInfo karaokLyricInfo)
                        ConvertYrcNeteaseRomaji(karaokLyricInfo, lyrics);
                    else ConvertNeteaseRomaji(pureLyricInfo.NeteaseRomaji, lyrics);
                break;
            case RomajiSource.KawazuOnly:
                await ConvertKawazuRomaji(lyrics);
                break;
        }
    }

    public static List<SongLyric> ConvertKaraok(PureLyricInfo pureLyricInfo)
    {
        if (pureLyricInfo is KaraokLyricInfo karaokLyricInfo && !string.IsNullOrEmpty(karaokLyricInfo.KaraokLyric))
        {
            using var parsedLyrics = KaraokeParser.ParseKaraoke(((KaraokLyricInfo)pureLyricInfo).KaraokLyric.AsSpan());
            if (Common.Setting.MigrateLyrics)
            {
                using var pureLyrics = LrcParser.ParseLrc(pureLyricInfo.PureLyrics.AsSpan());
                var migrated = MigrationTool.Migrate(parsedLyrics, pureLyrics);
                return migrated.Lines.OrderBy(t => t.StartTime).Select(t => new SongLyric() { LyricLine = t }).ToList();
            }

            return parsedLyrics.Lines.OrderBy(t => t.StartTime).Select(t => new SongLyric() { LyricLine = t }).ToList();
        }

        throw new ArgumentException("LyricInfo is not KaraokeLyricInfo");
    }
}

public class AudioDevices
{
    public string DeviceID;
    public string DeviceName;
    public bool IsDefaultDevice;
}