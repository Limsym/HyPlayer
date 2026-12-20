using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace HyPlayer.HyPlayControl;

// Every manual control takes over the current gain. A superseded transition can never finish
// the previous action (pause / advance), even if its delayed continuation wakes up late.
internal sealed class PlaybackFade
{
    private readonly object _gate = new();
    private long _version;
    private bool _moving;
    private bool _automatic;
    private bool _rising;
    private double _gain = 1;

    internal bool Moving { get { lock (_gate) return _moving; } }
    internal bool Automatic { get { lock (_gate) return _automatic; } }
    internal bool Rising { get { lock (_gate) return _rising; } }
    internal double Gain { get { lock (_gate) return _gain; } }
    internal long Version { get { lock (_gate) return _version; } }

    internal static double Unit(double value) =>
        double.IsNaN(value) || value <= 0 ? 0 : Math.Min(1, value);

    internal static double Seconds(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) || value <= 0 ? 0 : Math.Min(10, value);

    internal static double Interpolate(double start, bool rising, double elapsed, double duration)
    {
        var fraction = duration <= 0 ? 1 : Unit(elapsed / duration);
        return Unit(start) * (1 - fraction) + (rising ? fraction : 0);
    }

    internal void Reset(double gain)
    {
        lock (_gate)
        {
            _version++;
            _gain = Unit(gain);
            _moving = _automatic = _rising = false;
        }
    }

    internal async Task<bool> MoveAsync(bool rising, bool automatic, double seconds, Func<bool> current,
        Action changed, Func<double> remaining = null)
    {
        var duration = Seconds(seconds);
        long turn;
        double start;
        lock (_gate)
        {
            if (automatic && (_moving || _automatic)) return false;
            turn = ++_version;
            _rising = rising;
            _automatic = automatic;
            _moving = true;
            start = _gain;
        }
        var clock = Stopwatch.StartNew();
        var finished = false;
        try
        {
            while (true)
            {
                if (turn != Version || !current()) return false;
                var elapsed = clock.Elapsed.TotalSeconds;
                var value = Interpolate(start, rising, elapsed, duration);
                if (remaining != null && duration > 0)
                    value = Math.Min(start, Unit(remaining() / duration));
                lock (_gate)
                {
                    if (turn != _version) return false;
                    _gain = value;
                }
                changed();
                if (value == (rising ? 1 : 0))
                {
                    finished = turn == Version && current();
                    return finished;
                }
                // A stalled device or a paused clock may hold the reported position fixed.
                if (elapsed > duration * 4 + 1) return false;
                await Task.Delay(16);
            }
        }
        finally
        {
            lock (_gate)
            {
                if (turn == _version)
                {
                    _moving = false;
                    // An automatic fade stays latched at its end until a seek or new source.
                    if (!finished) _automatic = false;
                }
            }
        }
    }
}
