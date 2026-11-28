# Headless OFSF account-overlay verification

Run locally:

```powershell
dotnet run --project private-server/OFSFUI.Verify/OFSFUI.Verify.csproj -c Release
```

This standalone executable links the actual production `OFSFRegistrationUI.cs`, plus the production transport source to use its exact safe-exception contract. No transport client is instantiated. Fake delegates return controlled tasks and never use network or account files.

Unity stubs script the actual `OnGUI()` controls by visible label, ignore interaction with disabled controls, capture displayed labels/fields, and count texture creation, decode, draw and destruction. Every stubbed Unity operation enforces the creating thread. The test runner remains synchronous on that thread while worker delegates run via the production `Task.Run` path. Controlled task completions prove that account completion is published only by main-thread `Tick()`.

Ten scenarios cover default existing-account login; cancellation without requests; local registration validation; image captcha and exact submission arguments; single pending request and disabled controls; successful login and credential clearing; confirmed remote registration with local save failure; generic error redaction and typed safe errors; mode/username captcha invalidation; login captcha retry; malformed/oversized image rejection; and main-thread/deferred disposal cleanup.

Private-field reflection is limited to checking otherwise invisible secret cleanup, observing task completion before `Tick()`, and waiting for safe status transitions. User actions go through the actual public `OnGUI()` method. No private action methods are invoked.

These tests verify managed state and Unity-thread discipline, not rendering, game input routing, font availability, native image decoding, or the root owner's missing-file/reopen behavior. The production project build separately checks real Unity/IL2CPP assembly references.
