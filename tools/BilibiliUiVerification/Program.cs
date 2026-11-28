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
Console.WriteLine($"Bilibili UI verification passed: {checks} assertions.");
