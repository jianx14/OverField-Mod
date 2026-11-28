namespace BilibiliScreenModule;

internal sealed class PlaylistPlayback
{
    private string _attempted = "";
    public void Reset() => _attempted = "";
    public bool TryAdvance(string key, bool owner, bool playing, bool busy, bool loading, bool hasFrame,
        double duration, double channelPosition, double localPosition, bool hasNext)
    {
        if (!owner || !playing || busy || loading || !hasFrame || !hasNext || key == _attempted ||
            TimelineInteraction.ValidDuration(duration) == 0 || !double.IsFinite(channelPosition) ||
            !double.IsFinite(localPosition) || channelPosition < duration || localPosition < Math.Max(0, duration - 1.5)) return false;
        _attempted = key;
        return true;
    }
}
