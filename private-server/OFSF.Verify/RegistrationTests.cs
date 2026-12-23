using System.Net;
using System.Text;
using System.Text.Json;
using OverField.PrivateServer;

internal static class RegistrationTests
{
    private const string User = "fixture-user", Password = "fixture-password", Id = "abcdefghijklmnopqrstuvwxyzABCDEF";
    private static readonly object Receipt = new { realm = "overfield-local-v1", slot = "ofp_" + new string('a', 32), ticket = "oft_" + new string('b', 43) };
    private static void Check(bool ok) { if (!ok) throw new Exception("Registration fixture assertion"); }
    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> send;
        internal Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) => this.send = send;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
    }
    private static HttpResponseMessage Response(int status, object value) => new((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private static async Task<OFSFRegistrationException> Fails(Func<Task> work)
    {
        try { await work(); } catch (OFSFRegistrationException e) { Check(!e.SafeMessage.Contains(Password)); return e; }
        throw new Exception("Expected safe failure");
    }
    public static async Task RunAsync()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "ofsf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "account.json");
        int calls = 0;
        Func<HttpRequestMessage, Task<HttpResponseMessage>> send = async request =>
        {
            calls++;
            Check(request.Headers.Host == "fixture.invalid" && request.Method == HttpMethod.Post);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync());
            Check(body.RootElement.GetProperty("username").GetString() == User);
            Check(body.RootElement.GetProperty("password").GetString() == Password);
            Check(body.RootElement.GetProperty("challenge_id").GetString() == Id);
            Check(body.RootElement.GetProperty("answer").GetString() == "23456");
            Check(body.RootElement.GetProperty("nickname").GetString() == "");
            return Response(201, Receipt);
        };
        OFSFClient Client() => new("https://fixture.invalid", path, null, () => new Handler(send));
        try
        {
            foreach (int status in new[] { 200, 201 })
            {
                send = _ => { calls++; return Task.FromResult(Response(status, Receipt)); };
                using var client = Client(); await client.RegisterAndSaveAsync(User, Password, Id, "23456");
                using var saved = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
                Check(saved.RootElement.GetProperty("endpoint").GetString() == "https://fixture.invalid/");
                Check(saved.RootElement.GetProperty("password").GetString() == Password);
                int before = calls; await Fails(() => client.RegisterAndSaveAsync(User, Password, Id, "23456"));
                Check(calls == before); File.Delete(path);
            }
            // Invalid form is rejected locally before any ACCOUNT operation.
            int rejectedCalls = calls;
            using (var client = Client())
            {
                await Fails(() => client.RegisterAndSaveAsync("!", Password, Id, "23456"));
                await Fails(() => client.RegisterAndSaveAsync(User, "short", Id, "23456"));
                await Fails(() => client.RegisterAndSaveAsync(User, Password, Id, "11111"));
            }
            Check(calls == rejectedCalls && !File.Exists(path));
            // Exact register form, including deferred nickname and public captcha fields.
            send = async request =>
            {
                calls++; using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync());
                var r = body.RootElement;
                Check(r.EnumerateObject().Count() == 5 && r.GetProperty("username").GetString() == User && r.GetProperty("password").GetString() == Password && r.GetProperty("nickname").GetString() == "" && r.GetProperty("challenge_id").GetString() == Id && r.GetProperty("answer").GetString() == "23456");
                return Response(201, Receipt);
            };
            using (var client = Client()) await client.RegisterAndSaveAsync(User, Password, Id, "23456");
            File.Delete(path);
            foreach (int status in new[] { 400, 403, 409, 428, 429, 500, 302 })
            {
                send = _ => Task.FromResult(Response(status, new { error = Password }));
                using var client = Client(); var ex = await Fails(() => client.RegisterAndSaveAsync(User, Password, Id, "23456"));
                Check(!ex.RegistrationConfirmed && !File.Exists(path));
            }
            foreach (object invalid in new object[] { new { realm = "wrong" }, new { realm = "overfield-local-v1", slot = "bad", ticket = "bad" } })
            {
                send = _ => Task.FromResult(Response(201, invalid)); using var client = Client();
                await Fails(() => client.RegisterAndSaveAsync(User, Password, Id, "23456")); Check(!File.Exists(path));
            }
            // A racing creator is preserved; remote success is clearly reported so UI keeps credentials.
            send = async _ => { await File.WriteAllTextAsync(path, "existing"); return Response(201, Receipt); };
            using (var client = Client()) Check((await Fails(() => client.RegisterAndSaveAsync(User, Password, Id, "23456"))).RegistrationConfirmed);
            Check(await File.ReadAllTextAsync(path) == "existing"); File.Delete(path);
            // Bounded PNG challenge plus oversized body, bad base64 and decompression dimensions.
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX2kAAAAASUVORK5CYII=");
            foreach (bool registering in new[] { true, false })
            {
                send = async request => { using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync()); Check(body.RootElement.GetProperty("purpose").GetString() == (registering ? "register" : "login")); return Response(200, new { challenge_id = Id, image_png = Convert.ToBase64String(png), expires_in = 120 }); };
                using var client = Client(); var challenge = await client.GetAccountChallengeAsync(User, registering); Check(challenge.CaptchaId == Id && challenge.ImagePng.SequenceEqual(png) && challenge.ExpiresInSeconds == 120);
            }
            // The launcher contract does not require a fixed 32-character token;
            // clients must accept a rotated but still URL-safe challenge id.
            send = _ => Task.FromResult(Response(200, new { challenge_id = "short_token", image_png = Convert.ToBase64String(png), expires_in = 120 }));
            using (var client = Client()) Check((await client.GetRegistrationChallengeAsync(User)).CaptchaId == "short_token");
            // A refused login captcha must not claim that public registration is closed.
            send = _ => Task.FromResult(Response(403, new { error = Password }));
            foreach (bool registering in new[] { false, true })
            {
                using var client = Client();
                var failure = await Fails(async () => { await client.GetAccountChallengeAsync(User, registering); });
                Check(failure.SafeMessage.Contains(registering ? "registration request refused" : "login captcha request refused"));
                Check(registering || !failure.SafeMessage.Contains("registration"));
                Check(!File.Exists(path));
            }
            foreach (string image in new[] { "invalid", new string('A', 140000), Convert.ToBase64String(new byte[33]) })
            {
                send = _ => Task.FromResult(Response(200, new { challenge_id = Id, image_png = image, expires_in = 120 })); using var client = Client();
                await Fails(async () => { await client.GetRegistrationChallengeAsync(User); });
            }
            png[16] = 127;
            send = _ => Task.FromResult(Response(200, new { challenge_id = Id, image_png = Convert.ToBase64String(png), expires_in = 120 }));
            using (var client = Client()) await Fails(async () => { await client.GetRegistrationChallengeAsync(User); });
            // Existing-account first login, optional public login captcha, launch, saved login reuse.
            int logins = 0, launches = 0;
            send = async request =>
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync());
                if (request.RequestUri!.AbsolutePath.EndsWith("/login")) { logins++; Check(body.RootElement.GetProperty("password").GetString() == Password); }
                else { launches++; Check(request.RequestUri.AbsolutePath.EndsWith("/launch")); }
                return Response(200, Receipt);
            };
            using (var client = Client())
            {
                var result = await client.LoginAndSaveAsync(User, Password, Id, "23456"); Check(result.UserName == User);
                await client.LoginAsync(); Check(logins == 2 && launches == 2);
            }
            File.Delete(path);
            // A mismatched launch receipt must never persist credentials.
            send = request => Task.FromResult(Response(200, request.RequestUri!.AbsolutePath.EndsWith("/login") ? Receipt : new { realm = "overfield-local-v1", slot = "ofp_" + new string('c', 32), ticket = "oft_" + new string('d', 43) }));
            using (var client = Client()) await Fails(async () => { await client.LoginAndSaveAsync(User, Password); });
            Check(!File.Exists(path));
            send = _ => Task.FromResult(Response(428, new { error = Password }));
            using (var client = Client()) Check((await Fails(async () => { await client.LoginAndSaveAsync(User, Password); })).CaptchaRequired);
            Check(!File.Exists(path));
            send = _ => Task.FromResult(Response(401, new { error = Password }));
            using (var client = Client()) await Fails(async () => { await client.LoginAndSaveAsync(User, Password); });
            Check(!File.Exists(path) && !Directory.GetFiles(directory, "*.tmp").Any());
            Console.WriteLine("PASS fake registration 200/201, captcha bounds, safe refusals, atomic no-clobber/race, first login + launch + saved login, login captcha required");
        }
        finally { Directory.Delete(directory, true); }
    }
}
