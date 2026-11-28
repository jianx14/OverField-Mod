# Partial static scene delivery

Unity 6000.0.23f1, built-in rendering pipeline. Target source: Home_Day_001_Modify (bundle 4434), originally built with Unity 2021.3.45f2c1.

## Scope

The delivered route imports eight available FBX files from actual scene roots, including main-scene, background and time-of-day geometry. The original native scene has 16 roots. This is a partial static scene; the number of exported geometry files does not establish that all source objects were recovered. No dependency prefab collection should be mistaken for original placed scene instances.

No original game DLL or game script is included. FBX does not reconstruct native Terrain, particles, scripts, animation/gameplay logic, global lightmaps, navmesh, occlusion or custom rendering. Materials use Standard with a best-effort property conversion; absent textures and custom shader effects remain limitations.

## Evidence

- Evidence/fbx-result.json: import outcome and input paths; fbx-imported means the scene was saved, not necessarily visually validated.
- Evidence/material-repair-result.json: Standard material repair counts; no original game shaders are included.
- Evidence/validation-result.json: fresh-editor reopening and three seconds of Play Mode, checking geometry, free-flight camera, missing scripts and project references. Status playmode-validated is required to claim the partial scene runs.
- Evidence/preview-result.json and scene-preview images: actual GPU camera output. Coverage is an approximate non-background metric, not a test of map completeness or visual equivalence.
- Evidence/compile-unity6.log: compile against installed Unity 6 assemblies; not a substitute for editor/runtime evidence.
- Evidence/native-result.json and native-play-result.json: historical native-path experiments. Unity accepted 1268 bundles, Edit Mode rejected SceneManager loading, Play Mode hierarchy persistence failed on unknown scripts, and later whitelist reconstruction crashed during native activation. Native-path failure does not invalidate separately tested FBX results.

TOD, projection, collision-display, effects and activity-furniture template roots are disabled without deletion to present the static main scene. Preview and saved camera frame the main-scene root. This is an explicit reduction of the visible partial scene, not recovery of original gameplay visibility rules.

The copied project excludes failed native Extracted assets except those actually required by the validated final scene, and excludes the ExtractedScene prefab, enormous historical logs and Library/Temp caches. Detailed native crash logs remain in the source workspace, not in the deliverable.

Open Assets/Scenes/ExportedScene.unity if present. Hold right mouse + WASD/Q/E; Shift accelerates. Run-Export.ps1 -Mode Validate repeats validation. A synthetic smoke scene, if ever used, is explicitly labelled and is not recovered game content.
