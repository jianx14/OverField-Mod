using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OverField.PrivateServer;

internal static class ChannelFixtures
{
    internal const string Prefix = "PackageManifest_DefaultPackage";
    internal const string Tap = "2026-10-21-14-05-50", Bili = "2026-10-21-14-06-13", Steam = "2026-10-24-12-00-58";
    internal static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    internal static void Manifest(string directory, string version, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, Prefix + "_" + version + ".bytes"), bytes);
        File.WriteAllText(Path.Combine(directory, Prefix + "_" + version + ".hash"), Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant());
    }
    internal static OFSFDispatch.ResourceIdentity Identity(string home, byte[] manifest, int count)
    {
        string streaming = Path.Combine(home, "launcher_Data", "StreamingAssets", "yoo", "DefaultPackage");
        Manifest(streaming, File.ReadAllText(Path.Combine(home, "version")).Trim(), manifest);
        return new(Sha(manifest), Sha(manifest), count);
    }
    public static async Task Run(Action<bool, string> check)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "OFSFChannels.Verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var fixture in new[] { (Tap, "2026-11-07-22-39-35"), (Tap, "2026-11-25-10-44-03"), (Tap, "2026-11-25-19-54-41"), (Bili, "2026-11-25-19-54-31") })
            {
                string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
                var data = Create(home, fixture.Item1, fixture.Item2);
                using var dispatch = new OFSFDispatch(home, 22102, data.Identity);
                dispatch.Start();
                using var http = new HttpClient { BaseAddress = new Uri(dispatch.BaseUrl), Timeout = TimeSpan.FromSeconds(10) };
                string label = fixture.ToString();
                check(dispatch.ChannelName == (fixture.Item1 == Tap ? "taptap" : "bilibili") && dispatch.CurrentVersion == fixture.Item1 + "_" + fixture.Item2, label + " exact edition");
                foreach (string mount in new[] { "", "/private-game" })
                {
                    using var login = JsonDocument.Parse(await http.GetByteArrayAsync(mount + "/dispatch/get_login_url_list"));
                    var list = login.RootElement.GetProperty("LoginUrlList");
                    check(list.GetArrayLength() == (fixture.Item1 == Tap ? 1 : 0), label + mount + " login list");
                    if (list.GetArrayLength() != 0) check(list[0].GetProperty("loginUrl").GetString() == dispatch.BaseUrl, "TapTap login origin");
                    using var request = new HttpRequestMessage(HttpMethod.Post, mount + "/dispatch/client_hot_update");
                    request.Headers.Host = "untrusted.example:443";
                    using var hot = await http.SendAsync(request);
                    using var json = JsonDocument.Parse(await hot.Content.ReadAsByteArrayAsync());
                    var plan = json.RootElement;
                    check(plan.GetProperty("ssAppId").GetString() == "" && plan.GetProperty("ssServerUrl").GetString() == "", label + " CN service fields");
                    check(plan.GetProperty("serverTime").GetInt64() > 0 && !plan.GetProperty("open_gm").GetBoolean() && !plan.GetProperty("open_cs").GetBoolean(), label + " time and service policy");
                    check(plan.GetProperty("hotOssUrl").GetString() == dispatch.BaseUrl + "/Resources" && plan.GetProperty("currentVersion").GetString() == dispatch.CurrentVersion, label + " trusted resource origin");
                    using var region = JsonDocument.Parse(await http.GetByteArrayAsync(mount + "/dispatch/region_info"));
                    check(region.RootElement.GetProperty("gate_tcp_ip").GetString() == "127.0.0.1" && region.RootElement.GetProperty("gate_tcp_port").GetInt32() == 22102, label + " local gateway");
                    string resource = mount + "/Resources/" + fixture.Item1 + "/";
                    check((await http.GetByteArrayAsync(resource + data.Digest + ".bundle")).SequenceEqual(data.Bundle), label + " local allowlist");
                    check(await http.GetStringAsync(resource + Prefix + ".version") == fixture.Item2, label + " selected version");
                    check((await http.GetAsync(resource + "unknown.bundle")).StatusCode == HttpStatusCode.NotFound, label + " unlisted resource rejected");
                }
                Reject(home, null, check, "public constructor rejects synthetic manifest SHA even with matching MD5");
                Reject(home, data.Identity with { BundleCount = 2 }, check, "wrong bundle count rejected");
                File.WriteAllText(Path.ChangeExtension(data.VersionPath, null) + "_" + fixture.Item2 + ".hash", "bad");
                Reject(home, data.Identity, check, "manifest MD5 rejected");
            }
            foreach (var fixture in new[] { (Steam, Steam), (Tap, "2026-11-25-19-54-31"), (Bili, "2026-11-25-19-54-41"), (Tap, "3000-01-01-00-00-00"), ("2026-10-21-14-05-51", "2026-11-25-19-54-41") })
            {
                string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
                var data = Create(home, fixture.Item1, fixture.Item2);
                Reject(home, data.Identity, check, "unsupported/cross-channel/calendar edition rejected " + fixture);
            }
            foreach (string mode in new[] { "missing-base", "bad-base", "missing-bundle", "missing-version" })
            {
                string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
                var data = Create(home, Tap, "2026-11-25-19-54-41");
                string basePath = Path.Combine(home, "launcher_Data", "StreamingAssets", "yoo", "DefaultPackage", Prefix + "_" + Tap + ".bytes");
                if (mode == "missing-base") File.Delete(basePath);
                if (mode == "bad-base") File.AppendAllText(basePath, "changed");
                if (mode == "missing-bundle") File.Delete(data.BundlePath);
                if (mode == "missing-version") File.Delete(data.VersionPath);
                Reject(home, data.Identity, check, "no guessing or downloading " + mode);
            }
        }
        finally { Directory.Delete(root, true); }
    }
    private static void Reject(string home, OFSFDispatch.ResourceIdentity? identity, Action<bool, string> check, string label)
    {
        try { using var ignored = new OFSFDispatch(home, 22102, identity); check(false, label); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { check(true, label); }
    }
    private static (byte[] Bundle, string Digest, string BundlePath, string VersionPath, OFSFDispatch.ResourceIdentity Identity) Create(string home, string build, string patch)
    {
        string package = Path.Combine(home, "launcher_Data", "yoo", "DefaultPackage");
        string manifests = Path.Combine(package, "ManifestFiles");
        Directory.CreateDirectory(manifests);
        File.WriteAllText(Path.Combine(home, "version"), build);
        string versionPath = Path.Combine(manifests, Prefix + ".version");
        File.WriteAllText(versionPath, patch);
        byte[] bundle = Encoding.ASCII.GetBytes("synthetic channel bundle only");
        string digest = Convert.ToHexString(MD5.HashData(bundle)).ToLowerInvariant();
        byte[] manifest = Encoding.ASCII.GetBytes(".bundleAAAA\x20\x00" + digest + "\x08\x00" + "12345678").Concat(BitConverter.GetBytes((long)bundle.Length)).ToArray();
        Manifest(manifests, patch, manifest);
        string bundlePath = Path.Combine(package, "CacheFiles", digest[..2], digest, "__data");
        Directory.CreateDirectory(Path.GetDirectoryName(bundlePath)!);
        File.WriteAllBytes(bundlePath, bundle);
        return (bundle, digest, bundlePath, versionPath, Identity(home, manifest, 1));
    }
}
