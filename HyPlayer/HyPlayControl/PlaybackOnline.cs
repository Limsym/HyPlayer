using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking.BackgroundTransfer;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Streams;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

public static partial class HyPlayList
{
    private static PlaybackMedia _onlineMedia;

    private sealed class OnlineAudio
    {
        public Uri Address;
        public string Level;
        public string Owner;
        public string Id;
        public long Size;
        public bool Trial;
        public float Gain;
        public string Quality => Trial ? "试听" : Level switch
        {
            "standard" => "标准",
            "higher" => "较高",
            "exhigh" => "极高",
            "lossless" => "无损",
            "hires" => "Hi-Res",
            "jyeffect" => "高清环绕声",
            "sky" => "沉浸环绕声",
            "jymaster" => "超清母带",
            _ => "在线"
        };
    }

    private static async Task<OnlineAudio> ResolveAudioAsync(PlayItem song, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var id = song.Id;
        var owner = Common.PlaybackOwner;
        var http = Common.Setting.UseHttpWhenGettingSongs;
        // Radio announcements may have a direct provider URL but no song ID. They have no cache key.
        if (id == "-1" || !string.IsNullOrEmpty(song.Url) && !Common.Setting.songUrlLazyGet)
            return new OnlineAudio { Address = new Uri(PlaybackOrder.MediaAddress(song.Url, http)), Owner = owner, Id = id };
        if (!MusicAtlasId.IsValid(id)) throw new PlaybackMessage("无效的歌曲编号。");
        var request = new SongUrlRequest { Level = Common.Setting.audioRate, Id = id };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SongUrlApi, request, timeout.Token);
        timeout.Token.ThrowIfCancellationRequested();
        if (!response.IsSuccess) throw new PlaybackMessage("获取音源失败，请检查网络后重试。");
        var matching = response.Value?.SongUrls?.Where(x => x != null && x.Id == id).Take(2).ToArray();
        if (matching == null || matching.Length != 1)
            throw new PlaybackMessage("返回的音源与所选歌曲不符。");
        var entry = matching[0];
        if (entry.Code != 200)
            throw new PlaybackMessage($"本次未取得播放地址（{entry.Code}）。");
        var trial = entry.FreeTrialInfo != null;
        if (trial && Common.Setting.jumpVipSongPlaying) throw new TrialOnlyException();
        return new OnlineAudio
        {
            Address = new Uri(PlaybackOrder.MediaAddress(entry.Url, http)), Level = entry.Level,
            Owner = owner, Id = id, Size = entry.Size, Trial = trial, Gain = entry.Gain ?? 0f
        };
    }

    private static async Task<StorageFolder> AudioCacheFolderAsync(CancellationToken token)
    {
        var path = Common.Setting.cacheDir;
        var root = ApplicationData.Current.LocalCacheFolder;
        if (string.Equals(path, System.IO.Path.Combine(root.Path, "songCache"), StringComparison.OrdinalIgnoreCase))
            return await root.CreateFolderAsync("songCache", CreationCollisionOption.OpenIfExists).AsTask(token);

        var access = StorageApplicationPermissions.FutureAccessList;
        if (access.ContainsItem("cacheFolder"))
        {
            var folder = await access.GetFolderAsync("cacheFolder").AsTask(token);
            if (string.Equals(folder.Path, path, StringComparison.OrdinalIgnoreCase)) return folder;
        }
        return await StorageFolder.GetFolderFromPathAsync(path).AsTask(token);
    }

    private static async Task<StorageFile> TryCacheAudioAsync(OnlineAudio audio, CancellationToken token)
    {
        if (!PlaybackCache.Eligible(audio.Owner, audio.Id, audio.Level, audio.Size, audio.Trial)) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var folder = await AudioCacheFolderAsync(limit.Token);
            return await PlaybackCache.GetAsync(folder, audio.Owner, audio.Id, audio.Level, audio.Size, audio.Trial,
                async (file, cancel) =>
                {
                    var operation = new BackgroundDownloader().CreateDownload(audio.Address, file);
                    await operation.StartAsync().AsTask(cancel);
                    cancel.ThrowIfCancellationRequested();
                    var status = operation.GetResponseInformation()?.StatusCode;
                    if (status == null || status < 200 || status >= 300)
                        throw new PlaybackMessage("音频缓存未完成。");
                }, limit.Token);
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static async Task<PlayItem> ResolvePlaceholderAsync(PlayItem song, CancellationToken token)
    {
        if (!song.DetailPending || !MusicAtlasId.IsValid(song.Id)) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var response = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SongDetailApi,
                new SongDetailRequest { Id = song.Id }, timeout.Token);
            if (!response.IsSuccess || timeout.IsCancellationRequested || response.Value?.Songs?.Length != 1) return null;
            var row = MusicAtlasSongs.FromSong(response.Value.Songs[0]?.MapToNcSong());
            if (row == null || row.Id != song.Id) return null;
            return NCSongToPlayItem(MusicAtlasSongs.ToSong(song.Id, row));
        }
        catch (Exception) { return null; } // Optional metadata must never veto a playable song.
    }

    private static async Task OpenOnlineSourceAsync(HyPlayItem target, PlaybackRequests.Request request)
    {
        var token = request.Token;
        var song = target.PlayItem;
        var account = Common.AccountVersion;
        using var metadata = CancellationTokenSource.CreateLinkedTokenSource(token);
        var details = ResolvePlaceholderAsync(song, metadata.Token);
        PlaybackMedia opened = null;
        try
        {
            var audio = await ResolveAudioAsync(song, token);
            token.ThrowIfCancellationRequested();
            if (account != Common.AccountVersion || audio.Owner != Common.PlaybackOwner) throw new OperationCanceledException();
            var cache = Common.Setting.enableCache;
            var file = cache ? await TryCacheAudioAsync(audio, token) : null;
            Func<CancellationToken, Task<IRandomAccessStreamWithContentType>> preload = null;
            if (!cache && !audio.Trial && Common.Setting.EnablePreLoad)
                preload = cancel => RandomAccessStreamReference.CreateFromUri(audio.Address).OpenReadAsync().AsTask(cancel);

            using var opening = CancellationTokenSource.CreateLinkedTokenSource(token);
            opening.CancelAfter(TimeSpan.FromSeconds(45));
            opened = await PlaybackMedia.OpenAsync(audio.Address, file, audio.Size, preload, opening.Token);
            // Metadata started alongside the provider request. Give late album data a short grace period only.
            if (!details.IsCompleted) await Task.WhenAny(details, Task.Delay(350, token));
            token.ThrowIfCancellationRequested();
            if (request.Version != Loads.Version || account != Common.AccountVersion || audio.Owner != Common.PlaybackOwner ||
                !ReferenceEquals(target, NowPlayingItem) || !ReferenceEquals(target.PlayItem, song))
                throw new OperationCanceledException();

            if (details.IsCompleted && await details is PlayItem resolved && song.DetailPending && resolved.Id == song.Id)
            {
                song.Album = resolved.Album;
                song.Artist = resolved.Artist;
                song.Name = resolved.Name;
                song.TrackId = resolved.TrackId;
                song.CDName = resolved.CDName;
                song.Translation = resolved.Translation;
                song.InfoTag = resolved.InfoTag;
                song.LengthInMilliseconds = resolved.LengthInMilliseconds;
                song.DetailPending = false;
                Interlocked.Increment(ref _queueVersion);
                _ = Common.Invoke(() =>
                {
                    if (request.Version == Loads.Version && ReferenceEquals(target, NowPlayingItem))
                        OnPlayListAddDone?.Invoke(NowPlayType == PlayMode.Shuffled);
                });
            }
            song.QualityTag = audio.Quality;
            AudioEffectsProperties["AudioGain_GainValue"] = audio.Gain;
            _onlineMedia = opened;
            _mediaSource = opened.Source;
            opened = null;
        }
        finally
        {
            metadata.Cancel();
            opened?.Dispose();
        }
    }

    private static void DetachSource()
    {
        var player = Player;
        if (player?.Source != null)
        {
            player.Pause();
            player.Source = null;
        }
        Fade.Reset(1);
        if (!LoaderGate.Wait(0)) return; // The canceled load owns disposal until it leaves the gate.
        try
        {
            if (Player?.Source != null) return;
            ReleaseMedia();
            _ncmPlayableStream?.Dispose();
            _ncmPlayableStream = null;
        }
        finally { LoaderGate.Release(); }
    }

    private static void ReleaseMedia()
    {
        var owned = _onlineMedia;
        var source = _mediaSource;
        _onlineMedia = null;
        _mediaSource = null;
        if (owned != null) owned.Dispose();
        else source?.Dispose();
    }
}
