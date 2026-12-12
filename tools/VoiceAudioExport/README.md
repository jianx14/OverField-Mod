# Offline voice WAV exporter

Read-only input: artifacts/voice-export-20261211/disk-map.json and installed local Unity bundles. Does not launch the game or call an API. Uses the original AssetStudio 0.16.53 DLLs and AudioClipConverter.ConvertToWav with FMOD. Requires installed .NET 6 x64 runtime; build uses available dotnet SDK.

Build dependencies are configured with the MSBuild `AssetStudioDir` property. It defaults to the repository's `libs/AssetStudio`, resolved relative to each project directory (including the nested Audit project). Extract the Windows x64 AssetStudio 0.16.53 distribution there, keeping managed DLLs at its root and `x64/fmod.dll` in place, or override the property:

```powershell
dotnet build tools/VoiceAudioExport/VoiceAudioExport.csproj -c Release -p:AssetStudioDir="C:/path/to/AssetStudio.net6.0-windows_v0.16.53"
dotnet build tools/VoiceAudioExport/Audit/Audit.csproj -c Release -p:AssetStudioDir="C:/path/to/AssetStudio.net6.0-windows_v0.16.53"
```

Missing referenced managed DLLs (or FMOD for the audio exporter) produce an explicit dependency error before assembly resolution. Dependencies and exported game assets remain local and should not be committed. `AssetStudioDir` changes build dependencies only; input/output paths remain runtime arguments, and helper scripts retain their local runtime defaults for adjustment before use. Build success does not validate exported audio.

Run the apphost **EXE**, not `dotnet VoiceAudioExport.dll`: AssetStudio's legacy FMOD preloader locates x64/fmod.dll relative to the process executable. The project copies the native DLL to x64/ beside its EXE. Chinese output names and paths are retained.

The FMOD DllImportResolver loads `Path.Combine(AppContext.BaseDirectory, "x64", "fmod.dll")`, using the native library copied into the build output. It does not depend on the original AssetStudio installation path or the process working directory. Keep `x64/fmod.dll` beside the apphost when moving the build output. The Audit project does not decode audio and does not use this resolver.

From the workspace root, run four independent processes, one per shard (0 through 3):

```powershell
& ./tools/VoiceAudioExport/bin/Release/net6.0/VoiceAudioExport.exe artifacts/voice-export-20261211 0 4
```

An optional fourth argument limits the number of selected bundles (for a small sample). Every bundle writes results-00.json through results-03.json atomically. A complete successful bundle is skipped on resumption; failed bundles are retried, retaining already journaled successful outputs. Completed-bundle checks require all expected asset paths mapped and zero failed clips. No output file is overwritten. Existing path collisions gain an explicit __bINDEX_pPATHID suffix; another collision is recorded as an error.

The exporter maps AssetBundle.m_Container asset paths through PPtr.TryGet to the actual AudioClip; no clip-name guessing. Expected paths missing or pointing at empty/non-audio objects are recorded explicitly. All AudioClips are exported, including any orphan objects not in the expected list, which are placed under UNKNOWN if necessary.

Each clip includes bundle, pathID, actual source asset path, name, language, relative file (`audio/CN/...wav` or `audio/JPN/...wav`), PCM seconds/rate/channels/bits/peak/nonzero, original compression and duration, output byte size, collision flag, and status. RIFF size, WAVE signature, chunk bounds, PCM16 format, channel alignment, byte rate, and full duration are checked. Duration tolerance is max(100 ms, 0.5%); mismatch is retained as an output and reported as an issue. Completely silent PCM is retained with silent=true.

After all shards finish:

```powershell
& ./tools/VoiceAudioExport/Finalize.ps1 artifacts/voice-export-20261211
```

This produces merged results.json and export-summary.json, compares successful asset paths to all expected logical assets, verifies each recorded WAV exists, and reports language/compression/size/duration totals, missing paths, collisions, silence, null containers and errors. Exit 2 indicates unresolved issues.

`Audit/Audit.csproj` separately reads a bundle and writes an object-type/container inventory without decoding or altering input. The shared voice collection bundle 8863 was audited as a prefab bundle with no AudioClip objects (results-shared-audit.json).
