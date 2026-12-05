# Native resource confirmation verification

```powershell
dotnet run --project private-server/ResourceConfirm.Verify/ResourceConfirm.Verify.csproj
```

Verified 2026-12-05: exit code 0, **ALL 22 CHECKS PASSED**.

The net9 console project compiles production `OFSFResourceConfirm.cs` with Harmony, MelonLogger and native entry guard stubs. It covers inactive and not-ready state, zero and negative download count, an existing response, successful native `true` callback, one successful confirmation only, repeat installation, callback exception with native UI fallback and actual exception logging, retry after a callback failure, missing contracts, invalid count/response contract and ambiguous or changed dialog overloads. Startup must not evaluate the lazy HotUpdateSystem.Instance getter. The test also reads the real generated Assembly-CSharp wrapper metadata with Mono.Cecil to confirm the exact dialog and callback signatures without loading Unity.

Production behavior follows pinned r30 launcher source `runtime-tools/OF_SF_Launcher-r30-c6aadb39/source/YCLiuge-OF_SF_Launcher-c6aadb3/client_tools/channel_login/ChannelLoginMod.cs`, specifically installation at line 214 and PatchRealmResourceConfirm/HotUpdateBoxPrefix at lines 253–309. It accepts only the first plan with positive count and response None. The native callback performs acceptance; the game retains native HTTP download, cache, progress and completion. No cache, manifest or version files are written by the hook.

This verification proves reflection contracts and prefix decisions. It does not execute the IL2CPP detour or a real game download; those require an installed game smoke test.
