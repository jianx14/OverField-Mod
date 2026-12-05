using System.Diagnostics;
using System.Globalization;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace OverField.PrivateServer;

/// <summary>One-shot selection of a verified node. The returned endpoint stays fixed for the session.</summary>
public static class OFSFNodeSelector
{
    public const int MaxNodes = 8;
    private const int Samples = 3;
    private static readonly TimeSpan NodeBudget = TimeSpan.FromSeconds(3);
    private const string DefaultPin = "7ffe4631eefc89a9252f1173d1b7e6b36ae0994da5c9eb9d18a64ca198a3ec36";
    public static IReadOnlyList<string> DefaultLinks { get; } = Array.AsReadOnly(new[]
    {
        "https://103.45.137.51:41578#ofsf=" + DefaultPin,
        "https://43.226.61.3:58941#ofsf=" + DefaultPin,
        "https://110.42.8.128:47422#ofsf=" + DefaultPin,
        "https://103.91.208.146:30050#ofsf=" + DefaultPin
    });

    public static Task<OFSFEndpoint> SelectAsync(IReadOnlyList<string> links,
        Action<string>? diagnostic, CancellationToken ct)
        => SelectVerifiedAsync(links, diagnostic, ct, ReadRegionGroupAsync, ProbeAsync, NodeBudget);

    internal static async Task<OFSFEndpoint> SelectVerifiedAsync(IReadOnlyList<string> links,
        Action<string>? diagnostic, CancellationToken ct,
        Func<OFSFEndpoint, CancellationToken, Task<string>> regionProbe,
        Func<OFSFEndpoint, CancellationToken, Task<TimeSpan>> tlsProbe, TimeSpan nodeBudget)
    {
        var groups = new ConcurrentDictionary<string, string>();
        var successful = new ConcurrentDictionary<OFSFEndpoint, TimeSpan>();
        var stages = new ConcurrentDictionary<OFSFEndpoint, string>();
        var selected = await SelectAsync(links, diagnostic, ct, async (endpoint, token) =>
        {
            string origin = endpoint.Origin.GetLeftPart(UriPartial.Authority);
            if (!groups.ContainsKey(origin))
            {
                stages[endpoint] = "regionProbe";
                groups[origin] = await regionProbe(endpoint, token).ConfigureAwait(false);
            }
            stages[endpoint] = "tlsProbe";
            return await tlsProbe(endpoint, token).ConfigureAwait(false);
        }, nodeBudget, (endpoint, latency) => successful[endpoint] = latency,
            endpoint => stages.TryGetValue(endpoint, out var stage) ? stage : "probe").ConfigureAwait(false);
        var published = successful.Keys.Where(e => groups[e.Origin.GetLeftPart(UriPartial.Authority)].Length != 0).ToArray();
        if (published.Length != 0)
        {
            if (published.Select(e => groups[e.Origin.GetLeftPart(UriPartial.Authority)]).Distinct(StringComparer.Ordinal).Count() != 1)
                throw new IOException("OF-SF nodes advertise different account realms or public endpoint groups.");
            foreach (var unavailable in successful.Keys.Except(published))
                SafeDiagnostic(diagnostic, unavailable.Origin.GetLeftPart(UriPartial.Authority) + " unavailable: missing published mirror metadata");
            selected = published.OrderBy(e => successful[e]).ThenBy(e =>
                Enumerable.Range(0, links.Count).First(i => OFSFEndpoint.Parse(links[i]).ToString() == e.ToString())).First();
        }
        else SafeDiagnostic(diagnostic, "No published mirror metadata; using explicitly configured mirror group.");
        ct.ThrowIfCancellationRequested();
        SafeDiagnostic(diagnostic, "Selected " + selected.Origin.GetLeftPart(UriPartial.Authority));
        return selected;
    }

