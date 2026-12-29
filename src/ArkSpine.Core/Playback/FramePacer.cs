namespace ArkSpine.Core.Playback;

public enum FrameRate { Display = 0, Fps30 = 30, Fps60 = 60 }

public sealed record FrameRates(FrameRate PluggedIn, FrameRate OnBattery)
{
    public static FrameRates Defaults { get; } = new(FrameRate.Display, FrameRate.Fps30);

    public FrameRate ForSupply(bool pluggedIn) => pluggedIn ? PluggedIn : OnBattery;

    public static FrameRates FromStorage(object? ac, object? battery)
    {
        static FrameRate Read(object? value, FrameRate fallback) =>
            value is int number && Enum.IsDefined((FrameRate)number) ? (FrameRate)number : fallback;
        return new(Read(ac, Defaults.PluggedIn), Read(battery, Defaults.OnBattery));
    }
}

/// <summary>Choose which compositor callbacks to draw. Skipped time is still applied to the next pose.</summary>
public sealed class FramePacer
{
    private FrameRate _rate;
    private long _lastDraw;
    private double _due;

    public void Reset()
    {
        _rate = FrameRate.Display;
        _lastDraw = 0;
        _due = 0;
    }

    public bool TryAdvance(TimeSpan now, FrameRate rate, out float elapsed)
    {
        elapsed = 0;
        long ticks = now.Ticks;
        if (ticks <= _lastDraw) return false;

        if (rate != FrameRate.Display)
        {
            // Carry the deadline forward, rather than restarting a timer after each frame.
            // This also distributes a 30/60 cap over non-integral refresh ratios (e.g. 144 Hz).
            double step = (double)TimeSpan.TicksPerSecond / (int)rate;
            if (_rate != rate) _due = _lastDraw + step;
            _rate = rate;
            const long tolerance = TimeSpan.TicksPerMillisecond;
            if (ticks + tolerance < _due) return false;
            _due += step;
            if (_due <= ticks + tolerance) _due = ticks + step; // never burst after a stall
        }
        else _rate = rate;

        elapsed = (float)((ticks - _lastDraw) / (double)TimeSpan.TicksPerSecond);
        _lastDraw = ticks;
        return true;
    }
}
