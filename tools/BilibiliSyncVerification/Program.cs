using BilibiliScreenModule;

// Virtual monotonic seconds only: no wall clock, sleeps, Unity, network, or copied implementation.
int passed = 0, failed = 0;
void Check(string name, Func<bool> test)
{
    try
    {
        if (!test()) throw new InvalidOperationException("behavior mismatch");
        Console.WriteLine($"PASS {++passed + failed:00} {name}");
    }
    catch (Exception ex)
    {
        ++failed;
        Console.WriteLine($"FAIL {passed + failed:00} {name}: {ex.Message}");
    }
}
PlaybackSync Fresh(double now = 0) { var s = new PlaybackSync(); s.Reset(now); return s; }
bool Tick(PlaybackSync s, double now, double position = 0, double target = 10,
    bool playing = true, bool frame = true, bool force = false)
    => s.ShouldSeek(now, position, target, playing, frame, force);

Check("initial 8-second grace blocks automatic correction", () =>
{
    var s = Fresh(100);
    return !Tick(s, 100) && !Tick(s, 101) && !Tick(s, 107.999) && !s.Pending;
});
Check("grace expires exactly at 8 seconds and still requires three samples", () =>
{
    var s = Fresh();
    return !Tick(s, 7.9) && !Tick(s, 8) && !Tick(s, 9) && Tick(s, 10) && s.Pending;
});
Check("normal small-error playback never seeks", () =>
{
    var s = Fresh();
    return Enumerable.Range(8, 100).All(t => !Tick(s, t, t, t + .5)) && !s.Pending;
});
Check("automatic playback tolerates exactly 3 seconds", () =>
{
    var s = Fresh();
    return Enumerable.Range(8, 20).All(t => !Tick(s, t, t, t + 3));
});
Check("automatic playback corrects sustained drift just above 3 seconds", () =>
{
    var s = Fresh();
    return !Tick(s, 8, 0, 3.001) && !Tick(s, 9, 0, 3.001) && Tick(s, 10, 0, 3.001);
});
Check("one in-tolerance sample breaks large-drift streak", () =>
{
    var s = Fresh();
    return !Tick(s, 8) && !Tick(s, 9) && !Tick(s, 10, 0, 3)
        && !Tick(s, 11) && !Tick(s, 12) && Tick(s, 13);
});
Check("no frame means no automatic seek even after grace", () =>
{
    var s = Fresh();
    return Enumerable.Range(8, 30).All(t => !Tick(s, t, frame: false)) && !s.Pending;
});
Check("first available frame starts a fresh three-sample streak", () =>
{
    var s = Fresh();
    return !Tick(s, 8, frame: false) && !Tick(s, 9, frame: false)
        && !Tick(s, 10) && !Tick(s, 11) && Tick(s, 12);
});
Check("pending seek cannot reenter before missing-callback timeout", () =>
{
    var s = Fresh();
    return Tick(s, 0, force: true) && Enumerable.Range(1, 14).All(t => !Tick(s, t))
        && !Tick(s, 14.999) && s.Pending;
});
Check("15-second timeout releases pending and starts recovery grace", () =>
{
    var s = Fresh();
    return Tick(s, 0, force: true) && !Tick(s, 15) && !s.Pending
        && !Tick(s, 22.999) && !Tick(s, 23) && !Tick(s, 24) && Tick(s, 25);
});
Check("force queues while pending and waits for complete", () =>
{
    var s = Fresh();
    return Tick(s, 0, force: true) && !Tick(s, 1, target: 20, force: true)
        && !Tick(s, 14, target: 30) && s.Pending;
});
Check("queued force uses latest target after complete", () =>
{
    var s = Fresh();
    bool setup = Tick(s, 0, force: true) && !Tick(s, 1, target: 20, force: true);
    s.Complete(2);
    // The most recent target is already reached: the old queued target must not cause a seek.
    return setup && !Tick(s, 2, position: 30, target: 30) && !s.Pending
        && !Tick(s, 2.1, position: 30, target: 40);
});
Check("queued force seeks newest displaced target immediately after complete", () =>
{
    var s = Fresh();
    bool setup = Tick(s, 0, force: true) && !Tick(s, 1, target: 20, force: true);
    s.Complete(2);
    return setup && Tick(s, 2, target: 40) && s.Pending && !Tick(s, 3, target: 50);
});
Check("queued force survives missing callback and executes at 15 seconds", () =>
{
    var s = Fresh();
    return Tick(s, 0, force: true) && !Tick(s, 1, target: 20, force: true)
        && Tick(s, 15, target: 40) && s.Pending;
});
Check("seek completion enforces 8-second automatic cooldown", () =>
{
    var s = Fresh();
    bool started = Tick(s, 0, force: true);
    s.Complete(2);
    return started && !s.Pending && !Tick(s, 2) && !Tick(s, 9.999)
        && !Tick(s, 10) && !Tick(s, 11) && Tick(s, 12);
});
Check("explicit force bypasses initial grace without a frame", () =>
{
    var s = Fresh();
    return Tick(s, 0, frame: false, force: true) && s.Pending;
});
Check("explicit force bypasses completion cooldown", () =>
{
    var s = Fresh();
    bool started = Tick(s, 0, force: true);
    s.Complete(1);
    return started && Tick(s, 1, target: 20, force: true) && s.Pending;
});
Check("force with exactly .15-second error is consumed without seeking", () =>
{
    var s = Fresh();
    return !Tick(s, 0, target: .15, force: true) && !s.Pending && !Tick(s, 1);
});
Check("paused playback tolerates .15 seconds after grace", () =>
{
    var s = Fresh();
    return !Tick(s, 8, target: .15, playing: false) && !s.Pending;
});
Check("paused playback corrects error above .15 seconds in one sample", () =>
{
    var s = Fresh();
    return Tick(s, 8, target: .151, playing: false) && s.Pending;
});
Check("automatic drift correction works when local player is ahead", () =>
{
    var s = Fresh();
    return !Tick(s, 8, 20, 10) && !Tick(s, 9, 20, 10) && Tick(s, 10, 20, 10);
});
Check("reset clears pending and queued force and restarts initial grace", () =>
{
    var s = Fresh();
    bool setup = Tick(s, 0, force: true) && !Tick(s, 1, force: true);
    s.Reset(100);
    return setup && !s.Pending && !Tick(s, 100) && !Tick(s, 107.999)
        && !Tick(s, 108) && !Tick(s, 109) && Tick(s, 110);
});
Check("reset clears accumulated drift samples", () =>
{
    var s = Fresh();
    bool setup = !Tick(s, 8) && !Tick(s, 9);
    s.Reset(10);
    return setup && !Tick(s, 18) && !Tick(s, 19) && Tick(s, 20);
});
Check("once-per-second slow-buffer sync never degenerates into every-second seek", () =>
{
    var s = Fresh();
    var seeks = new List<int>();
    for (int t = 0; t <= 60; ++t)
    {
        // Decoder is persistently far behind. Completion arrives 4s after each seek;
        // frame is unavailable while that decoder operation is in flight.
        if (seeks.Count > 0 && t == seeks[^1] + 4) s.Complete(t);
        if (Tick(s, t, position: 0, target: t + 10, frame: !s.Pending)) seeks.Add(t);
    }
    return seeks.SequenceEqual(new[] { 10, 24, 38, 52 });
});

