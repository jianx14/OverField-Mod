namespace BilibiliScreenModule;

// Seeks flush decoder buffers. Never chase a moving server clock while a seek is pending.
internal sealed class PlaybackSync
{
    private bool _pending, _forced;
    private double _seekAt, _automaticAt;
    private int _driftSamples;
    internal bool Pending => _pending;
    internal void Reset(double now)
    {
        _pending = _forced = false; _driftSamples = 0; _automaticAt = now + 8;
    }
    internal void Complete(double now)
    {
        if (!_pending) return;
        _pending = false; _driftSamples = 0; _automaticAt = now + 8;
    }
    internal bool ShouldSeek(double now, double position, double target, bool playing, bool hasFrame, bool force)
    {
        _forced |= force;
        if (!hasFrame || !playing) _driftSamples = 0;
        if (_pending)
        {
            if (now - _seekAt < 15) return false;
            // A lost callback must not disable synchronization forever.
            _pending = false; _automaticAt = now + 8; _driftSamples = 0;
        }
        double drift = Math.Abs(position - target);
        bool seek = false;
        if (_forced) { _forced = false; seek = drift > .15; }
        else if (now >= _automaticAt && hasFrame)
        {
            if (!playing) seek = drift > .15;
            else
            {
                _driftSamples = drift > 3 ? _driftSamples + 1 : 0;
                seek = _driftSamples >= 3;
            }
        }
        if (!seek) return false;
        _pending = true; _seekAt = now; _driftSamples = 0;
        return true;
    }
}
