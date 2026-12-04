using BilibiliScreenModule;

int checks = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); checks++; }
var t = new TimelineInteraction();
Check(!t.Begin(false, 100, 1, .5), "visitor is read-only");
foreach (double duration in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
    Check(!t.Begin(true, duration, 1, .5), "unknown duration disables timeline");
Check(t.Begin(true, 100, 1, .25) && t.PreviewSeconds == 25, "track click begins preview");
Check(t.Validate(true, 100, 1) && t.PreviewSeconds == 25, "server updates do not mutate preview");
t.Update(.8);
Check(t.Release(true, 100, 1, out long ms) && ms == 80000, "release submits updated preview");
Check(!t.Release(true, 100, 1, out _), "release only once despite IMGUI events");
t.Begin(true, 100, 1, .5);
t.Cancel(); Check(!t.Release(true, 100, 1, out _), "escape/close/focus loss cancel");
t.Begin(true, 100, 1, .5);
Check(!t.Release(true, 100, 2, out _), "channel/video/page generation change cancels");
t.Begin(true, 100, 1, .5);
Check(!t.Release(true, 101, 1, out _), "duration change cancels");
t.Begin(true, 100, 1, .5);
Check(!t.Release(false, 100, 1, out _), "ownership loss cancels");
t.Begin(true, 100, 1, .5); t.Update(-2);
Check(t.PreviewSeconds == 0, "drag left outside clamps");
t.Update(2); Check(t.Release(true, 100, 1, out ms) && ms == 100000, "release outside panel clamps and submits");
t.Begin(true, 100000, 3, 1);
Check(t.Release(true, 100000, 3, out ms) && ms == 86400000, "one-day protocol limit");
t.Begin(true, 10, 4, .3);
Check(t.Release(true, 10, 4, out ms) && ms == 3000, "click without drag submits once");
Check(TimelineInteraction.Milliseconds(.0005) == 1, "millisecond midpoint rounds away");
Check(TimelineInteraction.Milliseconds(86400.01) == 86400000, "milliseconds max boundary");
Check(TimelineInteraction.Milliseconds(100, 12.345) == 12345, "known duration clamp");
Check(TimelineInteraction.ClampSeconds(-10) == 0 && TimelineInteraction.ClampSeconds(double.NaN) == 0, "invalid position clamp");
Check(TimelineInteraction.ClampSeconds(90000) == 86400, "unknown duration manual seek retained");
var playlist = new PlaylistPlayback();
bool Advance(string key = "BV1:1", bool owner = true, bool playing = true, bool busy = false, bool loading = false,
    bool frame = true, double duration = 100, double channel = 100, double local = 99.9, bool next = true) =>
    playlist.TryAdvance(key, owner, playing, busy, loading, frame, duration, channel, local, next);
Check(!Advance(owner: false), "visitor cannot advance playlist");
Check(!Advance(playing: false), "paused ending cannot advance");
Check(!Advance(busy: true) && !Advance(loading: true), "requests and downloads block advance");
Check(!Advance(frame: false), "joining before first frame cannot advance");
Check(!Advance(duration: 0) && !Advance(duration: double.NaN), "unknown duration cannot advance");
Check(!Advance(channel: 99.9), "channel must reach actual duration");
Check(!Advance(local: 10), "late join and decoding wait cannot advance");
Check(!Advance(next: false), "last episode does not loop");
Check(Advance(), "true ending advances");
Check(!Advance(), "failure does not retry every frame");
Check(Advance(key: "BV1:2"), "next page gets its own ending guard");
playlist.Reset(); Check(Advance(), "manual retry restores ending attempt");
playlist.Reset(); Check(Advance(key: "other-room"), "channel reset clears guards");
// Layout coordinates and mouse positions are physical screen pixels, even under IMGUI scaling.
bool Near(float actual, float expected) => float.IsFinite(actual) && Math.Abs(actual - expected) < .002f;
bool At(FloatingPanelLayout panel, float x, float y) => Near(panel.Left, x) && Near(panel.Top, y);
bool Visible(FloatingPanelLayout panel, float screenWidth, float screenHeight) =>
    float.IsFinite(panel.Scale) && panel.Scale > 0 &&
    float.IsFinite(panel.Left) && float.IsFinite(panel.Top) &&
    float.IsFinite(panel.PixelWidth) && float.IsFinite(panel.PixelHeight) &&
    panel.Left >= 0 && panel.Top >= 0 && panel.PixelWidth > 0 && panel.PixelHeight > 0 &&
    panel.Left + panel.PixelWidth <= screenWidth + .002f &&
    panel.Top + panel.PixelHeight <= screenHeight + .002f;

var full = new FloatingPanelLayout();
full.BeginDrag(10, 20); full.DragTo(100, 200);
Check(!full.Dragging && At(full, 0, 0), "uninitialized panel ignores drag");
full.Layout(1920, 1080, 400, 300, 1.25f);
Check(Near(full.Scale, 1.25f), "default layout uses 125 percent scale");
Check(Near(full.PixelWidth, 500) && Near(full.PixelHeight, 375), "125 percent logical size becomes physical pixels");
Check(At(full, 710, 352.5f), "first layout centers physical dimensions");
full.BeginDrag(full.Left + 80, full.Top + 40);
Check(full.Dragging, "valid press starts drag");
full.DragTo(790, 392.5f);
Check(At(full, 710, 352.5f), "stationary pointer preserves grab offset at 125 percent");
full.DragTo(913, 459.5f);
Check(At(full, 833, 419.5f), "125 percent drag follows physical delta without scaling");
full.CancelDrag();
full.Layout(1920, 1080, 400, 300, 1.75f);
Check(Near(full.Scale, 1.75f) && Near(full.PixelWidth, 700) && Near(full.PixelHeight, 525), "175 percent physical dimensions");
Check(At(full, 833, 419.5f), "scale change preserves in-bounds top-left position");
full.BeginDrag(full.Left + 80, full.Top + 40);
full.DragTo(913, 459.5f);
Check(At(full, 833, 419.5f), "stationary pointer preserves grab offset at 175 percent");
full.DragTo(1036, 526.5f);
Check(At(full, 956, 486.5f), "175 percent drag uses same 123 by 67 pixel delta");
full.DragTo(-10000, -10000);
Check(At(full, 0, 0), "drag outside top-left clamps to screen");
full.DragTo(10000, 10000);
Check(At(full, 1220, 555), "drag outside bottom-right clamps physical panel bounds");
full.CancelDrag();
Check(!full.Dragging, "CancelDrag clears dragging state");
full.DragTo(200, 200);
Check(At(full, 1220, 555), "cancelled drag cannot move panel");
full.Layout(800, 600, 400, 300, 1.25f);
Check(At(full, 300, 225) && Visible(full, 800, 600), "screen shrink returns saved window to visible area");
full.Layout(800, 600, 600, 400, 1.25f);
Check(At(full, 50, 100) && Near(full.PixelWidth, 750) && Near(full.PixelHeight, 500), "size change clamps using new physical dimensions");
full.BeginDrag(full.Left + 20, full.Top + 10);
full.Center();
Check(At(full, 25, 50) && !full.Dragging, "Center uses current physical dimensions and cancels drag");
full.DragTo(600, 400);
Check(At(full, 25, 50), "Center prevents stale drag from moving panel");

var fitted = new FloatingPanelLayout();
fitted.Layout(640, 480, 800, 600, 1.75f);
Check(Near(fitted.Scale, 464f / 600), "low resolution screenfit may scale below 100 percent");
Check(Near(fitted.PixelWidth, 800 * 464f / 600) && Near(fitted.PixelHeight, 464), "screenfit uses height bottleneck and preserves aspect ratio");
Check(At(fitted, (640 - fitted.PixelWidth) / 2, 8) && Visible(fitted, 640, 480), "screenfit starts centered with reserved vertical margin");
fitted.Layout(320, 900, 800, 600, 1.75f);
Check(Near(fitted.Scale, 304f / 800) && Near(fitted.PixelWidth, 304) && Visible(fitted, 320, 900), "screenfit also respects width bottleneck after resize");
fitted.Center();
Check(At(fitted, 8, (900 - fitted.PixelHeight) / 2), "Center recomputes screenfit center after resize");

var expandable = new FloatingPanelLayout();
expandable.Layout(1920, 1400, 400, 300, 1.25f);
expandable.BeginDrag(expandable.Left + 10, expandable.Top + 10);
expandable.DragTo(1410, 1010); expandable.CancelDrag();
Check(At(expandable, 1400, 1000), "panel can be positioned near bottom before advanced expansion");
expandable.Layout(1920, 1400, 400, 600, 1.25f);
Check(Near(expandable.PixelHeight, 750) && At(expandable, 1400, 650), "advanced expansion clamps newly enlarged height");
expandable.Layout(1920, 1400, 400, 300, 1.25f);
Check(Near(expandable.PixelHeight, 375) && At(expandable, 1400, 650), "advanced collapse preserves valid position");

var mini = new FloatingPanelLayout();
mini.Layout(1920, 1400, 240, 100, 1.25f);
Check(Near(mini.PixelWidth, 300) && Near(mini.PixelHeight, 125), "mini has its own scaled dimensions");
mini.BeginDrag(mini.Left + 15, mini.Top + 10);
mini.DragTo(115, 210); mini.CancelDrag();
Check(At(mini, 100, 200) && At(expandable, 1400, 650), "moving mini preserves full panel position");
expandable.Center();
Check(At(expandable, 710, 512.5f) && At(mini, 100, 200), "centering full preserves mini position");
mini.Layout(1920, 1400, 240, 100, 1.75f);
expandable.Layout(1920, 1400, 400, 300, 1.25f);
Check(At(mini, 100, 200) && At(expandable, 710, 512.5f) && Near(mini.Scale, 1.75f) && Near(expandable.Scale, 1.25f), "repeated mode layouts retain independent positions and scale");
mini.Center();
Check(At(mini, 750, 612.5f) && At(expandable, 710, 512.5f), "mini centers with its own dimensions without moving full");

foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    var safe = new FloatingPanelLayout();
    safe.Layout(1920, 1080, 400, 300, invalid);
    Check(Near(safe.Scale, 1.25f) && Visible(safe, 1920, 1080), "non-finite requested scale falls back to 125 percent");
    safe.BeginDrag(invalid, 100); safe.BeginDrag(100, invalid);
    Check(!safe.Dragging && At(safe, 710, 352.5f), "non-finite pointer cannot start drag");
    safe.BeginDrag(730, 362.5f);
    safe.DragTo(invalid, 200); safe.DragTo(200, invalid);
    Check(safe.Dragging && At(safe, 710, 352.5f), "non-finite drag pointer does not poison existing position");
    safe.DragTo(750, 392.5f);
    Check(At(safe, 730, 382.5f), "valid drag resumes with original offset after non-finite event");
    safe.CancelDrag();
    safe.Layout(invalid, 1080, 400, 300, 1.25f);
    Check(Visible(safe, 1, 1080), "non-finite screen width safely normalizes");
    safe.Layout(1920, invalid, 400, 300, 1.25f);
    Check(Visible(safe, 1920, 1), "non-finite screen height safely normalizes");
    safe.Layout(1920, 1080, invalid, 300, 1.25f);
    Check(Near(safe.PixelWidth, 1.25f) && Visible(safe, 1920, 1080), "non-finite logical width safely normalizes");
    safe.Layout(1920, 1080, 400, invalid, 1.25f);
    Check(Near(safe.PixelHeight, 1.25f) && Visible(safe, 1920, 1080), "non-finite logical height safely normalizes");
}
foreach (float invalidSize in new[] { 0f, -100f })
{
    var safe = new FloatingPanelLayout();
    safe.Layout(invalidSize, invalidSize, invalidSize, invalidSize, 1.25f);
    Check(Visible(safe, 1, 1), "non-positive dimensions produce finite visible geometry");
}
var scaleLimits = new FloatingPanelLayout();
scaleLimits.Layout(1920, 1080, 400, 300, .1f);
Check(Near(scaleLimits.Scale, 1), "requested scale below range clamps to 100 percent");
scaleLimits.Layout(1920, 1080, 400, 300, 10);
Check(Near(scaleLimits.Scale, 1.75f), "requested scale above range clamps to 175 percent");
// Reproduce selecting an episode beyond the first page: Resolve replaces the
// source with an empty one before publishing the same collection's metadata.
var episodes = new EpisodePagination();
episodes.Open(0, 25, false);
Check(episodes.Page == 0 && episodes.Pages == 4, "collection initially has four pages");
foreach (int page in new[] { 1, 2, 3 })
{
    episodes.Move(1);
    Check(episodes.Page == page, "browse to a later collection page");
    for (int frame = 0; frame < 10; frame++) episodes.Refresh(0, true);
    Check(episodes.Page == page && episodes.Pages == 4, "empty metadata during episode switch preserves page and page count");
    episodes.Refresh(25, true);
    episodes.Refresh(25, false);
    Check(episodes.Page == page && episodes.Pages == 4, "restored metadata keeps the browsed page after switching episode");
}
episodes.Refresh(9, false);
Check(episodes.Page == 1 && episodes.Pages == 2, "genuinely shorter collection clamps to last valid page");
episodes.Refresh(0, false);
Check(episodes.Page == 0 && episodes.Pages == 1, "resolved empty collection resets pagination");
episodes.Open(18, 25, false);
Check(episodes.Page == 2, "opening selector locates currently playing episode");
episodes.Move(-1); episodes.Refresh(25, false);
Check(episodes.Page == 1, "metadata updates do not force page to current playing episode");
episodes.Move(-100); Check(episodes.Page == 0, "previous page stops at beginning");
episodes.Move(100); Check(episodes.Page == 3, "next page stops at end");
Console.WriteLine($"Bilibili UI verification passed: {checks} assertions.");
