using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OverField.PrivateServer;

internal static class ChannelFixtures
{
    private const string Prefix = "PackageManifest_DefaultPackage";
    private const string Steam = "2026-10-24-12-00-58";

    public static async Task Run(Action<bool, string> check)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "OFSFChannels.Verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var fixture in new[] {
                (Build: "2026-10-21-14-05-50", Patch: "2026-11-25-19-54-41", Packaged: false),
                (Build: "2026-10-21-14-06-13", Patch: "2026-11-25-19-54-41", Packaged: false),
                (Build: Steam, Patch: Steam, Packaged: true),
                (Build: Steam, Patch: "2026-11-25-17-28-12", Packaged: false) })
            {
                string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
                var data = Create(home, fixture.Build, fixture.Patch, fixture.Packaged);
                using var dispatch = new OFSFDispatch(home, 22102);
                dispatch.Start();
                using var http = new HttpClient { BaseAddress = new Uri(dispatch.BaseUrl), Timeout = TimeSpan.FromSeconds(10) };
                string label = fixture.Build + (fixture.Packaged ? " packaged" : " host");
                string expectedChannel = fixture.Build == Steam ? "steam" : fixture.Build == "2026-10-21-14-05-50" ? "taptap" : "bilibili";
                check(dispatch.ChannelName == expectedChannel && dispatch.ProgramBuild == fixture.Build && dispatch.CurrentVersion == fixture.Build + "_" + fixture.Patch, label + " exact channel/build/version");
                foreach (string mount in new[] { "", "/private-game" })
                {
                    using var login = await http.PostAsync(mount + "/dispatch/get_login_url_list", new StringContent("ignored"));
                    byte[] body = await login.Content.ReadAsByteArrayAsync();
                    check(login.StatusCode == HttpStatusCode.OK, label + mount + " login HTTP 200");
                    if (fixture.Build == Steam)
                        check(body.Length == 0 && login.Content.Headers.ContentLength == 0, label + mount + " Steam zero bytes, not JSON null");
                    else
                    {
                        using var json = JsonDocument.Parse(body);
                        var list = json.RootElement.GetProperty("LoginUrlList");
                        check(list.GetArrayLength() == (fixture.Build == "2026-10-21-14-05-50" ? 1 : 0), label + mount + " login list shape");
                        if (list.GetArrayLength() != 0) check(list[0].GetProperty("loginUrl").GetString() == dispatch.BaseUrl, "TapTap login origin");
                    }
                    using var hotRequest = new HttpRequestMessage(HttpMethod.Post, mount + "/dispatch/client_hot_update");
                    hotRequest.Headers.Host = "untrusted.example:443";
                    using var hot = await http.SendAsync(hotRequest);
                    using var hotJson = JsonDocument.Parse(await hot.Content.ReadAsByteArrayAsync());
                    var plan = hotJson.RootElement;
                    check(plan.GetProperty("ssAppId").GetString() == (fixture.Build == Steam ? new string('0', 32) : "") &&
                        plan.GetProperty("ssServerUrl").GetString() == (fixture.Build == Steam ? dispatch.BaseUrl : ""), label + mount + " hot update channel fields");
                    check(plan.GetProperty("hotOssUrl").GetString() == dispatch.BaseUrl + "/Resources" &&
                        plan.GetProperty("currentVersion").GetString() == dispatch.CurrentVersion, label + mount + " local origin independent of Host");
                    using var region = JsonDocument.Parse(await http.GetByteArrayAsync(mount + "/dispatch/region_info"));
                    check(region.RootElement.GetProperty("currentVersion").GetString() == dispatch.CurrentVersion, label + mount + " region exact version");
                    string resource = mount + "/Resources/" + fixture.Build + "/";
                    check((await http.GetByteArrayAsync(resource + data.Digest + ".bundle")).SequenceEqual(data.Bundle), label + mount + " allowlisted local bundle");
                    check(await http.GetStringAsync(resource + Prefix + ".version") == fixture.Patch, label + mount + " selected version bytes");
                    check((await http.GetAsync(resource + "not-allowlisted.bundle")).StatusCode == HttpStatusCode.NotFound, label + mount + " unknown resource rejected");
                    check((await http.GetAsync(mount + "/Resources/2000-01-01-00-00-00/" + data.Digest + ".bundle")).StatusCode == HttpStatusCode.NotFound, label + mount + " foreign build prefix rejected");
                }
                File.WriteAllBytes(data.BundlePath, new byte[data.Bundle.Length]);
                check((await http.GetAsync("/Resources/" + fixture.Build + "/" + data.Digest + ".bundle")).StatusCode == HttpStatusCode.NotFound, label + " changed bundle rejected");
                File.AppendAllText(data.VersionPath, "changed");
                check((await http.GetAsync("/Resources/" + fixture.Build + "/" + Prefix + ".version")).StatusCode == HttpStatusCode.NotFound, label + " changed metadata rejected");
            }
            foreach (string build in new[] { "", "2026-10-21-14-05-51", "taptap2026-10-21-14-05-50", "bilibili2026-10-21-14-06-13", "steam2026-10-24-12-00-58", "2026-10-24-12-00-58_suffix", "2026-10-21-14-05-50\nextra", "../../version" })
            {
                string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Create(home, build, Steam, false);
                Reject(home, false, check, "unknown/malformed program build rejected: " + build.Replace('\n', ' '));
            }
            foreach (string mode in new[] { "missing", "bad-hash", "unknown-patch", "packaged-patch", "stale-cache", "wrong-layout" })
            {
                string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
                var data = Create(home, Steam, mode == "unknown-patch" ? "2026-12-01-00-00-00" : mode == "packaged-patch" ? "2026-11-25-17-28-12" : Steam, mode != "stale-cache");
                if (mode == "missing") File.Delete(data.VersionPath);
                if (mode == "bad-hash") File.WriteAllText(Path.ChangeExtension(data.VersionPath, null) + "_" + Steam + ".hash", "wrong");
                if (mode == "stale-cache")
                {
                    // A valid packaged base must never override a present but broken HostPlayMode selection.
                    Create(home, Steam, Steam, true);
                    File.WriteAllText(data.VersionPath, "2026-12-01-00-00-00");
                }
                if (mode == "wrong-layout") Directory.Move(Path.Combine(home, "launcher_Data"), Path.Combine(home, "OverField_Data"));
                Reject(home, true, check, "Steam safely rejects " + mode);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Reject(string home, bool steam, Action<bool, string> check, string label)
    {
        try { using var ignored = new OFSFDispatch(home, 22102); check(false, label); }
        catch (InvalidDataException ex) { check(!steam || ex.Message.Contains("reliable installed active manifest"), label); }
    }

    private static (byte[] Bundle, string Digest, string BundlePath, string VersionPath) Create(string home, string build, string patch, bool packaged)
    {
        string package = Path.Combine(home, "launcher_Data", packaged ? "StreamingAssets" : "", "yoo", "DefaultPackage");
        string manifests = packaged ? package : Path.Combine(package, "ManifestFiles");
        Directory.CreateDirectory(manifests);
        File.WriteAllText(Path.Combine(home, "version"), build);
        string versionPath = Path.Combine(manifests, Prefix + ".version");
        File.WriteAllText(versionPath, patch);
        byte[] bundle = Encoding.ASCII.GetBytes("synthetic channel bundle only");
        string digest = Convert.ToHexString(MD5.HashData(bundle)).ToLowerInvariant();
        byte[] manifest = Encoding.ASCII.GetBytes(".bundleAAAA\x20\x00" + digest + "\x08\x00" + "12345678").Concat(BitConverter.GetBytes((long)bundle.Length)).ToArray();
        string active = Path.Combine(manifests, Prefix + "_" + patch);
        File.WriteAllBytes(active + ".bytes", manifest);
        File.WriteAllText(active + ".hash", Convert.ToHexString(MD5.HashData(manifest)).ToLowerInvariant());
        string bundlePath = packaged ? Path.Combine(package, digest + ".bundle") : Path.Combine(package, "CacheFiles", digest[..2], digest, "__data");
        Directory.CreateDirectory(Path.GetDirectoryName(bundlePath)!);
        File.WriteAllBytes(bundlePath, bundle);
        return (bundle, digest, bundlePath, versionPath);
    }
}
