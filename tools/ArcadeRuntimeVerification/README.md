# Arcade runtime verification

Run from the repository root:

```powershell
dotnet run --project tools/ArcadeRuntimeVerification/ArcadeRuntimeVerification.csproj -c Release
```

This executable links the real `ArcadeModule/ArcadeRuntime.cs` and the repository's Newtonsoft.Json assembly. Network, Unity, world, beacon and native UI dependencies are lightweight stubs; no module source is copied or changed.

The checks cover case-insensitive channel acceptance, foreign-channel rejection, timestamp/version ordering, Reset clearing UI membership, disconnect/channel-not-ready clearing UI and setting a blocking status, channel-switch waiting status, stale request successes/failures and queued notifications, and monotonic same-match server time with independent calibration for a new match.

Requests use controllable TaskCompletionSource replies. Tests drive the actual notification queue and Update method; reflection is limited to inspecting private state and explicitly invoking Reset. Old replies deliberately claim the new channel to prove epoch filtering, rather than merely relying on channel mismatch filtering.

Scope: the native UI stub records ClearState, Apply and SetStatus calls. OperationsEnabled is a contract-level proxy for cleared state/nonempty transport status. These tests do not execute actual NativeArcadeUI button rendering, Harmony patches, Unity scene/world geometry, or ArcadeWorld.Tick. Those require separate native/UI and world tests.

The process exits nonzero when any check fails and prints a result for each check plus an overall count.
