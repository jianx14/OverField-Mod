# OFSF connection recovery regression

Run `dotnet run --project private-server/Recovery.Verify/Recovery.Verify.csproj` from the workspace. All 15 checks passed on 2026-12-05. This net9 executable links production OFSFClient/Endpoint/NodeSelector/ScenePacketDiagnostics/LocalLoginClient directly; it uses only generated fixture credentials and in-memory HTTP/relay streams. No real account or public account POST is accessed.

Coverage:
- Constructor discovery failure is reproduced before explicit login. Next LoginAsync replaces only the faulted discovery; simultaneous logins await one pending retry with the exact same copied pinned candidate group.
- Retry success selects node 2; every login/launch POST and later explicit login stays on node 2. Each requested login sends exactly two POSTs, without automatic replay.
- Account POST IO exceptions never reset selection or replay a request. Canceled discovery remains canceled, with zero account POSTs.
- Relay reads use the exact caller cancellation token, providing structural coverage that no per-direction 150-second timeout is present. One direction sends data while its peer is quiet without canceling the quiet read.
- EOF logs its direction and tears down both streams; explicit cancellation terminates and closes both streams promptly. IOException logs phase/direction/type, without synthetic secret exception text.

This is an offline lifetime/state regression, not a wall-clock 150-second soak or a game-session test. Certificate/region behavior is not replaced in production: retry invokes the same OFSFNodeSelector.SelectAsync as initial discovery. Existing NodeSelector.Verify covers real certificate pin validation, hostname/expiry, mismatched pins and region exclusion/conflicts; all 12 checks passed. Existing OFSF.Verify passed registration, mirror binding, native bounds, fail-closed concurrent bridge, disposal and untrusted TLS checks. Production Release build passed with zero warnings/errors (test projects targeting net6 show the existing SDK end-of-support notice).

Production changes are confined to OFSFClient.cs. Version and packaging are owned by the integrating agent. No TCP keepalive settings or active-session reconnection/replay were added.
