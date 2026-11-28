# OFSF transport verification (.NET 6)

This standalone project links OFSFClient.cs and LocalLoginClient.cs directly; no launcher, MelonLoader, Harmony, NuGet packages or game installation is required.

```
dotnet run --project private-server/OFSF.Verify/OFSF.Verify.csproj
```

Default checks cover bounded native login framing, malformed/truncated/compressed request rejection, four concurrent unauthenticated loopback connections failing closed, disposal, and a self-signed TLS server rejected before credentials. The test does not modify any certificate store. Synthetic credentials used by that negative TLS fixture are deleted in finally.

For ONE explicitly authorized live login, provide OFSF_ENDPOINT, OFSF_USERNAME and OFSF_PASSWORD through environment variables without putting their values in scripts or logs, then run:

```
dotnet run --project private-server/OFSF.Verify/OFSF.Verify.csproj -- --real
```

Live mode requires Windows. It sends account JSON through a current-user-only named pipe rather than a credential file on disk. It performs exactly one password login and launch reservation, starts the loopback bridge, sends VerifyLoginTokenReq (1001), and requires VerifyLoginTokenRsp (1002) with status 1 and a nonzero user_id. It never sends PlayerLogin or changes character state. It does not retry authentication. Logs contain only pass/fail descriptions and exception type, never account credentials, tickets or server bodies. A failed test must be investigated before repeating it to avoid account rate limits.

## API

```csharp
public sealed class OFSFClient : IDisposable
{
    public OFSFClient(string endpoint, string accountFile);
    public Task<LocalLoginResult> LoginAsync();
    public Task<OFSFRegistrationChallenge> GetRegistrationChallengeAsync(string username);
    public Task<OFSFRegistrationChallenge> GetAccountChallengeAsync(string username, bool registering);
    public Task RegisterAndSaveAsync(string username, string password, string captchaId, string captchaAnswer);
    public Task<LocalLoginResult> LoginAndSaveAsync(string username, string password, string captchaId = "", string captchaAnswer = "");
    public int StartGameBridge();
    public void Dispose();
}
```

Endpoint must be an HTTPS origin with an explicit port when needed. The existing account JSON must contain username and password; optional nonempty endpoint binding must match. The transport reads but never rewrites this JSON. LoginAsync always exchanges username/password and then reserves a native game ticket. Result Uid is the account slot, UserName is the supplied username, GatewayToken is the launch game ticket.

The bridge listens only on IPv4 127.0.0.1 with an OS-selected port. Repeated StartGameBridge calls return the same port. Its first frame must be an uncompressed VerifyLoginTokenReq carrying exactly the most recent LoginAsync result ticket. It enforces a 7-second first-frame deadline, 128-byte header and 4096-byte body limits. The first connection consumes the cached grant within 45 seconds; later connections or an expired cached grant perform fresh password login + launch and replace only the remote native login frame. Later bytes are relayed unchanged. No OFR resume support is included. At most 16 local connections are admitted, with bounded 64 KiB relay buffers and 150-second idle deadlines. Dispose cancels listener and closes tracked local/remote connections.

For missing account JSON, the UI can explicitly register a chosen account or sign in to an existing account. GetRegistrationChallengeAsync posts `{username,purpose:"register"}` to `/local/v1/accounts/challenge`; GetAccountChallengeAsync with registering=false requests purpose `login`. The DTO exposes CaptchaId, bounded PNG ImagePng bytes, a local Prompt and ExpiresInSeconds (at most 120). Captchas are server-bound to the username, purpose and public source, are single-use, and must be refreshed after a failed attempt. RegisterAndSaveAsync submits username/password/nickname=""/challenge_id/answer and accepts HTTP 200 or 201 only after validating realm, slot and ticket. It never retries or generates credentials. Registration does not reserve a game ticket: invoke LoginAsync after successful save. LoginAndSaveAsync instead validates password login and the matching launch receipt before saving, publishes the launch ticket and returns LocalLoginResult; later LoginAsync reads the saved account normally.

Both save methods refuse any existing account configuration and create a temporary file beside the destination, flush it, and move without overwrite. The saved JSON contains only endpoint, username and password. Failed registration never saves credentials. If remote registration succeeds but local save fails (including a racing file creator), OFSFRegistrationException.RegistrationConfirmed is true. The UI must retain the entered credentials, tell the user the account already exists, and offer existing-account login after fixing storage; it must not register the account again. On any ambiguous network/receipt failure retain credentials and check account status before manually retrying. Temporary files are removed on failure on a best-effort basis.

UI errors use OFSFRegistrationException.SafeMessage, composed exclusively from local message strings; RegistrationConfirmed flags registration recovery and CaptchaRequired flags HTTP 428 login. Status-based messages cover invalid captcha/form (400), registration closed (403), name conflict (409), captcha required (428), rate limits (429), and generic refusal. Error bodies are never read or displayed. The diagnostic callback also receives safe messages. For a login captcha, request GetAccountChallengeAsync(username,false), then explicitly retry LoginAndSaveAsync with the displayed challenge ID and entered five digits. No automatic retry is performed. Existing saved-account LoginAsync also reports a safe login-captcha error but does not run an interactive challenge flow; bridge framing remains unchanged.

Default fake tests cover 200/201 registration, exact public captcha payload, malformed/oversized images, local input rejection, safe HTTP refusal messages, malformed receipts, no-overwrite including a racing creator after confirmed registration, first login + launch + saved login, launch identity mismatch, and login captcha-required responses. The only transport injection is an internal constructor accepting a message-handler factory; the public constructor always uses verified TLS. Default verification never creates remote accounts or performs a public registration request.

TLS always uses system certificate trust and hostname verification. HTTP response headers are capped at 8 KiB and bodies at 4 KiB (challenge JSON at 128 KiB, base64 at 120000 chars, PNG at 90000 bytes, dimensions at 1024×256); redirects, proxies and cookies are disabled. Connect/TLS has a 12-second deadline, each HTTP exchange 15 seconds, each login 30 seconds. No credentials or tickets are logged.
