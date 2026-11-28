using System.Text;
using BilibiliScreenModule;

int checks = 0;
void Check(bool condition, string label)
{
    checks++;
    if (!condition) throw new Exception("Failed check: " + label); // Labels never contain input.
}
void Accept(string input, string expected)
{
    Check(LocalBilibiliAuth.TryParse(input, out var actual) && actual == expected, "valid input parsed");
}
void Reject(string? input)
{
    Check(!LocalBilibiliAuth.TryParse(input, out var actual) && actual == null, "invalid input rejected without returning secret");
}
const string secret = "test-private-marker%2C123%2Cabc";
Accept(secret, secret);
Accept("  " + secret + "  ", secret);
Accept("SESSDATA=" + secret, secret);
Accept("foo=discard; SESSDATA=" + secret + "; bar=discard;", secret);
Accept("SESSDATA=abc==", "abc==");
Accept(new string('a', LocalBilibiliAuth.MaxSessionLength), new string('a', LocalBilibiliAuth.MaxSessionLength));
Reject(null); Reject(""); Reject(" "); Reject("SESSDATA=");
Reject("SESSDATA=one; SESSDATA=two"); Reject("sessdata=abc");
Reject("other=abc; foo=bar"); Reject("abc; injected=secret");
Reject("SESSDATA=abc; malformed"); Reject("SESSDATA=\"abc\"");
Reject("SESSDATA=abc def"); Reject("SESSDATA=abc,def"); Reject("SESSDATA=abc\\def");
Reject("SESSDATA=" + new string('x', LocalBilibiliAuth.MaxSessionLength + 1));
Reject(new string('x', LocalBilibiliAuth.MaxFileBytes + 1));
Reject("SESSDATA=你好"); Reject("SESSDATA=abc\u007f");
for (int i = 0; i < 32; i++) Reject("SESSDATA=" + secret + (char)i + "injection");

