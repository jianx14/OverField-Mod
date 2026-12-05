# Pinned hidden-character resources

This artifact restores the same nine Character rows and seven portraits as OF_SF server commit `3dc48e5997c44bbef63ba3518821185dd3bbca75`, for the installed TapTap resource release `2026-11-25-19-54-41` only. It does not edit the installed game. It contains no launcher executables or Python runtime.

- Build: `2026-10-21-14-05-50`
- Base manifest SHA256: `c5c6219f13c7cbac864e4cb04929979997fbe22e0d137ce5023edc89f52668c5`
- Base config MD5: `63fd83b3b51cecbc1d604f40f76db609`
- New version: `5018-08-04-01-01-06`
- New config MD5: `3c7e2449c6e6f977ba80673eeebe9a75`
- ZIP SHA256: `004d5a067832a3812ed9b0335a50d08158018885ef76f924f9c7374126af5cd7`
- ZIP size: 19,724,480 bytes. Eight portrait bundles total 15,180,498 bytes; new config 4,785,997; original config 3,251,530.

The ZIP has `metadata.json`, twelve `public/` files and three `baseline/` files. `metadata.files` lists every public/baseline entry by its full ZIP path, SHA256 and size. Public files are the new `.version`, manifest `.bytes`/`.hash`, patched config, and eight portrait bundles. Baseline contains the original evening manifest `.bytes`/`.hash` and original config bundle, to allow the loader to restart after YooAsset cleans the original cache. Metadata does not authorize any other build, base manifest or arbitrary private version.

The generator only calls the upstream `hidden_character_assets.apply(node)` on the native Character and UI TextAssets. It does not call `plaza_assets.updated_bundle` or activate date, activity, blessing, icon or calendar changes. Other configuration objects and unrelated Character rows retain their bytes. The bundle is repacked retaining untouched compressed blocks. The new manifest appends 42 portrait asset records and eight bundles (8936 to 8944), replaces config CRC/MD5/length, and assigns the upstream content-derived private version for the evening release.

Affected IDs are `102003,102004,103001,202003,202004,302001,402001,403003,403004`. Seven unfinished roles receive `is_show` plus missing combat/model fields. The two additional IDs `202004,403004` receive their same-weapon base body and `is_show`. UI paths for the seven unfinished roles use eight exact upstream portrait bundles.

The version is required server compatibility state: upstream `local_game_service.py:547-552` passes `PlayerLoginReq.resource_version` to `hidden_characters.supports_roster`. Upstream `PlayerMainData.py:98-103` filters all nine IDs and repairs the team when this check is false. Changing only UI visibility cannot bypass this server filter. This overlay uses the upstream supported private resource range for the evening release; it does not modify character ownership or player data.

## Reproduce offline

Python 3.10+ and the standard library suffice. Supply the original installed game and the independently verified r30 release ZIP. The generator pins five vendored source files before importing them and pins the entire release archive before reading portraits. It does not execute any downloaded launcher or server entrypoint.

```powershell
python private-server/ClientRedirect/HiddenCharacters/generate_overlay.py `
  --game-root 'D:\TapTap\PC Games\176228' `
  --sources private-server/ClientRedirect/HiddenCharacters/upstream `
  --launcher-zip scratch/hidden-character-r30-20261205/r30.zip
python private-server/ClientRedirect/HiddenCharacters/verify_overlay.py
```

Launcher archive source: https://github.com/YCLiuge/OF_SF_Launcher/releases/download/v1.1.12-r30/OF_SF-Launcher-1.1.12-Windows-x64.zip

Archive SHA256: `ff3446be82b9cee027460f2f12bb87630de3bc6c49280c0d6db90301dd02e3cb`, length 111,223,830 bytes. Each portrait is also checked against the fixed server source SHA256. Upstream source root: https://github.com/YCLiuge/OF_SF/tree/3dc48e5997c44bbef63ba3518821185dd3bbca75/OverField-Server/app

Generation validates nine Character overrides, both UI groups for seven characters, all unrelated Character row bytes, eight portrait digests, and 42 unique manifest asset paths. Independent verification checks all ZIP entry hashes/sizes, 8944 bundle records, nine public bundle MD5/CRC/length records, reconstructs UnityFS with an independent LZ4 decoder, checks the serialized length and Unity CRC, and validates the baseline. Results are in `verification.json`. These are offline checks; game login and in-game rendering have not been tested.
