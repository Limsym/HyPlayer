using System;
using System.Threading.Tasks;
using Windows.Media.Playback;

namespace HyPlayer.HyPlayControl;

// This class runs against MediaPlayer in the UWP app and in the silent Windows playback tests.
// UI, hardware buttons and compact controls all honor the same intent while a track is opening.
internal sealed class PlaybackControls
{
    private readonly MediaPlayer _player;
    private readonly PlaybackRequests _loads;
    private readonly Func<double> _volume;
    private int _announced;
    private int _attached;
    private int _ended;
    private readonly object _announcementGate = new();

    // The player reports its current Source, not the Source that originally queued an event.
    // Nulling an old source and attaching its replacement can produce two notifications that
    // both see the new source. Only the first may start the fade, metadata and lyric requests.
    internal bool Attach(Windows.Media.Core.MediaSource source, int generation)
    {
        if (generation == 0 || source == null) return false;
        lock (_announcementGate)
        {
            if (_attached == generation || _ended == generation || !ReferenceEquals(_player.Source, source)) return false;
            _attached = generation;
            return true;
        }
    }

    internal bool Complete(Windows.Media.Core.MediaSource source, int generation)
    {
        if (generation == 0 || source == null || _loads.Paused || _loads.Loading) return false;
        lock (_announcementGate)
        {
            if (_attached != generation || _ended == generation || !ReferenceEquals(_player.Source, source)) return false;
            _ended = generation;
            return true;
        }
    }

    internal bool FirstPlay(Windows.Media.Core.MediaSource source, int generation)
    {
        if (generation == 0 || source == null || _loads.Paused || !Playing) return false;
        lock (_announcementGate)
        {
            if (generation == _announced || generation == _ended || !ReferenceEquals(_player.Source, source)) return false;
            _announced = generation;
            return true;
        }
    }
    internal PlaybackFade Fade { get; } = new();
    private bool Playing => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    internal bool CanPause => !_loads.Paused && (_loads.Loading || _loads.Recovering || Playing ||
        _player.PlaybackSession.PlaybackState is MediaPlaybackState.Opening or MediaPlaybackState.Buffering);

    internal PlaybackControls(MediaPlayer player, PlaybackRequests loads, Func<double> volume)
    {
        _player = player;
        _loads = loads;
        _volume = volume;
    }

    internal void RefreshVolume() => _player.Volume = PlaybackFade.Unit(Fade.Gain * _volume());

    internal void CancelTail()
    {
        if (!Fade.Automatic) return;
        Fade.Reset(1);
        RefreshVolume();
    }

    internal void PauseNow()
    {
        _loads.Pause();
        Fade.Reset(0);
        _player.Pause();
        RefreshVolume();
    }

    internal async Task<bool> PauseAsync(double seconds)
    {
        var source = _player.Source;
        if (source == null || !Playing)
        {
            PauseNow();
            return true;
        }
        _loads.Pause();
        var version = _loads.Version;
        bool Current() => version == _loads.Version && _loads.Paused && ReferenceEquals(source, _player.Source);
        if (!await Fade.MoveAsync(false, false, seconds, Current, RefreshVolume) || !Current()) return false;
        _player.Pause();
        return true;
    }

    internal async Task PlayAsync(bool newSource, double seconds)
    {
        var source = _player.Source;
        if (source == null) return;
        if (!newSource) _loads.Resume();
        var version = _loads.Version;
        bool Current() => version == _loads.Version && !_loads.Paused && ReferenceEquals(source, _player.Source);
        if (!Current()) return;
        if (newSource || !Playing) Fade.Reset(PlaybackFade.Seconds(seconds) > 0 ? 0 : 1);
        RefreshVolume();
        if (!Current()) return;
        _player.Play();
        await Fade.MoveAsync(true, false, seconds, Current, RefreshVolume);
    }

    internal async Task<bool> PrepareSkipAsync(double seconds)
    {
        var version = _loads.Version;
        var source = _player.Source;
        bool Current() => version == _loads.Version && ReferenceEquals(source, _player.Source);
        if (!Playing || _loads.Loading) seconds = 0;
        return await Fade.MoveAsync(false, false, seconds, Current, RefreshVolume) && Current();
    }

    internal async Task UpdateTailAsync(double seconds, bool followClock)
    {
        if (_player.Source == null || _loads.Paused || !Playing) return;
        var session = _player.PlaybackSession;
        var duration = PlaybackFade.Seconds(seconds);
        double Remaining() => (session.NaturalDuration - session.Position).TotalSeconds;
        if (duration <= 0 || session.NaturalDuration <= TimeSpan.Zero || Remaining() > duration)
        {
            CancelTail();
            return;
        }
        if (Fade.Moving || Fade.Automatic) return;
        var version = _loads.Version;
        var source = _player.Source;
        bool Current() => version == _loads.Version && !_loads.Paused && ReferenceEquals(source, _player.Source) && Playing;
        Func<double> timeLeft = followClock ? Remaining : null;
        await Fade.MoveAsync(false, true, Math.Min(duration, Math.Max(0, Remaining())), Current, RefreshVolume, timeLeft);
    }
}
