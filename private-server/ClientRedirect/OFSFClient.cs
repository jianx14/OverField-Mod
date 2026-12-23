using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OverField.PrivateServer;

/// <summary>A bounded, realm-issued registration image. Refresh after expiry or a failed attempt.</summary>
public sealed record OFSFRegistrationChallenge(string CaptchaId, byte[] ImagePng, string Prompt, int ExpiresInSeconds);

/// <summary>Safe for display; never contains credentials, remote bodies, or underlying exception messages.</summary>
public sealed class OFSFRegistrationException : InvalidOperationException
{
    public string SafeMessage => Message;
    public bool RegistrationConfirmed { get; }
    public bool CaptchaRequired { get; }
    internal OFSFRegistrationException(string message, bool confirmed = false, bool captchaRequired = false) : base(message)
    { RegistrationConfirmed = confirmed; CaptchaRequired = captchaRequired; }
}

/// <summary>Direct OF-SF TLS account transport and native game TCP bridge. No launcher is required.</summary>
public sealed class OFSFClient : IDisposable
{
    private const string Realm = "overfield-local-v1";
    private const int BodyLimit = 4096;
    private OFSFEndpoint server;
    private Uri endpoint => server.Origin;
    private Task<OFSFEndpoint> selection;
    private readonly string[]? candidateLinks;
    private readonly Func<IReadOnlyList<string>, Action<string>?, CancellationToken, Task<OFSFEndpoint>> selectNodes;
    private readonly Uri[] mirrorOrigins;
    private readonly string accountFile;
    private readonly Action<string>? diagnostic;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim loginGate = new(1, 1);
    private readonly ConcurrentDictionary<TcpClient, byte> sockets = new();
    private readonly object sync = new();
    private TcpListener? listener;
    private bool disposed;
    private int connections;
    private string? clientTicket;
    private string? unusedGrant;
    private long unusedGrantDeadline;
    private readonly SemaphoreSlim bridgeLoginGate = new(1, 1);

    // Narrow internal seam: production always creates the verified-TLS ACCOUNT handler below.
    private readonly Func<HttpMessageHandler>? testHandler;
    private readonly SemaphoreSlim registrationGate = new(1, 1);

    /// <param name="endpoint">HTTPS origin including the public TLS port; paths are not accepted.</param>
    /// <param name="accountFile">Account JSON; registration creates it only when absent.</param>
    public OFSFClient(string endpoint, string accountFile, Action<string>? diagnostic = null, IReadOnlyList<string>? candidates = null)
        : this(endpoint, accountFile, diagnostic, null, candidates) { }

    internal OFSFClient(string endpoint, string accountFile, Action<string>? diagnostic, Func<HttpMessageHandler>? testHandler, IReadOnlyList<string>? candidates = null,
        Func<IReadOnlyList<string>, Action<string>?, CancellationToken, Task<OFSFEndpoint>>? testSelector = null)
    {
        server = OFSFEndpoint.Parse(endpoint);
        candidateLinks = candidates?.ToArray();
        mirrorOrigins = candidateLinks?.Select(link => OFSFEndpoint.Parse(link).Origin).ToArray() ?? Array.Empty<Uri>();
        selectNodes = testSelector ?? ((links, log, ct) => OFSFNodeSelector.SelectAsync(links, log, ct));
        selection = candidateLinks == null ? Task.FromResult(server)
            : Task.Run(() => selectNodes(candidateLinks, diagnostic, lifetime.Token));
        this.accountFile = Path.GetFullPath(accountFile);
        this.diagnostic = diagnostic;
        this.testHandler = testHandler;
    }

    /// <summary>Requests a public registration captcha without creating an account.</summary>
    public Task<OFSFRegistrationChallenge> GetRegistrationChallengeAsync(string username)
        => GetAccountChallengeAsync(username, true);

