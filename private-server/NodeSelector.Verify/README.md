# OFSF node selection verification

Run from the workspace root:

```powershell
dotnet run --project private-server/NodeSelector.Verify/NodeSelector.Verify.csproj -c Release
```

The dependency-free console project links the production selector and endpoint source. Its default 12 checks use deterministic probe seams and real self-signed X509 certificates in the production validation callback; they make no network requests and never access account files. Windows .NET 6 Schannel cannot serve an ephemeral test certificate in the current environment without a persisted private-key container, so local TLS server tests are not claimed.

To also probe the four public nodes with no credentials:

```powershell
dotnet run --project private-server/NodeSelector.Verify/NodeSelector.Verify.csproj -c Release -- --probe-defaults
```

Production API:

```csharp
Task<OFSFEndpoint> OFSFNodeSelector.SelectAsync(
    IReadOnlyList<string> links, Action<string>? diagnostic, CancellationToken ct);
IReadOnlyList<string> OFSFNodeSelector.DefaultLinks;
```

Selection validates all links before probing: 1–8 endpoints with the same nonempty DER certificate SHA-256 pin. Every node runs in parallel within a three-second total node deadline. Each node first establishes verified TLS, sends `OF-SF/1 ACCOUNT\n`, and reads public `GET /local/v1/region` (HTTP 200, JSON body at most 64 KiB). The required realm is `overfield-local-v1`.

Published realm identities and normalized advertised endpoint/port sets must match. If any available nodes publish metadata, candidates lacking metadata are excluded and conflicting groups fail closed. If all available nodes lack metadata, the caller's explicitly configured same-pin group is accepted, with an explicit diagnostic. This fallback does not claim to prove a shared account database.

After region verification, three fresh verified TLS connections measure handshake plus ACCOUNT preface latency. Any failed sample excludes the node. The lowest median wins after all nodes finish; input order breaks ties. Cancellation propagates. All-failure errors and diagnostics are sanitized: only safe origins, latency, fixed failure categories and fixed mirror policy notices are emitted. No credentials or tickets are sent.

The result is a one-shot endpoint. The caller should retain it throughout the session; no background selection or automatic failover exists.

Internal `SelectAsync` and `SelectVerifiedAsync` overloads expose cancellable TLS/region delegates and a node budget capped at three seconds. Production always uses verified TLS and the bounded region reader.

Observed public probe on this machine: all four nodes passed certificate/realm checks and lacked published metadata. Three-sample medians were 93.1 ms (103.45.137.51:41578), 127.8 ms (43.226.61.3:58941), 133.3 ms (110.42.8.128:47422), and 132.3 ms (103.91.208.146:30050). Selection chose 103.45.137.51:41578 in 0.79 s overall. These are point-in-time measurements, not fixed routing preferences.
