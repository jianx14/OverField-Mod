# Hidden character resource loopback verification

Command run successfully on 2026-12-05 with .NET SDK 9.0.308:

```powershell
dotnet run --project private-server/HiddenCharacters.Verify/HiddenCharacters.Verify.csproj -- 'D:\TapTap\PC Games\176228'
```

Result: exit code 0, **ALL 52 CHECKS PASSED**.

This independent net9 console project compiles the current production OFSFDispatch and OFSFHiddenCharacters sources directly and embeds the production overlay with logical resource name `OFSF.HiddenCharacters.zip`. It supplies no replacement resource identity and calls the public production dispatch constructor for both mounts.

Verified against the real installed game, accessed read-only:

- RestoredCharacterResources is true; BundleCount is 8944; MissingBundleCount is 0.
- Both dispatch `region_info` and `client_hot_update` return `currentVersion=2026-10-21-14-05-50_5018-08-04-01-01-06`.
- All twelve public files are fetched over HTTP and match the embedded bytes exactly, including new version/manifest/hash, patched configuration and eight portrait bundles.
- All three baseline files are fetched exactly; served new manifest MD5 matches the served hash file.
- An unchanged original bundle is fetched and compared against its installed bytes and MD5.
- Configuration, one portrait and the original bundle pass HEAD content length/empty body checks and bytes=7-22 Range status/body/Content-Range checks.

Verified second startup using a temporary workspace-only game fixture:

- The selected version file contains the private version. The original patch manifest and old configuration bundle are deliberately absent from disk.
- Only original build streaming manifests and one representative original bundle are copied. The remaining original bundles are sparse, size-only placeholders to exercise the production mount availability gate without copying the full game. They are never fetched or asserted to contain valid resource bytes.
- The public production constructor mounts successfully with the restored private version, 8944 bundles and no missing bundles.
- The original manifest/hash/config are retrieved precisely from embedded baseline. New version/manifest/hash and one portrait are retrieved exactly. Configuration/portrait/original bundle HEAD and Range checks pass.
- No baseline files are written into the fixture. The fixture is deleted after verification.

The loader accepts its exact private version for the matching build and rejects an adjacent private version or a different channel. Installed active version bytes, original config SHA256 and representative original bundle bytes remain unchanged after both tests.

This verifies local resource serving and restart recovery. It does not run a game login or verify rendering in the game.
