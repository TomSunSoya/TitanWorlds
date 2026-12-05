using System;

// Test-only acceptance window. Invalid samples and long unobserved gaps reset
// the consecutive interval. It never writes game state.
internal sealed class P4LandingWindow
{
    readonly long _requiredTicks;
    long _firstTick = -1, _lastTick = -1;
    internal P4LandingWindow(long requiredTicks) { _requiredTicks = requiredTicks; }
    internal long TickSpan => _firstTick < 0 ? 0 : _lastTick - _firstTick;
    internal int Samples { get; private set; }
    internal double MinimumGap { get; private set; }
    internal double MaximumGap { get; private set; }
    internal double MaximumSpeed { get; private set; }
    internal double MaximumFrameError { get; private set; }

    internal bool Observe(long tick, bool stable, double gap, double speed, double frameError)
    {
        if (tick <= _lastTick) return false;
        if (!stable || double.IsNaN(gap) || double.IsNaN(speed) || double.IsNaN(frameError) ||
            double.IsInfinity(gap) || double.IsInfinity(speed) || double.IsInfinity(frameError))
        {
            Reset();
            _lastTick = tick;
            return false;
        }
        if (_firstTick < 0 || tick - _lastTick > 4)
        {
            Reset();
            _firstTick = tick;
            MinimumGap = MaximumGap = gap;
        }
        _lastTick = tick;
        Samples++;
        MinimumGap = Math.Min(MinimumGap, gap);
        MaximumGap = Math.Max(MaximumGap, gap);
        MaximumSpeed = Math.Max(MaximumSpeed, speed);
        MaximumFrameError = Math.Max(MaximumFrameError, frameError);
        return TickSpan >= _requiredTicks;
    }

    internal void Reset()
    {
        _firstTick = _lastTick = -1;
        Samples = 0;
        MinimumGap = MaximumGap = MaximumSpeed = MaximumFrameError = 0;
    }
}
