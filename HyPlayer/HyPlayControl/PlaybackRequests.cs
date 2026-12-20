using System;
using System.Threading;

namespace HyPlayer.HyPlayControl;

/// <summary>
/// One logical load at a time. A later selection cancels the previous provider, cache and
/// media-open waits before it waits for the shared player. Callbacks still verify the version
/// because some Windows components may complete a canceled operation.
/// </summary>
internal sealed class PlaybackRequests
{
    private readonly object _gate = new();
    private CancellationTokenSource _active;
    private long _version;
    private bool _paused;
    private bool _loading;
    private long _recovered = -1;
    private long _recovering = -1;

    internal bool Paused { get { lock (_gate) return _paused; } }
    internal bool Loading { get { lock (_gate) return _loading; } }
    internal bool Recovering { get { lock (_gate) return _recovering == _version; } }

    internal void Finish(Request request)
    {
        lock (_gate)
            if (_version == request.Version) _loading = false;
    }

    internal void Pause() => Replace(false, true);

    internal void Resume()
    {
        lock (_gate) _paused = false;
    }

    internal bool TryRecover(long version)
    {
        lock (_gate)
        {
            if (version != _version || _paused || _recovered == version) return false;
            _recovering = _recovered = version;
            return true;
        }
    }

    internal void FinishRecovery(long version)
    {
        lock (_gate)
            if (_recovering == version) _recovering = -1;
    }

    internal long Version => Interlocked.Read(ref _version);

    internal readonly struct Request
    {
        internal long Version { get; }
        internal CancellationToken Token { get; }
        internal Request(long version, CancellationToken token)
        {
            Version = version;
            Token = token;
        }
    }

    internal Request Begin() => Replace(true);
    internal void Invalidate() => Replace(false);

    private Request Replace(bool create, bool paused = false)
    {
        CancellationTokenSource old;
        Request result;
        lock (_gate)
        {
            _paused = paused;
            _loading = create;
            old = _active;
            _active = create ? new CancellationTokenSource() : null;
            result = new Request(Interlocked.Increment(ref _version), _active?.Token ?? CancellationToken.None);
        }
        // A cancellation callback may itself select another song. Never invoke it under the gate.
        if (old != null)
        {
            try { old.Cancel(); }
            catch (AggregateException) { /* A broken old listener cannot veto the user's selection. */ }
            finally { old.Dispose(); }
        }
        return result;
    }
}
