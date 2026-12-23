# Original game environment prefab previews

The installed game manifest supplies the canonical `assetPath` for each prefab. The exporter matches that path against `AssetBundle.m_Container` on its primary bundle and follows the referenced GameObject. Reports record the exact serialized `container` key, mesh and vertex counts, and the relative path of the FBX preview when the object contains geometry.

The catalog stores source identities for layout-driven loading in the live game. Use the manifest's `assetPath` with the initialized YooAsset `DefaultPackage`. Check `CheckLocationValid(assetPath)`, keep the returned `AssetHandle` while the instance is in use, and release it after destroying the instance. Bundle IDs and hashes are tied to the catalog's `packageVersion`. The FBX previews retain meshes and decoded textures. Shader behavior, animation, particles, and gameplay components require native loading.

Run in PowerShell from the repository root. The prebuilt SceneExport offline tool provides the AssetStudio dependencies.

```powershell
python -B tools/SceneExport/NativePrefab/map_prefabs.py --output artifacts/native-environment-stage --include '^Assets/Scenes/HomeStage/' --include '^Assets/Scenes/Asset/通用环境/' --include '^Assets/Scenes/Login/Assets/FogPlane_Login_Day\.prefab$' --include '^Assets/ResBundle/Life/采集物/(?!捕虫/|钓鱼/)'
dotnet build tools/SceneExport/NativePrefab/NativePrefab.csproj -c Release
tools/SceneExport/NativePrefab/bin/Release/net6.0/NativePrefab.exe artifacts/native-environment-stage
python -B tools/SceneExport/NativePrefab/catalog.py artifacts/native-environment-stage
```

The executable accepts optional bundle IDs to rerun individual groups. Complete runs produce `native-prefab-catalog.json` and keep their detailed group reports in `results`. `preview_exported` entries have an FBX with mesh data. `no_preview_geometry` entries still have an exact source GameObject match. Use the report status to choose which entries to show as preview meshes.

Each `sourceRoot` stores the original local position, XYZW quaternion and scale. The exporter preserves this transform in the FBX with coordinate conversion. For example, the mining prefab's original X position is `-0.53` and the FBX position is `+0.53`. The staged Sakura and mining previews both declare a unit scale factor of 1 cm and preserve the numeric source translation values. `NativePrefab.exe <staging> --inspect <bundle ID>` can recover source transforms for older reports without converting textures or geometry again.
