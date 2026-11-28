# Partial static scene recovery

Open this project with Unity 6000.0.23f1 using the built-in renderer. Target source is Home_Day_001_Modify, bundle 4434, built with Unity 2021.3.45f2c1. No original game DLLs or scripts are included.

The deliverable uses exported FBX geometry. It is a partial static scene, not the complete original map: the source contains 16 root objects and the available export contains eight FBX files, including the main scene, background and time-of-day geometry. Native Terrain, particles, scene-global lighting and gameplay are not reconstructed by FBX.

Open Assets/Scenes/ExportedScene.unity if present, then enter Play Mode. Hold the right mouse button and use WASD/Q/E to fly; Shift accelerates. Camera controls require the legacy Unity Input Manager. The project has a single enabled build scene.

Commands use the installed Unity executable with `-batchmode -projectPath "<project>" -executeMethod <entry> -logFile "<log>"`. Do not pass -quit; entries exit when done.

- `SceneExport.ImportFbx -fbxSource "<folder>"`: recursively imports FBX and supported images, retaining exported node transforms; no inferred placement or arbitrary offsets. Use only the actual scene FBX folder, never dependency prefab exports. The menu Scene Export > Import FBX folder uses Incoming.
- `MaterialRepair.Run`: repairs project materials for Standard (_BaseMap to _MainTex, _BaseColor to _Color, normal and alpha modes), clears unresolved external textures. It skips failed native extraction assets.
- `SceneExport.Validate`: in a separate fresh editor process, reopens the scene, checks geometry, missing scripts and project asset references, then observes Play Mode for three seconds and checks the free-flight camera.
- `ScenePolish.Run`: disables TOD, projection, collision-display and effects roots without deleting them; saves the free-flight camera aimed at the main-scene root, excluding remote activity-furniture templates from framing.
- `ScenePreview.Render`: GPU batchmode, omit -nographics. Writes three 1280x720 previews and approximate non-background coverage to Evidence.

Run-Export.ps1 wraps the import and validation entries. Package-Project.ps1 copies only project content and selected concise evidence, excluding failed native extracted assets, historical logs and editor caches. Run packaging after import, repair and validation complete, with an empty destination.

The native loading experiments remain as diagnostic source only. Unity 6 accepted all 1268 bundles; Edit Mode scene loading was rejected. Play Mode loaded the scene but retaining source hierarchy failed on unknown script slots, and a whitelist reconstruction attempt subsequently crashed inside native activation. Native extraction is not the delivered route and should not be rerun as part of normal opening or validation.

Evidence statuses are explained in DELIVERY.md. A compiled exporter alone is not proof of a recovered runnable map. Visual fidelity requires separate comparison; Standard shader conversion does not reproduce custom game rendering, and missing source textures cannot be invented.
