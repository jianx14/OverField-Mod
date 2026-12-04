namespace BilibiliScreenModule;

// Resolving a new episode temporarily replaces source metadata with an empty list.
// That interval must not be treated as a newly empty or shorter collection.
internal sealed class EpisodePagination
{
    public const int Rows = 8;
    public int Page { get; private set; }
    public int Pages { get; private set; } = 1;

    public void Open(int currentIndex, int count, bool loading)
    {
        Page = Math.Max(0, currentIndex) / Rows;
        Refresh(count, loading);
    }
    public void Refresh(int count, bool loading)
    {
        if (count == 0 && loading) return;
        Pages = Math.Max(1, (count + Rows - 1) / Rows);
        Page = Math.Clamp(Page, 0, Pages - 1);
    }
    public void Move(int direction) => Page = Math.Clamp(Page + direction, 0, Pages - 1);
}
