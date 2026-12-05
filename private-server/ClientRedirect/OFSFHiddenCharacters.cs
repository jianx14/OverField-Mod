using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OverField.PrivateServer;

// Immutable, build-time generated resources from the pinned r30 character restoration.
// Never writes to the installed game or accepts a downloaded resource pack.
internal sealed class OFSFHiddenCharacters
{
    internal string Build { get; }
    internal string BaseVersion { get; }
    internal string Version { get; }
    internal string BaseManifestSha256 { get; }
    internal string BaseConfigMd5 { get; }
    internal IReadOnlyDictionary<string, byte[]> Public { get; }
    internal IReadOnlyDictionary<string, byte[]> Baseline { get; }
    private static readonly Lazy<OFSFHiddenCharacters> Pack = new(() =>
    {
        using var input = typeof(OFSFHiddenCharacters).Assembly.GetManifestResourceStream("OFSF.HiddenCharacters.zip")
            ?? throw new InvalidDataException("Hidden character resource pack is missing.");
        return new OFSFHiddenCharacters(input);
    });
    internal static OFSFHiddenCharacters? For(string build, string activeVersion)
    {
        var pack = Pack.Value;
        return build == pack.Build && (activeVersion == pack.BaseVersion || activeVersion == pack.Version) ? pack : null;
    }
    internal OFSFHiddenCharacters(Stream input)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 64) throw new InvalidDataException("Oversized hidden character resource pack.");
        byte[] Read(string name, int limit)
        {
            var matches = zip.Entries.Where(e => e.FullName == name).ToArray();
            if (matches.Length != 1 || matches[0].Length < 1 || matches[0].Length > limit)
                throw new InvalidDataException("Invalid hidden character resource entry.");
            using var source = matches[0].Open();
            using var result = new MemoryStream();
            source.CopyTo(result);
            if (result.Length != matches[0].Length) throw new InvalidDataException("Truncated hidden character resource entry.");
            return result.ToArray();
        }
        using var metadata = JsonDocument.Parse(Read("metadata.json", 65536));
        var root = metadata.RootElement;
        string Text(string field) => root.GetProperty(field).GetString() ?? throw new InvalidDataException("Invalid hidden character metadata.");
        if (root.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("Unknown hidden character resource schema.");
        Build = Text("build"); BaseVersion = Text("baseVersion"); Version = Text("version");
        BaseManifestSha256 = Text("baseManifestSha256"); BaseConfigMd5 = Text("baseConfigMd5");
        if (!Regex.IsMatch(Version, @"\A(?:50[0-9]{2}|51[0-2][0-9]|513[0-6])(?:-[0-9]{2}){5}\z") || Version == BaseVersion)
            throw new InvalidDataException("Hidden characters require the upstream private resource version namespace.");
        var published = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var baseline = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var file in root.GetProperty("files").EnumerateArray())
        {
            string name = file.GetProperty("name").GetString()!;
            if (!Regex.IsMatch(name, @"\A(?:public|baseline)/(?:[a-f0-9]{32}\.bundle|PackageManifest_DefaultPackage(?:_[0-9]{4}(?:-[0-9]{2}){5}\.(?:bytes|hash)|\.version))\z"))
                throw new InvalidDataException("Invalid hidden character resource name.");
            var bytes = Read(name, 32 * 1024 * 1024);
            total += bytes.Length;
            if (total > 96 * 1024 * 1024 || bytes.Length != file.GetProperty("size").GetInt32() ||
                !Convert.ToHexString(SHA256.HashData(bytes)).Equals(file.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Hidden character resource integrity check failed.");
            var target = name.StartsWith("public/", StringComparison.Ordinal) ? published : baseline;
            if (!target.TryAdd(name[(name.IndexOf('/') + 1)..], bytes)) throw new InvalidDataException("Duplicate hidden character resource.");
        }
        const string prefix = "PackageManifest_DefaultPackage";
        if (Encoding.ASCII.GetString(published[prefix + ".version"]).Trim() != Version ||
            !Convert.ToHexString(SHA256.HashData(baseline[prefix + "_" + BaseVersion + ".bytes"])).Equals(BaseManifestSha256, StringComparison.OrdinalIgnoreCase) ||
            !Convert.ToHexString(MD5.HashData(baseline[BaseConfigMd5 + ".bundle"])).Equals(BaseConfigMd5, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Hidden character baseline identity mismatch.");
        foreach (var item in published.Where(p => p.Key.EndsWith(".bundle", StringComparison.Ordinal)))
            if (!Convert.ToHexString(MD5.HashData(item.Value)).Equals(item.Key[..32], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Hidden character bundle identity mismatch.");
        Public = published; Baseline = baseline;
    }
}
