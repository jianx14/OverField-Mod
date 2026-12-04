# Scene diagnostics verification

Run from the workspace root:

```powershell
dotnet run --project private-server/SceneDiagnostics.Verify/SceneDiagnostics.Verify.csproj
```

The net9 executable links production `SceneDiagnostics.cs` and `ScenePacketDiagnostics.cs`; no game is launched and no authentication or account state is accessed. Mono.Cecil checks the actual `libs/Assembly-CSharp.dll` property types and inherited singleton getters without executing Interop code. Runtime stubs test count-only reads, input immutability, privacy, error isolation, main-thread affinity, ten-second throttling, and bounded report counts. Packet tests cover coalesced frames, bytewise and randomized fragments, compressed payload skipping, truncated/malformed streams, throwing loggers, and random input.

## Integration

Call `SceneDiagnostics.Start()` on the game main thread after direct-mode setup; call `SceneDiagnostics.Tick()` from the main-thread update and `SceneDiagnostics.Stop()` during shutdown or failed initialization. A Start opens one window of at most 60 samples with a minimum ten-second interval. Unknown or unavailable values appear as `?`. No Harmony hooks are installed.

Verified properties:

- `Il2CppInutan.PlayerSystem.Instance.PlayerEntities.Count`
- `Il2CppInutan.PlayerSystem.Instance.OtherPlayerModels.Count`
- `Il2Cpp.SceneSystem.Instance.CurrentSceneID` (note namespace)
- `Il2CppInutan.ScenesManagerSystem.Instance._SceneDataNotice.Data.SceneId`
- `Il2CppInutan.ScenesManagerSystem.Instance._SceneDataNotice.Data.ChannelId`
- `Il2CppInutan.ScenesManagerSystem.Instance._SceneDataNotice.Data.Players.Count`

The last three are retained last-notice state, not live packet counters. Entity counts can include the local player. The module never enumerates or modifies dictionaries, reads player keys, or formats objects/exception messages. It logs scene/channel numbers and collection counts only. Reading snapshots cannot establish that every remote avatar rendered successfully; compare wire payload counts with model/entity counts to narrow the problem.
