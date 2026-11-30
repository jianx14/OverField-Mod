# AutoLogin verification

Run from the repository root:

```powershell
dotnet run --project private-server/AutoLogin.Verify -c Release
```

The .NET 9 console project links the production AutoLogin source and uses the existing Mono.Cecil reference. It makes no HTTP requests and uses no real account credentials. An optional positional argument selects another Assembly-CSharp DLL for metadata inspection; `--sdk-contracts` prints relevant SDK metadata without loading native dependencies.

On 2026-11-29 the suite passed **58 checks, 0 failures**, without compiler warnings. The output is retained locally in verification-output.txt. The production redirect also built successfully with zero warnings/errors using isolated output/intermediate directories beneath this verification project; the integrating agent will rebuild the final combined artifact.

Production AutoLogin SHA256 at verification: `A92363E56D357E53608F791CF7F0391C753F2F0412A7E379BEC7BCB4168F2BEE`.

The 21 real metadata checks validate the available TapTap DLL: MainSDK identity/init properties and logout callback, SDKHandler singleton/current SDK/login, UILoginSystem callback/lifecycle/gateway methods, and the TapTap init iterator and native hook contracts. Local metadata contains Bili helper objects but does not provide usable Bili/Steam game contracts. Bili/Steam behavior is therefore verified with synthetic reflection fixtures, not actual channel game binaries.

Behavior verification exercises TapTap, generic QuickSDK with an explicitly supplied Bili channel, Steam, and both Bili helper names. It covers init behavior, login suppression (including a parameterized helper login), role/user-center suppression, logout clearing all identity plus LastLoginSDKUID, and helper logout resolving the active MainSDK rather than treating the helper as an SDK instance. Non-TapTap cases exclude the TapTap SDK from the injected resolver entirely.

Additional checks cover unknown SDK/channel rejection, Steam/TapTap mismatch rejection, malformed discovered hook rejection before patching, pending-result invalidation on logout, callback/main-thread affinity, background authentication, duplicate request suppression, region gating, explicit retry, close races, authentication failure, and type-only exception logging. All original asynchronous behavior assertions remain present.

The production reflection code prevalidates common contracts and all discovered hooks, rolls back patches if installation fails, and accepts only canonical optional channel names (`taptap`, `bilibili`, `steam`). The root should supply the channel determined from the exact game version marker; helper type presence is not channel identity. Existing endpoint/account-file and authentication delegate APIs remain source compatible through the optional final channel argument. DetectedChannel is populated after active SDK validation on the main thread. Steam asset configuration should use the root's already verified channel identity because it may run before the SDK instance exists.

These fixtures simulate Harmony dispatch and do not replace actual IL2CPP/Harmony/UI/gateway integration validation. Native init remains allowed when no verified init iterator is discovered, matching the r9 launcher policy; a verified init coroutine is bypassed and IsInit is set. Successful local authentication also sets IsInit before notifying the UI. No upstream diagnostic dumps, environment tickets, secrets, or account tests are copied.