    // The seam supplies one verified handshake latency. It must honor cancellation and never send credentials.
    internal static async Task<OFSFEndpoint> SelectAsync(IReadOnlyList<string> links,
        Action<string>? diagnostic, CancellationToken ct,
        Func<OFSFEndpoint, CancellationToken, Task<TimeSpan>> probe, TimeSpan nodeBudget,
        Action<OFSFEndpoint, TimeSpan>? verifiedNode = null, Func<OFSFEndpoint, string>? probeStage = null)
    {
        ct.ThrowIfCancellationRequested();
        if (links == null) throw new ArgumentNullException(nameof(links));
        if (probe == null) throw new ArgumentNullException(nameof(probe));
        if (links.Count < 1 || links.Count > MaxNodes)
            throw new ArgumentException("OF-SF selection requires between one and eight nodes.", nameof(links));
        if (nodeBudget <= TimeSpan.Zero || nodeBudget > NodeBudget)
            throw new ArgumentOutOfRangeException(nameof(nodeBudget));
        // Validate the entire realm before opening any connection. Never log raw links or parse errors.
        var endpoints = new OFSFEndpoint[links.Count];
        for (int i = 0; i < endpoints.Length; i++) endpoints[i] = OFSFEndpoint.Parse(links[i]);
        string? pin = endpoints[0].Pin;
        if (string.IsNullOrEmpty(pin) || endpoints.Any(e => string.IsNullOrEmpty(e.Pin) ||
            !string.Equals(pin, e.Pin, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("OF-SF node selection requires the same nonempty certificate pin on every node.", nameof(links));

        var tasks = endpoints.Select(MeasureAsync).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // Stable input order breaks ties. Wait for every candidate before deciding.
        int best = -1;
        for (int i = 0; i < results.Length; i++)
            if (results[i].HasValue && (best < 0 || results[i]!.Value < results[best]!.Value)) best = i;
        if (best < 0) throw new IOException("No OF-SF node completed verified TLS probes.");
        return endpoints[best];

        async Task<TimeSpan?> MeasureAsync(OFSFEndpoint endpoint)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(nodeBudget);
            try
            {
                var samples = new TimeSpan[Samples];
                for (int i = 0; i < samples.Length; i++)
                {
                    var pending = probe(endpoint, deadline.Token);
                    // Observe faults even if a test/custom probe ignores the deadline.
                    _ = pending.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    samples[i] = await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
                    if (samples[i] < TimeSpan.Zero) throw new IOException("Invalid probe latency.");
                }
                Array.Sort(samples);
                verifiedNode?.Invoke(endpoint, samples[1]);
                SafeLog(endpoint.Origin.GetLeftPart(UriPartial.Authority) + " " +
                    samples[1].TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture) + " ms");
                return samples[1];
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                SafeLog(endpoint.Origin.GetLeftPart(UriPartial.Authority) + " unavailable: timeout");
                LogFailure(ex);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException ||
                ex is AuthenticationException || ex is TimeoutException || ex is HttpRequestException || ex is JsonException)
            {
                ct.ThrowIfCancellationRequested();
                string reason = ex is AuthenticationException ? "certificate or TLS validation" :
                    ex is HttpRequestException { InnerException: AuthenticationException } ? "certificate or TLS validation" :
                    ex is JsonException ? "invalid region JSON" : ex is SocketException ? "connection" :
                    ex is RegionException region ? region.Message : "connection or protocol";
                SafeLog(endpoint.Origin.GetLeftPart(UriPartial.Authority) + " unavailable: " + reason);
                LogFailure(ex);
                return null;
            }
            void LogFailure(Exception error)
            {
                // Structured metadata only: never include exception messages, Data, paths or raw links.
                var causes = new List<string>();
                for (Exception? cause = error; cause != null && causes.Count < 8; cause = cause.InnerException)
                    causes.Add("error=" + cause.GetType().Name +
                        " hresult=" + cause.HResult.ToString("X8", CultureInfo.InvariantCulture) +
                        (cause is SocketException socket ? " socket=" + socket.SocketErrorCode : ""));
                string stage = probeStage?.Invoke(endpoint) ?? "probe";
                SafeLog("[NodeProbe] " + endpoint.Origin.GetLeftPart(UriPartial.Authority) +
                    " stage=" + stage + " " + string.Join(" | ", causes));
            }
        }
        void SafeLog(string message) { try { diagnostic?.Invoke(message); } catch { } }
    }

    private static void SafeDiagnostic(Action<string>? diagnostic, string message)
    { try { diagnostic?.Invoke(message); } catch { } }

    private sealed class RegionException : IOException
    { public RegionException(string safeReason) : base(safeReason) { } }

    internal static string ParseRegionGroup(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("realm", out var realm) ||
            realm.ValueKind != JsonValueKind.String || realm.GetString() != "overfield-local-v1")
            throw new RegionException("invalid account realm");
        string id = "";
        if (root.TryGetProperty("realm_id", out var realmId))
        {
            if (realmId.ValueKind != JsonValueKind.String) throw new RegionException("invalid realm identity");
            id = realmId.GetString()!;
            if (id.Length != 0 && !Regex.IsMatch(id, "\\A[a-f0-9]{32}\\z")) throw new RegionException("invalid realm identity");
        }
        bool endpoints = root.TryGetProperty("public_endpoints", out var values);
        if (!endpoints && !root.TryGetProperty("public_ports", out values))
            return id.Length == 0 ? "" : id + "|unpublished";
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() < 1 || values.GetArrayLength() > MaxNodes ||
            (endpoints && id.Length != 32)) throw new RegionException("invalid public group");
        var members = new List<string>();
        foreach (var value in values.EnumerateArray())
        {
            if (endpoints)
            {
                if (value.ValueKind != JsonValueKind.String || !OFSFEndpoint.TryParse(value.GetString(), out var endpoint) || endpoint!.Pin != null)
                    throw new RegionException("invalid public endpoint");
                members.Add(endpoint.Origin.GetLeftPart(UriPartial.Authority));
            }
            else
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int port) || port < 1 || port > 65535) throw new RegionException("invalid public port");
                members.Add(port.ToString(CultureInfo.InvariantCulture));
            }
        }
        return id + "|" + (endpoints ? "endpoints|" : "ports|") + string.Join("|", members.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal));
    }

    private static async Task<string> ReadRegionGroupAsync(OFSFEndpoint endpoint, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            MaxResponseHeadersLength = 8, MaxConnectionsPerServer = 1,
            ConnectCallback = async (_, token) =>
            {
                var tcp = new TcpClient();
                SslStream? tls = null;
                try
                {
                    await tcp.ConnectAsync(endpoint.Origin.DnsSafeHost, endpoint.Origin.Port, token).ConfigureAwait(false);
                    tls = new SslStream(tcp.GetStream(), false, (_, certificate, _, errors) => endpoint.ValidateCertificate(certificate, errors));
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = endpoint.Origin.DnsSafeHost, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                    }, token).ConfigureAwait(false);
                    await tls.WriteAsync(Encoding.ASCII.GetBytes("OF-SF/1 ACCOUNT\n"), token).ConfigureAwait(false);
                    return tls;
                }
                catch { tls?.Dispose(); tcp.Dispose(); throw; }
            }
        };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new UriBuilder("http", endpoint.Origin.DnsSafeHost, endpoint.Origin.Port) { Path = "/local/v1/region" }.Uri);
        request.Version = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        request.Headers.Host = endpoint.Origin.Authority;
        request.Headers.ConnectionClose = true;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new RegionException("region HTTP status");
        if (response.Content.Headers.ContentLength > 65536) throw new RegionException("region size limit");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var body = new MemoryStream();
        byte[] buffer = new byte[4096];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            if (body.Length + n > 65536) throw new RegionException("region size limit");
            body.Write(buffer, 0, n);
        }
        using var doc = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
        return ParseRegionGroup(doc.RootElement);
    }

    internal static async Task<TimeSpan> ProbeAsync(OFSFEndpoint endpoint, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(endpoint.Origin.DnsSafeHost, endpoint.Origin.Port, ct).ConfigureAwait(false);
        using var tls = new SslStream(tcp.GetStream(), false,
            (_, certificate, _, errors) => endpoint.ValidateCertificate(certificate, errors));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = endpoint.Origin.DnsSafeHost,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, ct).ConfigureAwait(false);
        // Region verification occurs separately once per node. These samples measure
        // fresh verified TLS + ACCOUNT preface only; no credentials are sent.
        await tls.WriteAsync(Encoding.ASCII.GetBytes("OF-SF/1 ACCOUNT\n"), ct).ConfigureAwait(false);
        await tls.FlushAsync(ct).ConfigureAwait(false);
        return watch.Elapsed;
    }
}
