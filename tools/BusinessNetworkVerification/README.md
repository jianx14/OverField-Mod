# Stable business network verification

From repository root:

```powershell
powershell -ExecutionPolicy Bypass -File tools/BusinessNetworkVerification/run.ps1
```

Builds source-linked production NetChater, compatibility ChatClient, DTOs, BCL contracts and protocol in an isolated test executable. It never builds the production mod/Logic projects or opens a socket. All generated outputs stay under this directory's `out` and `Collectible/out`.

Latest result: **19 checks passed**, including attach/reload connection intent, explicit-disconnect intent, provider identity guards, epoch-bound facade requests, token propagation, unload cancellation of pending requests, backend subscriptions, typed Bilibili screen resize, generic command/notification forwarding and collectible ALC release.

The fixture compiles FakeBackend into a separate DLL, shares only the test host/contract assembly with the default ALC, and loads that DLL into a collectible ALC. After detach, dispose and Unload, forced collections must clear both provider and ALC weak references while the old facade remains strongly referenced. A fresh provider must restore connection intent. This proves host facade references and subscriptions do not pin the old provider; it does not claim the full Unity runtime assembly has been loaded in the CLI.

Execution evidence is in `latest-run.log`. The only framework warning is the existing net6.0 support warning; a harmless fake fixture field warning may appear because cancellation state is only set by the executable tests.
