# Offline furniture asset exporter

Requires the extracted Windows x64 AssetStudio 0.16.53 distribution and the .NET SDK targeting .NET 6. Keep its managed DLLs at the distribution root and native DLLs under `x64/`.

`Offline/Offline.csproj` uses `AssetStudioDir`, defaulting to the repository's `libs/AssetStudio` relative to the project directory. Dependencies remain local; do not commit the distribution or exported game assets. To use another installation, build from the repository root:

```powershell
dotnet build tools/FurnitureAssetExport/Offline/Offline.csproj -c Release -p:AssetStudioDir="C:/path/to/AssetStudio.net6.0-windows_v0.16.53"
```

Missing referenced assemblies or required native FBX/texture decoder DLLs produce an explicit dependency error before assembly resolution. The `x64/*.dll` files are copied beside the executable, preserving the `x64` directory.

The executable takes an export root containing `model-map.json`; optional `--export-root=PATH` selects the model output root, and `--retry-failed` reads previous `results.json`. The map supplies local game bundle paths; `AssetStudioDir` changes build dependencies only. Helper Python scripts retain their local runtime defaults, so inspect and adjust those paths for your input/output environment before running them. Build success does not validate game asset exports.
