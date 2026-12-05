using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace OverField.PrivateServer;

/// <summary>An HTTPS origin with an optional OF_SF leaf-certificate DER SHA-256 invitation.</summary>
/// <remarks>Verified against launcher v1.1.12-r30 (c6aadb39) and bundled server 3dc48e5.
/// A pin is trust material, not proof that different servers share an account database.
/// Callers must also verify the public region's realm_id before binding mirrors.</remarks>
public sealed class OFSFEndpoint
{
    public Uri Origin { get; }
    public string? Pin { get; }
    /// <summary>Stable transport trust identity. A shared pin may bind explicitly verified mirrors.</summary>
    public string Identity => Pin == null ? Origin.GetLeftPart(UriPartial.Authority) : "ofsf:sha256:" + Pin;
    private readonly byte[]? pinBytes;

    private OFSFEndpoint(Uri origin, string? pin)
    {
        Origin = origin;
        Pin = pin;
        pinBytes = pin == null ? null : Convert.FromHexString(pin);
    }

    public static OFSFEndpoint Parse(string value)
    {
        if (!TryParse(value, out var endpoint))
            throw new ArgumentException("OF-SF endpoint must be an HTTPS origin with an optional #ofsf=<64 hex> invitation.", nameof(value));
        return endpoint!;
    }

    public static bool TryParse(string? value, out OFSFEndpoint? endpoint)
    {
        endpoint = null;
        if (string.IsNullOrEmpty(value) || value.Length > 1024) return false;
        // Reject Uri's permissive normalization of whitespace, backslashes, escaped paths,
        // empty queries/fragments and dot segments before constructing the canonical origin.
        foreach (char c in value)
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\' || c == '%') return false;
        var match = Regex.Match(value,
            @"\Ahttps://(?<authority>(?:[a-zA-Z0-9.-]+|\[[0-9a-fA-F:]+\])(?::[0-9]{1,5})?)/?(?:#ofsf=(?<pin>[0-9a-fA-F]{64}))?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        // The scheme is case-insensitive; the invitation marker is intentionally exact.
        int fragment = value.IndexOf('#');
        if (fragment >= 0 && !value.Substring(fragment).StartsWith("#ofsf=", StringComparison.Ordinal)) return false;
        string originText = "https://" + match.Groups["authority"].Value;
        if (!Uri.TryCreate(originText, UriKind.Absolute, out var origin) || origin.Port < 1 || origin.Port > 65535 ||
            origin.UserInfo.Length != 0 || origin.HostNameType == UriHostNameType.Unknown || origin.Host.Length == 0)
            return false;
        string? pin = match.Groups["pin"].Success ? match.Groups["pin"].Value.ToLowerInvariant() : null;
        endpoint = new OFSFEndpoint(origin, pin);
        return true;
    }

    /// <summary>Use on the TLS connection to Origin.DnsSafeHost, never on an unrelated connection.
    /// No pin uses ordinary strict PKI. An explicit pin trusts only the exact leaf DER,
    /// while retaining hostname and validity checks as the r30 Python TLS client does.</summary>
    public bool ValidateCertificate(X509Certificate? certificate, SslPolicyErrors errors)
        => ValidateCertificateAt(certificate, errors, DateTimeOffset.UtcNow);

    internal bool ValidateCertificateAt(X509Certificate? certificate, SslPolicyErrors errors, DateTimeOffset now)
    {
        if (certificate == null) return false;
        if (pinBytes == null) return errors == SslPolicyErrors.None;
        if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None) return false;
        try
        {
            using var leaf = new X509Certificate2(certificate);
            if (now.UtcDateTime < leaf.NotBefore.ToUniversalTime() || now.UtcDateTime > leaf.NotAfter.ToUniversalTime()) return false;
            return CryptographicOperations.FixedTimeEquals(pinBytes, SHA256.HashData(leaf.RawData));
        }
        catch (CryptographicException) { return false; }
    }

    public override string ToString() => Origin.GetLeftPart(UriPartial.Authority) + (Pin == null ? "" : "#ofsf=" + Pin);
}
