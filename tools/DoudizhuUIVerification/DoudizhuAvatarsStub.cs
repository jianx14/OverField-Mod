// Native avatar resources are deliberately outside this offline layout fixture.
// Production uses UIReader/UIResLoader and atlas-aware drawing, which must be
// verified in the real game; null here exercises the neutral avatar fallback.
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ArcadeModule;

internal sealed class DoudizhuAvatars : IDisposable
{
    public static readonly List<DoudizhuAvatars> Created = new();
    internal string SelfId { get; set; } = "";
    internal bool Disposed { get; private set; }
    internal DoudizhuAvatars() => Created.Add(this);
    internal Sprite? Get(JObject player) => null;
    internal static bool Draw(Rect bounds, Sprite? sprite) => false;
    public void Dispose() => Disposed = true;
}
