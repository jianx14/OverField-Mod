using OverField.PrivateServer;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

int checks = 0;
void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }
string zeros = new('0', 64);
foreach (string input in new[] { "https://example.org", "https://example.org/", "https://127.0.0.1:18443", "https://[::1]:18443", "HTTPS://Example.Org:443/" })
{
    var endpoint = OFSFEndpoint.Parse(input);
    Check(endpoint.Origin.Scheme == "https" && endpoint.Pin == null, "origin: " + input);
    Check(OFSFEndpoint.Parse(endpoint.ToString()).ToString() == endpoint.ToString(), "roundtrip");
}
foreach (string input in new[] { "", "http://host:18443", "host:18443", "https://user@host", "https://host?", "https://host#", "https://host/path", "https://host/../", "https://host/%2e", "https://host\\x", " https://host", "https://host ", "https://host:0", "https://host:65536", "https://host:", "https://host/#OFSF=" + zeros, "https://host#ofsf=" + zeros + "&x=1", "https://host#ofsf=" + new string('a', 63), "https://host#ofsf=" + new string('g', 64), "https://host#ofsf=" + zeros + "#ofsf=" + zeros })
    Check(!OFSFEndpoint.TryParse(input, out _), "rejected: " + input);
using var rsa = RSA.Create(2048);
var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("localhost"); request.CertificateExtensions.Add(san.Build());
var now = DateTimeOffset.UtcNow;
using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
string derPin = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
string spkiPin = Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
var pinned = OFSFEndpoint.Parse("https://localhost:18443/#ofsf=" + derPin.ToUpperInvariant());
Check(pinned.Pin == derPin, "pin lowercased");
Check(pinned.ToString() == "https://localhost:18443#ofsf=" + derPin, "complete invitation retained");
Check(pinned.Origin.Fragment == "", "transport has no fragment");
Check(pinned.Identity == OFSFEndpoint.Parse("https://127.0.0.1:18444#ofsf=" + derPin).Identity, "same pin trust identity");
Check(OFSFEndpoint.Parse("https://localhost:18444").Identity != OFSFEndpoint.Parse("https://localhost:18443").Identity, "PKI origin identity isolated");
Check(pinned.ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateChainErrors), "exact DER anchor");
Check(!OFSFEndpoint.Parse("https://localhost#ofsf=" + spkiPin).ValidateCertificate(certificate, SslPolicyErrors.None), "SPKI is not DER");
Check(!OFSFEndpoint.Parse("https://localhost#ofsf=" + zeros).ValidateCertificate(certificate, SslPolicyErrors.None), "mismatch rejects even PKI success");
Check(!pinned.ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateNameMismatch), "pin keeps hostname");
Check(!pinned.ValidateCertificate(null, SslPolicyErrors.None), "null rejects");
Check(!pinned.ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateNotAvailable), "missing error rejects");
Check(!pinned.ValidateCertificateAt(certificate, SslPolicyErrors.None, now.AddDays(-1)), "not yet valid");
Check(!pinned.ValidateCertificateAt(certificate, SslPolicyErrors.None, now.AddDays(1)), "expired");
var pki = OFSFEndpoint.Parse("https://localhost");
Check(pki.ValidateCertificate(certificate, SslPolicyErrors.None), "PKI callback success");
Check(!pki.ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateChainErrors), "PKI never accepts untrusted chain");
Check(!pki.ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateNameMismatch), "PKI hostname");
Console.WriteLine($"PASS {checks} endpoint parsing, DER pin, PKI, identity and validity checks (no remote authentication/game)");
