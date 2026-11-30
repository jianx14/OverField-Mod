# DrawGuess runtime integration verification

Run from the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File tools/DrawGuessIntegrationVerification/run.ps1
```

The runner independently compiles current server source in ServerFixture, starts that relay on an ephemeral loopback port, connects production BusinessNetworkRuntime/NetChater/MainLogic/Core implementations, and terminates only the relay it starts. It uses stub Unity panel/scene rendering and does not contact the native game, production relay, or game directory. An optional `-Server` argument selects an already built server DLL; it must support screen resize.

The host side source-includes only DTOs, typed compatibility APIs, BCL backend contracts and the stable facade. The script generates a private Logic.Network.Transport namespace copy of production client sources under out/transport so real sockets run through the production Logic backend. This avoids host/transport type collisions without changing production sources. All test builds write only to local out directories; production mod/Logic projects are never built.

The latest completed run reported **69 checks passed**:

| Coverage | Checks |
| --- | ---: |
| BOARD relay authentication, channel visibility, membership and size limit | 4 |
| Ordinary board ownership, per-session movement, independent canvases, late chunk replay, room binding, game topic/drawing authority, secrecy, scoring and old room-instance replay | 25 |
| Channel switching, missing channel, undiscovered join refusal and incomplete/out-of-order board replay | 7 |
| Nickname collision retry at the real transport level | 6 |
| Endpoint parsing, cancellation of a module's connect wait, shared host socket, chat coexistence, unload/reload and replacement-session reconnect | 19 |
| Logic runtime detach/dispose/reattach, restored/offline intent, stale facade rejection, real TCP screen resize, generic JSON and unknown protocol error propagation | 8 |

The game cases verify a separate 30-second choosing deadline, no drawing during choosing, authenticated current-drawer word submission, a fresh full drawing timer after submission, drawer-private word access, public reveal, and authority transfer to a nonhost drawer. They do not wait 30 seconds for a real timeout; deterministic timeout rules are covered by the separate core verification suite.

The scene stub stores independent operation lists, positions and captions per authenticated owner, and exposes the same board selection callback commands as production. PNG export here verifies the selected painting passed to the save API. Actual PNG decoding/pixel assertions remain in the optional native checks and were not executed in this isolated run.

Host reconnect tests deliberately change the relay nickname while retaining the game character name. They wait for the new authenticated owner and room instance to be discovered, then click that exact board. This avoids interpreting a still-visible old board with the same room name as the new host. Ordinary unambiguous `dg join` and stale board-instance rejection have separate coverage.

## Optional native checks

The `--live` path requires an updated native module with BOARD and choosing/word support, plus explicit `DRAWGUESS_ALLOW_UPDATED_LIVE=1`. It can call the native game HTTP interface and create PNGs. It was **not run** during this work and must not be used against an older module.

Native checks now create an owner board before hosting, switch from the resulting free mode back to guess mode, submit topics before drawing, and verify ordinary owner paintings rather than legacy cooperative free rooms. Optional native shared-connection checks also create/bind a fresh owner board after reload/reconnect.

The project includes production board runtime partials while excluding Unity-dependent board rendering, which is replaced by the scene stub.