string root = Path.Combine(AppContext.BaseDirectory, "BilibiliAuthVerification-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
string directory = Path.Combine(root, "UserData", "BilibiliScreen");
string path = Path.Combine(directory, "session.txt");
var output = new StringWriter();
var error = new StringWriter();
TextWriter originalOutput = Console.Out, originalError = Console.Error;
try
{
    Console.SetOut(output); Console.SetError(error);
    string originalCwd = Environment.CurrentDirectory;
    string disabledCwd = Path.Combine(root, "disabled-cwd");
    Directory.CreateDirectory(disabledCwd);
    string?[] invalidRoots = new string?[]
    {
        null, "", " ", "\t\r\n", ".", "child", "child/..", "../disabled-cwd",
        "https://invalid.example/root", Path.Combine(disabledCwd, "bad\0root")
    };
    if (OperatingSystem.IsWindows())
        invalidRoots = invalidRoots.Concat(new[]
        {
            @"C:", @"C:relative", @"\relative", @"/relative",
            Path.Combine(disabledCwd, "bad<root"), Path.Combine(disabledCwd, "bad>root"),
            Path.Combine(disabledCwd, "bad\"root"), Path.Combine(disabledCwd, "bad|root"),
            Path.Combine(disabledCwd, "bad*root"), Path.Combine(disabledCwd, "bad?root"),
            Path.Combine(disabledCwd, "bad:root")
        }).ToArray();
    try
    {
        Environment.CurrentDirectory = disabledCwd;
        string missingRoot = Path.Combine(disabledCwd, "missing-root");
        Check(BilibiliPaths.ResolveRoot() == null, "no root candidates returns unavailable");
        Check(BilibiliPaths.ResolveRoot(() => null, () => "", () => "  ", () => ".", () => "child", () => missingRoot,
            () => Path.Combine(disabledCwd, "bad\0root"), () => throw new InvalidOperationException()) == null,
            "all unavailable root candidates return null without cwd fallback");
        Check(BilibiliPaths.ResolveRoot(() => throw new TypeInitializationException("fixture", new InvalidOperationException()),
            () => throw new MissingMemberException(), () => null, () => "", () => "child", () => missingRoot,
            () => disabledCwd) == Path.GetFullPath(disabledCwd), "root resolver skips bad candidates and getter failures");
        Check(BilibiliPaths.ResolveRoot(() => disabledCwd, () => throw new Exception("Must not evaluate later candidates")) == disabledCwd,
            "root resolver preserves first valid candidate priority");
        BilibiliPaths.Configure(() => null, () => ".");
        Check(BilibiliPaths.Root == null && BilibiliPaths.DataDirectory == null, "configure unavailable root disables data directory");
        var unavailableAuth = new LocalBilibiliAuth(BilibiliPaths.Root);
        Check(!unavailableAuth.Reload() && unavailableAuth.Current == null, "resolver null integrates with disabled authorization");
        unavailableAuth.Forget();
        Check(unavailableAuth.Status.Contains("不可用"), "resolver null forget remains unavailable");
        BilibiliPaths.Configure(() => disabledCwd);
        Check(BilibiliPaths.Root == disabledCwd && BilibiliPaths.DataDirectory == Path.Combine(disabledCwd, "UserData", "BilibiliScreen"),
            "configure valid root provides fixed data directory");
        void VerifyDisabledRoots()
        {
            int rootCase = 0;
            foreach (string? invalidRoot in invalidRoots)
            {
                var disabled = new LocalBilibiliAuth(invalidRoot);
                Check(disabled.Current == null && !disabled.HasSession && disabled.Status.Contains("不可用"), "invalid root case " + rootCase++ + " starts disabled");
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    Check(!disabled.Reload() && disabled.Current == null && !disabled.HasSession, "disabled reload fails safely");
                    Check(disabled.Status.Contains("不可用"), "disabled reload explains unavailable root");
                    disabled.Forget();
                    Check(disabled.Current == null && !disabled.HasSession, "disabled forget clears memory safely");
                    Check(disabled.Status.Contains("不可用") && disabled.Status.Contains("内存"), "disabled forget explains memory-only result");
                }
            }
        }
        VerifyDisabledRoots();
        Check(!Directory.EnumerateFileSystemEntries(disabledCwd).Any(), "disabled operations create nothing in empty cwd");
        string decoy = Path.Combine(disabledCwd, "UserData", "BilibiliScreen", "session.txt");
        string childDecoy = Path.Combine(disabledCwd, "child", "UserData", "BilibiliScreen", "session.txt");
        foreach (string decoyPath in new[] { decoy, childDecoy })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(decoyPath)!);
            File.WriteAllText(decoyPath, secret, new UTF8Encoding(false));
        }
        var entriesBefore = Directory.GetFileSystemEntries(disabledCwd, "*", SearchOption.AllDirectories).OrderBy(p => p).ToArray();
        var contentsBefore = new[] { decoy, childDecoy }.Select(p => File.ReadAllBytes(p)).ToArray();
        var writesBefore = new[] { decoy, childDecoy }.Select(File.GetLastWriteTimeUtc).ToArray();
        // Exclusive handles make accidental reads/deletes fail as well; the unavailable status
        // assertions above distinguish the disabled guard from a caught filesystem exception.
        using (var first = new FileStream(decoy, FileMode.Open, FileAccess.Read, FileShare.None))
        using (var second = new FileStream(childDecoy, FileMode.Open, FileAccess.Read, FileShare.None))
            VerifyDisabledRoots();
        Check(entriesBefore.SequenceEqual(Directory.GetFileSystemEntries(disabledCwd, "*", SearchOption.AllDirectories).OrderBy(p => p)), "disabled operations preserve cwd entries");
        int decoyIndex = 0;
        foreach (string decoyPath in new[] { decoy, childDecoy })
        {
            Check(File.ReadAllBytes(decoyPath).SequenceEqual(contentsBefore[decoyIndex]), "disabled operations preserve cwd contents");
            Check(File.GetLastWriteTimeUtc(decoyPath) == writesBefore[decoyIndex++], "disabled operations preserve cwd write timestamps");
        }
        Check(Environment.CurrentDirectory == disabledCwd, "disabled operations preserve cwd");
    }
    finally { Environment.CurrentDirectory = originalCwd; }
    var auth = new LocalBilibiliAuth(root);
    Check(!auth.HasSession && auth.Current == null, "initially empty");
    Check(!auth.Reload(), "missing file fails without exception");
    auth.Forget(); Check(!auth.HasSession, "forget absent file succeeds");
    Directory.CreateDirectory(directory);
    File.WriteAllText(path, "SESSDATA=" + secret + "; unrelated=discard", new UTF8Encoding(false));
    Check(auth.Reload() && auth.HasSession && auth.Current == secret, "fixed local file loads");
    Check(File.Exists(path), "reload never automatically deletes plaintext");
    Check(!File.Exists(Path.Combine(directory, "session.dat")), "no second persistent secret");
    Check(!auth.Status.Contains(secret) && !auth.ToString()!.Contains(secret), "safe diagnostics");
    File.WriteAllText(path, "SESSDATA=" + secret + "\r\nX-Injected: yes", new UTF8Encoding(false));
    Check(!auth.Reload() && !auth.HasSession && auth.Current == null, "failed reload clears old credential");
    Check(!auth.Status.Contains(secret), "failure diagnostics redact credential");
    File.WriteAllBytes(path, new byte[] { 0xef, 0xbb, 0xbf, 65 });
    Check(!auth.Reload(), "non ASCII BOM rejected");
    File.WriteAllText(path, new string('x', LocalBilibiliAuth.MaxFileBytes + 1));
    Check(!auth.Reload(), "oversize local file rejected");
    File.WriteAllText(path, secret, new UTF8Encoding(false));
    Check(auth.Reload(), "can reimport");
    string unrelated = Path.Combine(directory, "keep.txt");
    File.WriteAllText(unrelated, "unrelated");
    auth.Forget();
    Check(!auth.HasSession && auth.Current == null && !File.Exists(path), "explicit forget removes fixed plaintext and memory");
    Check(File.ReadAllText(unrelated) == "unrelated", "forget preserves unrelated files");
    Check(!new LocalBilibiliAuth(root).Reload(), "forgotten credential cannot return after reload");
    // Directory links work without developer mode on non-Windows; Windows junction fixture below.
    string external = Path.Combine(root, "external");
    Directory.CreateDirectory(external);
    string externalSecret = Path.Combine(external, "session.txt");
    File.WriteAllText(externalSecret, secret, new UTF8Encoding(false));
    Directory.Delete(directory, true); // Verified literal fixture path below our freshly-created root.
    if (OperatingSystem.IsWindows())
    {
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("/c"); start.ArgumentList.Add("mklink"); start.ArgumentList.Add("/J");
        start.ArgumentList.Add(directory); start.ArgumentList.Add(external);
        start.RedirectStandardOutput = true; start.RedirectStandardError = true;
        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardOutput.ReadToEnd(); process.StandardError.ReadToEnd(); process.WaitForExit();
        Check(process.ExitCode == 0, "junction fixture created");
    }
    else Directory.CreateSymbolicLink(directory, external);
    Check(!auth.Reload(), "redirected directory import rejected");
    auth.Forget();
    Check(File.Exists(externalSecret) && auth.Status.Contains("拒绝删除"), "forget refuses redirected directory and preserves target");
    Directory.Delete(directory); // Remove the link itself only, not its target.
    Check(output.ToString().Length == 0 && error.ToString().Length == 0, "no stdout or stderr credential logging");
}
finally
{
    Console.SetOut(originalOutput); Console.SetError(originalError);
    // Never recursively clean an unexpected path, and never traverse a remaining junction.
    if (Path.GetFileName(root).StartsWith("BilibiliAuthVerification-", StringComparison.Ordinal))
    {
        if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) Directory.Delete(directory);
        Directory.Delete(root, true);
    }
}
Console.WriteLine($"PASS: {checks} local authorization checks; no network, Unity, NuGet or real credentials.");