Check("missing frame interrupts prior large-drift streak", () =>
{
    var s = Fresh();
    return !Tick(s, 8) && !Tick(s, 9) && !Tick(s, 10, frame: false)
        && !Tick(s, 11) && !Tick(s, 12) && Tick(s, 13);
});

Check("1080p retains source pixels instead of downsampling to 720p", () =>
    VideoPresentation.TextureSize(1920, 1080, 8192) == (1920, 1080));
Check("360p is not artificially upscaled", () =>
    VideoPresentation.TextureSize(640, 360, 8192) == (640, 360));
Check("hardware texture limit preserves aspect", () =>
    VideoPresentation.TextureSize(1920, 1080, 1024) == (1024, 576));
Check("oversized video is bounded to Full HD long edge", () =>
    VideoPresentation.TextureSize(3840, 2160, 8192) == (1920, 1080));
Check("invalid metadata cannot allocate a texture", () =>
    VideoPresentation.TextureSize(0, 1080, 8192) == (0, 0)
    && VideoPresentation.TextureSize(1920, 1080, 0) == (0, 0));
Check("16:9 fills shared screen", () =>
    VideoPresentation.DisplaySize(4, 1920, 1080, 1, 1) == (4f, 2.25f));
Check("4:3 fits without horizontal stretch", () =>
    VideoPresentation.DisplaySize(4, 1440, 1080, 1, 1) == (3f, 2.25f));
Check("portrait fits within shared screen bounds", () =>
    VideoPresentation.DisplaySize(4, 1080, 1920, 1, 1) == (1.265625f, 2.25f));
Check("anamorphic video applies pixel aspect once", () =>
    VideoPresentation.DisplaySize(4, 720, 576, 64, 45) == (4f, 2.25f));

Console.WriteLine($"RESULT {passed}/{passed + failed} passed; {failed} failed");
return failed == 0 ? 0 : 1;