    public async Task<OFSFRegistrationChallenge> GetAccountChallengeAsync(string username, bool registering)
    {
        ThrowIfDisposed();
        try
        {
            EnsureMissingAccount();
            ValidateUsername(username);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var doc = await PostAsync("/local/v1/accounts/challenge", new { username, purpose = registering ? "register" : "login" }, timeout.Token, registering).ConfigureAwait(false);
            var root = doc.RootElement;
            string id = Required(root, "challenge_id"), image = Required(root, "image_png");
            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,256}\z") || image.Length > 120000 ||
                !root.TryGetProperty("expires_in", out var expiry) || !expiry.TryGetInt32(out int seconds) || seconds < 1 || seconds > 120)
                throw InvalidResponse();
            byte[] png = Convert.FromBase64String(image);
            // Bound both encoded size and decoded dimensions before the UI invokes an image decoder.
            if (png.Length < 33 || png.Length > 90000 ||
                !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)) != 13 ||
                !png.AsSpan(12, 4).SequenceEqual(Encoding.ASCII.GetBytes("IHDR"))) throw InvalidResponse();
            uint width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
            uint height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
            if (width < 1 || width > 1024 || height < 1 || height > 256) throw InvalidResponse();
            return new(id, png, "Enter the five digits shown in the image.", seconds);
        }
        catch (OFSFRegistrationException ex)
        {
            // Keep the UI message safe, but leave a stage/type breadcrumb in the
            // client log so a failed challenge can be distinguished from TLS,
            // HTTP refusal, malformed JSON, or invalid PNG data.
            SafeDiagnostic("[Account] stage=challenge-response error=" + ex.GetType().Name +
                " hresult=" + ex.HResult.ToString("X8"));
            throw;
        }
        catch (Exception ex) when (RegistrationFailure(ex))
        {
            SafeDiagnostic("[Account] stage=challenge-request error=" + ex.GetType().Name +
                " hresult=" + ex.HResult.ToString("X8") +
                (ex is SocketException socket ? " socket=" + socket.SocketErrorCode : ""));
            throw RegistrationError("OF-SF registration challenge could not be obtained. Check the secure connection and try again.");
        }
    }

    /// <summary>Registers the supplied credentials, then atomically creates endpoint-bound account JSON.
    /// On any failure the caller must retain the entered credentials, especially when RegistrationConfirmed is true.</summary>
    public async Task RegisterAndSaveAsync(string username, string password, string captchaId, string captchaAnswer)
    {
        ThrowIfDisposed();
        await registrationGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
        bool confirmed = false;
        string? temporary = null;
        try
        {
            EnsureMissingAccount();
            ValidateUsername(username);
            if (password == null || password.EnumerateRunes().Count() < 8 || password.EnumerateRunes().Count() > 128 ||
                !Regex.IsMatch(captchaId ?? "", @"\A[A-Za-z0-9_-]{1,256}\z") ||
                !Regex.IsMatch(captchaAnswer ?? "", @"\A[2-9]{5}\z"))
                throw RegistrationError("OF-SF registration requires an 8–128 character password and the five captcha digits.");
            // Fail predictable local storage problems before making a non-idempotent registration request.
            string directory = Path.GetDirectoryName(accountFile)!;
            Directory.CreateDirectory(directory);
            temporary = Path.Combine(directory, ".ofsf-account-" + Guid.NewGuid().ToString("N") + ".tmp");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                EnsureMissingAccount();
                using var receipt = await PostAsync("/local/v1/accounts/register", new { username, password, nickname = "", challenge_id = captchaId, answer = captchaAnswer }, timeout.Token).ConfigureAwait(false);
                _ = Identity(receipt.RootElement);
                _ = Ticket(receipt.RootElement);
                confirmed = true;
                // Never persist server tickets or the captcha; normal login reserves a fresh game ticket.
                byte[] account = JsonSerializer.SerializeToUtf8Bytes(new { endpoint = server.Pin == null ? endpoint.AbsoluteUri : server.ToString(), username, password });
                await file.WriteAsync(account, timeout.Token).ConfigureAwait(false);
                await file.FlushAsync(timeout.Token).ConfigureAwait(false);
                file.Flush(true);
            }
            // Same-directory rename is atomic and never replaces an existing file (including a racing creator).
            File.Move(temporary, accountFile, false);
            temporary = null;
        }
        catch (OFSFRegistrationException) when (!confirmed) { throw; }
        catch (Exception ex) when (RegistrationFailure(ex))
        {
            throw RegistrationError(confirmed
                ? "OF-SF account registered, but credentials could not be saved. Keep your username and password; do not register again."
                : "OF-SF registration was not confirmed. Keep your username and password; check account status before trying again.", confirmed);
        }
        finally
        {
            if (temporary != null) { try { File.Delete(temporary); } catch { } }
            registrationGate.Release();
        }
    }

    /// <summary>Authenticates an existing account and reserves a game ticket before creating missing account JSON.</summary>
    public async Task<LocalLoginResult> LoginAndSaveAsync(string username, string password, string captchaId = "", string captchaAnswer = "")
    {
        ThrowIfDisposed();
        await registrationGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
        string? temporary = null;
        bool authenticated = false;
        try
        {
            EnsureMissingAccount();
            ValidateUsername(username);
            if (password == null || password.EnumerateRunes().Count() < 8 || password.EnumerateRunes().Count() > 128)
                throw RegistrationError("OF-SF login requires an 8–128 character password.");
            var payload = new Dictionary<string, string> { ["username"] = username, ["password"] = password };
            if (captchaId != "" || captchaAnswer != "")
            {
                if (!Regex.IsMatch(captchaId ?? "", @"\A[A-Za-z0-9_-]{1,256}\z") || !Regex.IsMatch(captchaAnswer ?? "", @"\A[2-9]{5}\z"))
                    throw RegistrationError("OF-SF login requires the five captcha digits.");
                payload["challenge_id"] = captchaId!; payload["answer"] = captchaAnswer!;
            }
            string directory = Path.GetDirectoryName(accountFile)!;
            Directory.CreateDirectory(directory);
            temporary = Path.Combine(directory, ".ofsf-account-" + Guid.NewGuid().ToString("N") + ".tmp");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            LocalLoginResult result;
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                EnsureMissingAccount();
                using var login = await PostAsync("/local/v1/accounts/login", payload, timeout.Token).ConfigureAwait(false);
                string slot = Identity(login.RootElement), ticket = Ticket(login.RootElement);
                using var launch = await PostAsync("/local/v1/accounts/launch", new { slot, ticket }, timeout.Token).ConfigureAwait(false);
                if (Identity(launch.RootElement) != slot) throw InvalidResponse();
                result = new LocalLoginResult(slot, username, Ticket(launch.RootElement));
                authenticated = true;
                await file.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { endpoint = server.Pin == null ? endpoint.AbsoluteUri : server.ToString(), username, password }), timeout.Token).ConfigureAwait(false);
                await file.FlushAsync(timeout.Token).ConfigureAwait(false);
                file.Flush(true);
            }
            File.Move(temporary, accountFile, false);
            temporary = null;
            lock (sync) { ThrowIfDisposed(); clientTicket = result.GatewayToken; unusedGrant = result.GatewayToken; unusedGrantDeadline = Environment.TickCount64 + 45000; }
            return result;
        }
        catch (OFSFRegistrationException) { throw; }
        catch (Exception ex) when (RegistrationFailure(ex))
        {
            throw RegistrationError(authenticated
                ? "OF-SF login succeeded, but credentials could not be saved. Keep your username and password and retry login after fixing local storage."
                : "OF-SF login could not be confirmed. Check your credentials and secure connection.");
        }
        finally
        {
            if (temporary != null) { try { File.Delete(temporary); } catch { } }
            registrationGate.Release();
        }
    }

    private void EnsureMissingAccount()
    {
        if (File.Exists(accountFile) || Directory.Exists(accountFile))
            throw RegistrationError("OF-SF account configuration already exists. Registration will not replace it.");
    }
    private void ValidateUsername(string username)
    {
        if (username == null || username.Length < 3 || username.Length > 40 ||
            !Regex.IsMatch(username.Normalize(NormalizationForm.FormKC), @"\A[A-Za-z0-9_.\-\u3400-\u4dbf\u4e00-\u9fff]{3,40}\z"))
            throw RegistrationError("OF-SF username must contain 3–40 letters, digits, Han characters, dots, underscores or hyphens.");
    }
    private static bool RegistrationFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or
        HttpRequestException or AuthenticationException or OperationCanceledException or InvalidOperationException or
        FormatException or ArgumentException or System.Security.SecurityException;
    private OFSFRegistrationException RegistrationError(string message, bool confirmed = false)
    {
        try { diagnostic?.Invoke(message); } catch { }
        return new(message, confirmed);
    }

    /// <summary>Always authenticates the password again and reserves a fresh native game ticket.</summary>
    public Task<LocalLoginResult> LoginAsync()
    {
        Task<OFSFEndpoint> attempt;
        lock (sync)
        {
            ThrowIfDisposed();
            // Only a new explicit login may replace a failed discovery. Never retry a POST,
            // a canceled discovery, or a successfully selected realm. Pending callers share
            // one probe task even while their account operations wait on loginGate.
            if (candidateLinks != null && selection.IsFaulted)
                selection = Task.Run(() => selectNodes(candidateLinks, diagnostic, lifetime.Token));
            attempt = selection;
        }
        return LoginPublishedAsync(attempt);
    }

    private async Task<LocalLoginResult> LoginPublishedAsync(Task<OFSFEndpoint> attempt)
    {
        // Explicit logins reserve a new ticket too; do not invalidate a bridge's in-flight grant.
        await bridgeLoginGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
        try { return await LoginFreshAsync(true, attempt).ConfigureAwait(false); }
        finally { bridgeLoginGate.Release(); }
    }

    private async Task<LocalLoginResult> LoginFreshAsync(bool publish, Task<OFSFEndpoint>? explicitSelection = null)
    {
        ThrowIfDisposed();
        await loginGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
        string stage = "node-selection";
        try
        {
            if (publish) lock (sync) { clientTicket = null; unusedGrant = null; }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var ct = timeout.Token;
            if (explicitSelection == null) await SelectServerAsync(ct).ConfigureAwait(false);
            else server = await explicitSelection.WaitAsync(ct).ConfigureAwait(false);
            stage = "account-file-read";
            using var file = new FileStream(accountFile, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            if (file.CanSeek && file.Length > 16384) throw new InvalidOperationException("OF-SF account file is too large.");
            using var memory = new MemoryStream();
            await CopyBoundedAsync(file, memory, 16384, ct).ConfigureAwait(false);
            var accountBytes = memory.ToArray();
            // Windows PowerShell 5.1 and some editors emit a UTF-8 BOM.
            if (accountBytes.Length >= 3 && accountBytes[0] == 0xef && accountBytes[1] == 0xbb && accountBytes[2] == 0xbf)
                accountBytes = accountBytes[3..];
            using var account = Parse(accountBytes);
            string username, password;
            try
            {
                username = Required(account.RootElement, "username");
                password = Required(account.RootElement, "password");
            }
            catch (InvalidOperationException)
            {
                throw ReportFailure("OF-SF account file requires nonempty username and password.");
            }
            if (account.RootElement.TryGetProperty("endpoint", out var binding) &&
                binding.ValueKind != JsonValueKind.Null && binding.GetString() is { Length: > 0 } address &&
                !IsAccountBound(address))
                throw ReportFailure("OF-SF account endpoint does not match OFSFEndpoint in private-server.json.");
            stage = "account-login";
            using var login = await PostAsync("/local/v1/accounts/login", new { username, password }, ct).ConfigureAwait(false);
            stage = "login-response";
            string slot = Identity(login.RootElement);
            string ticket = Ticket(login.RootElement);
            stage = "game-ticket";
            using var launch = await PostAsync("/local/v1/accounts/launch", new { slot, ticket }, ct).ConfigureAwait(false);
            stage = "ticket-response";
            if (Identity(launch.RootElement) != slot) throw InvalidResponse();
            var result = new LocalLoginResult(slot, username, Ticket(launch.RootElement));
            if (publish) lock (sync) { ThrowIfDisposed(); clientTicket = result.GatewayToken; unusedGrant = result.GatewayToken; unusedGrantDeadline = Environment.TickCount64 + 45000; }
            return result;
        }
        catch (Exception ex)
        {
            // Never log exception messages, account paths, bodies or credentials.
            for (Exception? cause = ex; cause != null; cause = cause.InnerException)
            {
                SafeDiagnostic("[Account] stage=" + stage + " error=" + cause.GetType().Name +
                    " hresult=" + cause.HResult.ToString("X8") +
                    (cause is SocketException socket ? " socket=" + socket.SocketErrorCode : ""));
            }
            throw;
        }
        finally { loginGate.Release(); }
    }

    /// <summary>Returns the IPv4 loopback port. Repeated calls return the same listener's port.</summary>
    public int StartGameBridge()
    {
        lock (sync)
        {
            ThrowIfDisposed();
            if (listener == null)
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start(16);
                _ = AcceptAsync(listener);
            }
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    // Public media still uses the verified ACCOUNT TLS preamble; direct HTTPS on the
    // realm port only exposes its contract endpoints. Never forward player credentials.
    internal async Task<byte[]?> GetPhotoAsync(string path, CancellationToken ct)
    {
        ThrowIfDisposed();
        if (path == null || !Regex.IsMatch(path, @"\A/private/photos/(?:thumb/)?[1-9][0-9]{0,18}\z") ||
            !long.TryParse(path[(path.LastIndexOf('/') + 1)..], out _))
            throw new InvalidOperationException("Invalid photo path.");
        const int limit = 2 * 1024 * 1024;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await SelectServerAsync(timeout.Token).ConfigureAwait(false);
            using var handler = testHandler?.Invoke() ?? new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
                MaxResponseHeadersLength = 8, MaxConnectionsPerServer = 1,
                ConnectCallback = async (_, token) => await OpenAsync("ACCOUNT", token).ConfigureAwait(false)
            };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            using var request = new HttpRequestMessage(HttpMethod.Get,
                new UriBuilder("http", endpoint.IdnHost, endpoint.Port) { Path = path }.Uri);
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Headers.Host = endpoint.Authority;
            request.Headers.ConnectionClose = true;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            long? declared = response.Content.Headers.ContentLength;
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "image/webp" ||
                declared is <= 20 or > limit || response.Content.Headers.ContentEncoding.Count != 0)
                throw new InvalidOperationException();
            using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var result = new MemoryStream();
            byte[] buffer = new byte[16384];
            while (true)
            {
                int count = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - (int)result.Length + 1)), timeout.Token).ConfigureAwait(false);
                if (count == 0) break;
                if (result.Length + count > limit) throw new InvalidOperationException();
                result.Write(buffer, 0, count);
            }
            byte[] bytes = result.ToArray();
            if (bytes.Length <= 20 || declared != null && declared != bytes.Length ||
                !bytes.AsSpan(0, 4).SequenceEqual(new byte[] { 82, 73, 70, 70 }) || !bytes.AsSpan(8, 4).SequenceEqual(new byte[] { 87, 69, 66, 80 }) ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)) != bytes.Length - 8)
                throw new InvalidOperationException();
            return bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or ObjectDisposedException or AuthenticationException or SocketException)
        {
            throw new InvalidOperationException("Photo unavailable.");
        }
    }

    private async Task<JsonDocument> PostAsync(string path, object payload, CancellationToken ct, bool registrationChallenge = false)
    {
        await SelectServerAsync(ct).ConfigureAwait(false);
        // HttpClient provides bounded HTTP/1 parsing (including chunked responses). The connection
        // callback supplies an already authenticated TLS stream with the OF-SF routing prefix.
        using var handler = testHandler?.Invoke() ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            MaxResponseHeadersLength = 8, MaxConnectionsPerServer = 1,
            ConnectCallback = async (_, token) => await OpenAsync("ACCOUNT", token).ConfigureAwait(false)
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        var httpOrigin = new UriBuilder("http", endpoint.IdnHost, endpoint.Port) { Path = path }.Uri;
        using var request = new HttpRequestMessage(HttpMethod.Post, httpOrigin);
        request.Version = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        request.Headers.Host = endpoint.Authority;
        request.Headers.ConnectionClose = true;
        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload));
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        bool registering = path == "/local/v1/accounts/register";
        bool registrationFlow = registering || path == "/local/v1/accounts/challenge";
        if (response.StatusCode != HttpStatusCode.OK && !(registering && response.StatusCode == HttpStatusCode.Created))
        {
            if (registrationFlow)
            {
                // Status-only allowlist: never inspect or forward an error response body.
                bool forRegistration = registering || registrationChallenge;
                string message = (int)response.StatusCode switch
                {
                    400 => "OF-SF account details or captcha are invalid. Request a new captcha and check your entries.",
                    403 => forRegistration
                        ? "OF-SF registration request refused. Public registration may be closed; check the service and secure connection."
                        : "OF-SF login captcha request refused. Check the service and secure connection.",
                    409 => "OF-SF account name is already taken. Choose another name or use your existing credentials.",
                    428 => "OF-SF account operation requires a new captcha.",
                    429 => "OF-SF account operation is rate limited. Wait before trying again.",
                    _ => "OF-SF account service refused the request. Keep your credentials and check account status before retrying."
                };
                throw RegistrationError(message);
            }
            if (path == "/local/v1/accounts/login")
            {
                string safe = (int)response.StatusCode switch
                {
                    400 => "OF-SF login details or captcha are invalid. Request a new captcha and check your entries.",
                    401 => "OF-SF account login refused. Check the account name and password.",
                    428 => "OF-SF login requires a captcha. Request a login captcha and try again.",
                    429 => "OF-SF login is rate limited. Wait before trying again.",
                    _ => "OF-SF account login refused. Check the service and secure connection."
                };
                try { diagnostic?.Invoke(safe); } catch { }
                throw new OFSFRegistrationException(safe, captchaRequired: (int)response.StatusCode == 428);
            }
            string stage = path == "/local/v1/accounts/login" ? "account login" : "game ticket reservation";
            string hint = response.StatusCode == HttpStatusCode.Unauthorized ? " Check the account name and password." :
                (int)response.StatusCode == 428 ? " A login captcha is required; use the supported account launcher or wait before retrying." : "";
            throw ReportFailure("OF-SF " + stage + " refused (HTTP " + (int)response.StatusCode + ")." + hint);
        }
        int limit = path == "/local/v1/accounts/challenge" ? 131072 : BodyLimit;
        if (response.Content.Headers.ContentLength > limit) throw InvalidResponse();
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await CopyBoundedAsync(body, buffer, limit, timeout.Token).ConfigureAwait(false);
        return Parse(buffer.ToArray());
    }

    private async Task SelectServerAsync(CancellationToken ct)
    {
        Task<OFSFEndpoint> attempt;
        lock (sync) attempt = selection;
        server = await attempt.WaitAsync(ct).ConfigureAwait(false);
    }

    internal bool IsAccountBound(string address)
    {
        OFSFEndpoint bound;
        try { bound = OFSFEndpoint.Parse(address); } catch (ArgumentException) { return false; }
        var trusted = OFSFEndpoint.Parse(OFSFNodeSelector.DefaultLinks[0]);
        bool builtInMirror = server.Pin == trusted.Pin && OFSFNodeSelector.DefaultLinks.Any(link => OFSFEndpoint.Parse(link).Origin == bound.Origin);
        if (bound.Pin != null) return bound.Pin == server.Pin &&
            (bound.Origin == endpoint || builtInMirror || mirrorOrigins.Contains(bound.Origin));
        if (bound.Origin == endpoint) return true;
        // Only the user's supplied mirror group may adopt the known previous service origin.
        // Arbitrary old origins and different fingerprints are rejected; account files stay untouched.
        return server.Pin == trusted.Pin && (builtInMirror || bound.Origin == new Uri("https://home-www.u3980474.nyat.app:18443/"));
    }

    private async Task<Stream> OpenAsync(string route, CancellationToken ct)
    {
        await SelectServerAsync(ct).ConfigureAwait(false);
        var tcp = new TcpClient { NoDelay = true };
        SslStream? tls = null;
        try
        {
            lock (sync)
            {
                ThrowIfDisposed();
                sockets.TryAdd(tcp, 0);
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            if (route == "GAME") ConfigureGameKeepAlive(tcp.Client, SafeDiagnostic);
            await tcp.ConnectAsync(endpoint.IdnHost, endpoint.Port, timeout.Token).ConfigureAwait(false);
            // r30: an explicit link pin authenticates the leaf DER certificate, including IP origins.
            // Links without pins retain normal platform trust and hostname validation.
            tls = new SslStream(tcp.GetStream(), false, (_, cert, _, errors) => server.ValidateCertificate(cert, errors));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = endpoint.IdnHost,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, timeout.Token).ConfigureAwait(false);
            await tls.WriteAsync(Encoding.ASCII.GetBytes("OF-SF/1 " + route + "\n"), timeout.Token).ConfigureAwait(false);
            return new OwnedStream(tls, () => { sockets.TryRemove(tcp, out _); tcp.Dispose(); });
        }
        catch
        {
            tls?.Dispose();
            sockets.TryRemove(tcp, out _);
            tcp.Dispose();
            throw;
        }
    }

    private async Task AcceptAsync(TcpListener server)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var local = await server.AcceptTcpClientAsync(lifetime.Token).ConfigureAwait(false);
                lock (sync)
                {
                    if (disposed || local.Client.RemoteEndPoint is not IPEndPoint peer ||
                        !IPAddress.IsLoopback(peer.Address) || Volatile.Read(ref connections) >= 16)
                    { local.Dispose(); continue; }
                    sockets.TryAdd(local, 0);
                    Interlocked.Increment(ref connections);
                }
                _ = BridgeAsync(local);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task BridgeAsync(TcpClient local)
    {
        string stage = "native-login-frame";
        try
        {
            local.NoDelay = true;
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            using var plain = local.GetStream();
            (uint packetId, string presented) = await ReadLoginFrameAsync(plain, cancelled.Token).ConfigureAwait(false);
            stage = "game-setup";
            using var remote = await EstablishGameAsync(plain, packetId, presented, cancelled.Token).ConfigureAwait(false);
            stage = "relay";
            await RelayAsync(plain, remote, cancelled.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or ObjectDisposedException or HttpRequestException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            // Direction-level relay events report the initiating EOF/fault before peer teardown.
            if (stage != "relay" && !lifetime.IsCancellationRequested)
                SafeDiagnostic("[Bridge] stage=" + stage + " error=" + ex.GetType().Name);
        }
        finally
        {
            sockets.TryRemove(local, out _);
            local.Dispose();
            Interlocked.Decrement(ref connections);
        }
    }

    // Hold the launch gate until the realm has consumed the one-use grant and replied.
    // A later launch invalidates the previous unconsumed grant, even on another TCP connection.
    internal async Task<Stream> EstablishGameAsync(Stream plain, uint packetId, string presented, CancellationToken ct,
        Func<CancellationToken, Task<Stream>>? testConnect = null)
    {
        await bridgeLoginGate.WaitAsync(ct).ConfigureAwait(false);
        Stream? remote = null;
        string stage = "grant-validation";
        try
        {
            string? fresh;
            lock (sync)
            {
                if (clientTicket == null || presented != clientTicket) throw new IOException("OF-SF bridge authentication refused.");
                fresh = Environment.TickCount64 < unusedGrantDeadline ? unusedGrant : null;
                unusedGrant = null; // Never retry a possibly consumed grant.
            }
            if (fresh == null)
            {
                stage = "fresh-grant";
                fresh = (await LoginFreshAsync(false).ConfigureAwait(false)).GatewayToken;
            }
            lock (sync) if (presented != clientTicket) throw new IOException("OF-SF login changed.");
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
            setup.CancelAfter(TimeSpan.FromSeconds(12));
            stage = "game-connect";
            remote = await (testConnect == null ? OpenAsync("GAME", setup.Token) : testConnect(setup.Token)).ConfigureAwait(false);
            stage = "game-login-write";
            await remote.WriteAsync(LoginFrame(packetId, fresh), setup.Token).ConfigureAwait(false);
            stage = "game-verify-read";
            byte[] response = await ReadVerifyResponseAsync(remote, packetId, setup.Token).ConfigureAwait(false);
            stage = "game-verify-forward";
            // Preserve the exact response, including a failure status. Never manufacture success.
            await plain.WriteAsync(response, setup.Token).ConfigureAwait(false);
            var established = remote; remote = null;
            return established;
        }
        catch (Exception ex)
        {
            if (!lifetime.IsCancellationRequested)
                SafeDiagnostic("[Bridge] stage=" + stage + " error=" + ex.GetType().Name);
            throw;
        }
        finally
        {
            try { remote?.Dispose(); }
            finally { bridgeLoginGate.Release(); }
        }
    }

    private static async Task<byte[]> ReadVerifyResponseAsync(Stream stream, uint expectedPacket, CancellationToken ct)
    {
        var prefix = new byte[2]; await ReadExactAsync(stream, prefix, ct).ConfigureAwait(false);
        int length = (prefix[0] << 8) | prefix[1];
        if (length < 1 || length > 128) throw new IOException("Invalid verify response header.");
        var header = new byte[length]; await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
        uint packet = 0, message = 0, flag = 0, bodyLength = 0, packs = 0;
        var seen = new HashSet<uint>();
        for (int p = 0; p < header.Length;)
        {
            uint tag = Varint(header, ref p), field = tag >> 3;
            if (field < 1 || field > 6 || (tag & 7) != 0 || !seen.Add(field)) throw new IOException("Invalid verify response header.");
            uint value = Varint(header, ref p);
            switch (field) { case 1: packet = value; break; case 2: message = value; break; case 3: flag = value; break; case 4: bodyLength = value; break; case 5: packs = value; break; }
        }
        if (packet != expectedPacket || message != 1002 || flag != 0 || packs > 1 || bodyLength > 4096) throw new IOException("Unsupported verify response.");
        var frame = new byte[2 + length + (int)bodyLength];
        prefix.CopyTo(frame, 0); header.CopyTo(frame, 2);
        var body = new byte[(int)bodyLength]; await ReadExactAsync(stream, body, ct).ConfigureAwait(false);
        body.CopyTo(frame, 2 + length);
        return frame;
    }

    // Only the bounded, uncompressed VerifyLoginTokenReq is rewritten. All later frames are opaque.
    private static async Task<(uint, string)> ReadLoginFrameAsync(Stream stream, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        var size = new byte[2]; await ReadExactAsync(stream, size, deadline.Token).ConfigureAwait(false);
        int length = (size[0] << 8) | size[1];
        if (length < 1 || length > 128) throw new IOException("Invalid native header.");
        var header = new byte[length]; await ReadExactAsync(stream, header, deadline.Token).ConfigureAwait(false);
        uint packet = 0, message = 0, flag = 0, bodyLength = 0, packs = 0;
        var seen = new HashSet<uint>();
        for (int p = 0; p < header.Length;)
        {
            uint tag = Varint(header, ref p), field = tag >> 3;
            if (field < 1 || field > 6 || (tag & 7) != 0 || !seen.Add(field)) throw new IOException("Invalid native header.");
            uint value = Varint(header, ref p);
            switch (field) { case 1: packet = value; break; case 2: message = value; break; case 3: flag = value; break; case 4: bodyLength = value; break; case 5: packs = value; break; }
        }
        if (message != 1001 || flag != 0 || packs > 1 || bodyLength > 4096) throw new IOException("Unsupported native login.");
        var body = new byte[(int)bodyLength]; await ReadExactAsync(stream, body, deadline.Token).ConfigureAwait(false);
        string? token = null;
        for (int p = 0; p < body.Length;)
        {
            uint tag = Varint(body, ref p), field = tag >> 3;
            if (field == 0) throw new IOException("Invalid native login.");
            if ((tag & 7) == 2)
            {
                uint count = Varint(body, ref p);
                if (count > body.Length - p) throw new IOException("Invalid native login.");
                if (field == 3)
                {
                    if (token != null) throw new IOException("Invalid native login.");
                    token = Encoding.UTF8.GetString(body, p, (int)count);
                }
                p += (int)count;
            }
            else
            {
                if (field == 3) throw new IOException("Invalid native login.");
                switch (tag & 7)
                {
                    case 0: Varint(body, ref p); break;
                    case 1: p += 8; break;
                    case 5: p += 4; break;
                    default: throw new IOException("Invalid native login.");
                }
                if (p > body.Length) throw new IOException("Invalid native login.");
            }
        }
        if (token == null) throw new IOException("Native login ticket missing.");
        return (packet, token);
    }
    private static uint Varint(byte[] bytes, ref int p)
    {
        uint result = 0;
        for (int shift = 0; shift <= 28; shift += 7)
        {
            if (p >= bytes.Length) throw new IOException("Truncated protobuf.");
            byte b = bytes[p++];
            if (shift == 28 && b > 15) throw new IOException("Invalid protobuf.");
            result |= (uint)(b & 127) << shift;
            if ((b & 128) == 0) return result;
        }
        throw new IOException("Invalid protobuf.");
    }
    private static void PutVarint(List<byte> bytes, uint value)
    {
        while (value >= 128) { bytes.Add((byte)((value & 127) | 128)); value >>= 7; }
        bytes.Add((byte)value);
    }
    private static byte[] LoginFrame(uint packet, string ticket)
    {
        byte[] token = Encoding.UTF8.GetBytes(ticket);
        var body = new List<byte> { 26 }; PutVarint(body, (uint)token.Length); body.AddRange(token);
        var head = new List<byte> { 8 }; PutVarint(head, packet);
        head.Add(16); PutVarint(head, 1001); head.Add(32); PutVarint(head, (uint)body.Count);
        var frame = new List<byte> { (byte)(head.Count >> 8), (byte)head.Count }; frame.AddRange(head); frame.AddRange(body);
        return frame.ToArray();
    }
    private static async Task ReadExactAsync(Stream stream, byte[] bytes, CancellationToken ct)
    {
        int p = 0;
        while (p < bytes.Length)
        {
            int count = await stream.ReadAsync(bytes.AsMemory(p), ct).ConfigureAwait(false);
            if (count == 0) throw new IOException("Truncated native login.");
            p += count;
        }
    }

    private void SafeDiagnostic(string text)
    {
        try { diagnostic?.Invoke(text); } catch { }
    }

    // Kernel TCP probes preserve quiet mappings and detect dead peers without inventing game packets.
    // Platforms may support SO_KEEPALIVE but not every timing option; keep each supported setting.
    internal static void ConfigureGameKeepAlive(Socket socket, Action<string>? log = null)
    {
        Set(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, 1, "enabled");
        Set(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30, "idle");
        Set(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10, "interval");
        Set(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 6, "retries");
        void Set(SocketOptionLevel level, SocketOptionName option, int value, string name)
        {
            try { socket.SetSocketOption(level, option, value); }
            catch (Exception ex) when (ex is SocketException or NotSupportedException or ArgumentException or ObjectDisposedException)
            {
                try { log?.Invoke("[Bridge] stage=tcp-keepalive option=" + name + " error=" + ex.GetType().Name +
                    " hresult=" + ex.HResult.ToString("X8") +
                    (ex is SocketException se ? " socket=" + se.SocketErrorCode : "")); } catch { }
            }
        }
    }

    internal async Task RelayAsync(Stream plain, Stream remote, CancellationToken ct)
    {
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var upstream = RelayDirectionAsync(plain, remote, "upstream", cancelled.Token);
        var downstream = RelayDirectionAsync(remote, plain, "downstream", cancelled.Token, new ScenePacketDiagnostics(diagnostic));
        await Task.WhenAny(upstream, downstream).ConfigureAwait(false);
        cancelled.Cancel();
        // A failed close must not strand the peer socket or leave its pump unobserved.
        Close(plain, "upstream");
        Close(remote, "downstream");
        await Task.WhenAll(upstream, downstream).ConfigureAwait(false);
        void Close(Stream stream, string direction)
        {
            try { stream.Dispose(); }
            catch (Exception ex) { RelayCauses(ex, direction, "relay-close"); }
        }
    }

    private void RelayCauses(Exception ex, string direction, string stage = "relay-cause")
    {
        // Fixed depth bounds malformed exception chains. Never include messages, wire data or identity.
        for (int depth = 0; ex != null && depth < 4; depth++, ex = ex.InnerException!)
            SafeDiagnostic("[Bridge] stage=" + stage + " direction=" + direction + " depth=" + depth +
                " error=" + ex.GetType().Name + " hresult=" + ex.HResult.ToString("X8") +
                (ex is SocketException socket ? " socket=" + socket.SocketErrorCode : ""));
    }

    private sealed class RelayProgress
    {
        internal readonly long Started = Environment.TickCount64;
        internal long Bytes, LastForward = -1;
    }

    internal async Task RelayDirectionAsync(Stream source, Stream target, string direction, CancellationToken ct, ScenePacketDiagnostics? observer = null)
    {
        // Direction is locally assigned, never derived from the wire or account data.
        if (direction != "upstream" && direction != "downstream") throw new ArgumentException(nameof(direction));
        var progress = new RelayProgress();
        string end = "EOF";
        Exception? failure = null;
        try
        {
            await PumpCoreAsync(source, target, ct, observer, progress).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            end = ct.IsCancellationRequested ? "cancelled" : "fault";
            // Peer teardown cancellation is expected. Preserve only the initiating failure chain.
            if (!ct.IsCancellationRequested) RelayCauses(ex, direction);
            throw;
        }
        finally
        {
            long now = Environment.TickCount64;
            SafeDiagnostic("[Bridge] stage=relay-summary direction=" + direction + " end=" + end +
                " bytes=" + progress.Bytes + " durationMs=" + (now - progress.Started) +
                " idleMs=" + (progress.LastForward < 0 ? -1 : now - progress.LastForward));
            // Keep the original EOF/error event text for existing log consumers.
            if (!ct.IsCancellationRequested)
                SafeDiagnostic("[Bridge] stage=relay direction=" + direction +
                    (failure == null ? " end=EOF" : " error=" + failure.GetType().Name));
        }
    }

    internal static Task PumpAsync(Stream source, Stream target, CancellationToken ct, ScenePacketDiagnostics? observer = null)
        => PumpCoreAsync(source, target, ct, observer, null);

    private static async Task PumpCoreAsync(Stream source, Stream target, CancellationToken ct, ScenePacketDiagnostics? observer, RelayProgress? progress)
    {
        var buffer = new byte[65536];
        while (true)
        {
            // Established GAME relays have no read-idle deadline. Only EOF, IO failure or cancellation ends one.
            int count = await source.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (count == 0) return;
            await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            if (progress != null) { progress.Bytes += count; progress.LastForward = Environment.TickCount64; }
            observer?.Feed(buffer.AsSpan(0, count));
        }
    }

    private static async Task CopyBoundedAsync(Stream input, Stream output, int limit, CancellationToken ct)
    {
        var buffer = new byte[1024];
        int total = 0, count;
        while ((count = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - total + 1)), ct).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > limit) throw InvalidResponse();
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
        }
    }

    private static JsonDocument Parse(byte[] data)
    {
        try { return JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 16 }); }
        catch (JsonException) { throw InvalidResponse(); }
    }
    private static string Required(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var value) ||
            value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString())) throw InvalidResponse();
        return value.GetString()!;
    }
    private static string Identity(JsonElement root)
    {
        if (Required(root, "realm") != Realm) throw InvalidResponse();
        string slot = Required(root, "slot");
        if (!Regex.IsMatch(slot, @"\Aofp_[0-9a-f]{32}\z", RegexOptions.CultureInvariant)) throw InvalidResponse();
        return slot;
    }
    private static string Ticket(JsonElement root)
    {
        string ticket = Required(root, "ticket");
        if (!Regex.IsMatch(ticket, @"\Aoft_[A-Za-z0-9_-]{43}\z", RegexOptions.CultureInvariant)) throw InvalidResponse();
        return ticket;
    }
    // Only call with locally constructed messages. Never include server bodies or exception messages.
    private InvalidOperationException ReportFailure(string safeMessage)
    {
        try { diagnostic?.Invoke(safeMessage); } catch { /* Diagnostics must not affect login. */ }
        return new InvalidOperationException(safeMessage);
    }
    private static InvalidOperationException InvalidResponse() => new("OF-SF response or account JSON is invalid.");
    private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException(nameof(OFSFClient)); }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            clientTicket = null;
            unusedGrant = null;
            lifetime.Cancel();
            listener?.Stop();
            foreach (var tcp in sockets.Keys) tcp.Dispose();
            sockets.Clear();
        }
    }

    // Ensures a completed HTTP request also releases its tracked TCP connection.
    private sealed class OwnedStream : Stream
    {
        private readonly Stream stream;
        private Action? close;
        internal OwnedStream(Stream stream, Action close) { this.stream = stream; this.close = close; }
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => stream.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => stream.Flush();
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => stream.Write(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => stream.ReadAsync(buffer, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => stream.WriteAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { stream.Dispose(); }
                finally { Interlocked.Exchange(ref close, null)?.Invoke(); }
            }
            base.Dispose(disposing);
        }
    }
}
