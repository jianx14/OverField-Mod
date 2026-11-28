namespace BilibiliScreenModule;

// Pure .NET gesture state: snapshots never overwrite an active preview.
internal sealed class TimelineInteraction
{
    public bool Active { get; private set; }
    public double PreviewSeconds { get; private set; }
    private long _generation;
    private double _duration;
    public static double ValidDuration(double value) => double.IsFinite(value) && value > 0 ? value : 0;
    public static double ClampSeconds(double value, double duration = 0) =>
        Math.Clamp(double.IsFinite(value) ? value : 0, 0, ValidDuration(duration) > 0 ? Math.Min(duration, 86400) : 86400);
    public static long Milliseconds(double seconds, double duration = 0) => (long)Math.Round(ClampSeconds(seconds, duration) * 1000, MidpointRounding.AwayFromZero);
    public bool Begin(bool owner, double duration, long generation, double fraction)
    {
        Cancel();
        if (!owner || ValidDuration(duration) == 0) return false;
        Active = true; _generation = generation; _duration = duration;
        Update(fraction); return true;
    }
    public void Update(double fraction)
    {
        if (Active) PreviewSeconds = ClampSeconds((double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0) * _duration, _duration);
    }
    public bool Validate(bool owner, double duration, long generation)
    {
        if (Active && (!owner || generation != _generation || ValidDuration(duration) != _duration)) Cancel();
        return Active;
    }
    public bool Release(bool owner, double duration, long generation, out long milliseconds)
    {
        milliseconds = 0;
        if (!Validate(owner, duration, generation)) return false;
        milliseconds = Milliseconds(PreviewSeconds, _duration); Cancel(); return true;
    }
    public void Cancel() => Active = false;
}
