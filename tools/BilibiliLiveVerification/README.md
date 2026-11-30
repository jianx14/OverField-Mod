# Independent live bridge verification

Run from repository root (does not build the module):

```powershell
dotnet run --project tools/BilibiliLiveVerification/BilibiliLiveVerification.csproj -- --ffmpeg="D:\path\ffmpeg.exe" --room=6
```

The verification project targets .NET 6 and requires a .NET 6 SDK plus the repository's `libs/Newtonsoft.Json.dll` (the project reference is a local file, with no NuGet version selected here). Without `--ffmpeg`, offline metadata/security tests still run. Supplying `--ffmpeg=<absolute executable path>` enables the synthetic FLV, compatibility prebuffer/range/lifecycle, and real decoder checks. `--room` is optional and only resolves public live metadata; upstream signed URLs and room titles are never printed. Real API availability is reported separately and is not a deterministic offline assertion.

The project links existing media helpers without changing those files or their projects. It uses an in-memory HTTP handler for deterministic API/CDN fixtures, while `LiveSource` always enforces its production HTTPS CDN URL policy. The real FFmpeg test generates a synthetic AVC/AAC FLV in memory, sends it through the private local FLV route and checks the returned fragmented MP4 with a real decoder. The compatibility test also checks that resolving waits for a later completed segment and that the first segment is not replayed from the queue. Additional hanging-stream tests prove process exit on player disconnect, cancellation, room replacement and disposal. No media fixture or playback file is written to disk.

`LiveSource` public API:

```csharp
public sealed class LiveSource : IDisposable
{
    public Task<string> ResolveAsync(long roomId, CancellationToken token);
    public string Title { get; }
    public string Status { get; }
    public long RoomId { get; } // canonical room ID
    public string? Error { get; }
}
```

A successful `ResolveCompatibleAsync` waits until the first closed MP4 and at least one later closed segment are available, then returns the first segment URL; the first segment is served once and is never put back into the `TryTakeNext` queue. Keep the source and the resolve cancellation token alive while playing. HEAD is metadata-only; every player GET creates a fresh FFmpeg process at the current upstream live edge. Stop/dispose the source when stopping playback. Resolve replaces and cancels the previous session and rotates its random capability. A second simultaneous player GET receives 409.

The implementation deliberately chooses the allowed HTTP-FLV fallback rather than parsing remote HLS playlists. Only actual API `http_stream` / `flv` / `avc` candidates qualify. URLs must already be HTTPS with port 443 and no userinfo; no automatic HTTP upgrade occurs. Production allowlist is exactly `bilivideo.com` and `bilivideo.cn` including subdomains, with DNS addresses validated on the actual connection. `biliapi.net` is not enabled without evidence. Redirects must satisfy the same policy. FFmpeg is forced to FLV input and receives only the local capability URL with protocol whitelist `http,tcp`; it cannot parse remote playlists or read files. stderr is drained into a fixed buffer and discarded.

Output is close-delimited HTTP 200 `video/mp4` from stdout, with no range/seek support, no duration and no disk cache. Slow clients naturally backpressure the bounded byte/pipe/socket buffers. API resolution, startup output, source inactivity and blocked writes have 30-second deadlines. This validates actual container generation and decoding, not Unity VideoPlayer's platform-specific acceptance of close-delimited fMP4; a Unity runtime smoke test remains necessary.
