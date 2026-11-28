using System.Diagnostics;
using System.Reflection;
using OverField.PrivateServer;
using UnityEngine;

internal static class Program
{
    private static int _assertions;
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a4ZsAAAAASUVORK5CYII=");
    private static void Main()
    {
        var tests = new (string, Action)[]
        {
            ("Default login, endpoint disclosure, and cancel without network", DefaultAndCancel),
            ("Registration validates missing fields, mismatch, captcha and answer locally", RegistrationValidation),
            ("Pending challenge disables edits, mode, submit, refresh and cancel", PendingChallenge),
            ("Login permits no captcha, pending prevents duplicates, success clears secrets", LoginSuccess),
            ("Confirmed remote registration/save failure blocks retry and retains credentials", ConfirmedFailure),
            ("Untyped errors redacted on login, registration and captcha; safe errors displayed", ErrorSafety),
            ("Mode and username changes invalidate captcha and release texture", ChallengeInvalidation),
            ("Login captcha retry passes exact identity and answer", LoginCaptchaRetry),
            ("Malformed/oversized PNG rejected before Unity decode", InvalidImages),
            ("Dispose clears secrets; off-thread disposal defers Unity cleanup to Tick", DisposeAndThreading),
        };
        foreach (var (name, test) in tests)
        {
            UnityProbe.Reset();
            test();
            Console.WriteLine("PASS " + name);
        }
        Console.WriteLine($"PASS {tests.Length} UI state scenarios; {_assertions} assertions; linked production overlay and exception contract. No renderer, files, transport instances or remote calls.");
    }

    private sealed class Harness : IDisposable
    {
        public readonly OFSFRegistrationUI UI;
        public int Challenges, Registers, Logins;
        public bool ChallengeRegistering;
        public int NetworkThread;
        public (string Username, string Password, string Id, string Answer) Last;
        public Func<Task<(string Id, byte[] Image)>> ChallengeResult = () => Task.FromResult(("captcha-1", Png));
        public Func<Task> RegisterResult = () => Task.CompletedTask;
        public Func<Task> LoginResult = () => Task.CompletedTask;
        public Harness()
        {
            UI = new OFSFRegistrationUI("https://hidden:secret@example.test:8443/path?token=secret",
                (name, registering) =>
                {
                    NetworkThread = Environment.CurrentManagedThreadId;
                    ChallengeRegistering = registering;
                    Interlocked.Increment(ref Challenges);
                    return ChallengeResult();
                },
                (u, p, id, a) =>
                {
                    NetworkThread = Environment.CurrentManagedThreadId;
                    Last = (u, p, id, a); Interlocked.Increment(ref Registers); return RegisterResult();
                },
                (u, p, id, a) =>
                {
                    NetworkThread = Environment.CurrentManagedThreadId;
                    Last = (u, p, id, a); Interlocked.Increment(ref Logins); return LoginResult();
                });
        }
        public void Frame(string? click = null, params (string Name, string Value)[] inputs)
        { GUI.Begin(click, inputs); UI.OnGUI(); Check(GUI.enabled, "GUI enabled restored"); }
        public void Credentials(bool register = false)
        {
            if (register) Frame("注册新账号");
            Frame(null, ("用户名", "alice"), ("密码", "my-password"), ("确认密码", "my-password"));
        }
        public void Captcha()
        {
            Frame("获取验证码");
            Wait(() => Volatile.Read(ref Challenges) == 1, "challenge starts");
            Poll(() => UnityProbe.Decoded == 1, UI);
            Frame(null, ("验证码", "1234"));
        }
        public void Dispose() => UI.Dispose();
    }

    private static void DefaultAndCancel()
    {
        using var h = new Harness(); h.Frame();
        Check(GUI.Buttons.ContainsKey("● 登录已有账号"), "default login tab");
        Check(!GUI.Fields.ContainsKey("确认密码"), "login has no confirmation");
        Check(GUI.Labels.Any(s => s.Contains("https://example.test:8443")), "origin shown");
        Check(!GUI.Labels.Any(s => s.Contains("secret") || s.Contains("hidden")), "endpoint credentials hidden");
        Check(GUI.Labels.Any(s => s.Contains("明文") && s.Contains("ofsf-account.json")), "plaintext disclosure");
        Check(h.Challenges + h.Registers + h.Logins == 0, "no automatic requests");
        h.Frame("取消"); Check(h.UI.Cancelled && !h.UI.Completed, "cancel state");
        h.Frame("登录并保存账号"); Check(h.Logins + h.Registers == 0, "closed UI cannot submit");
    }

    private static void RegistrationValidation()
    {
        using var h = new Harness(); h.Frame("注册新账号"); h.Frame("注册并保存账号");
        Contains("请输入用户名和密码");
        h.Frame(null, ("用户名", "alice"), ("密码", "one"), ("确认密码", "two"));
        h.Frame("注册并保存账号"); Contains("不一致");
        h.Frame(null, ("密码", "my-password"), ("确认密码", "my-password"));
        h.Frame("注册并保存账号"); Contains("获取验证码");
        Check(h.Registers + h.Logins + h.Challenges == 0, "validation is local");
        h.Frame("获取验证码"); Poll(() => UnityProbe.Decoded == 1, h.UI);
        h.Frame("注册并保存账号"); Contains("请输入验证码");
        Check(h.Registers == 0 && h.ChallengeRegistering, "registration challenge and answer required");
        h.Frame(null, ("验证码", "1234")); h.Frame("注册并保存账号");
        Poll(() => h.UI.Completed, h.UI);
        Check(h.Registers == 1 && h.Logins == 0, "explicit registration only");
        Check(h.Last == ("alice", "my-password", "captcha-1", "1234"), "registration captures exact input");
    }

    private static void PendingChallenge()
    {
        var gate = new TaskCompletionSource<(string, byte[])>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var h = new Harness { ChallengeResult = () => gate.Task };
        h.Credentials(); h.Frame("获取验证码");
        Wait(() => Volatile.Read(ref h.Challenges) == 1, "challenge worker starts");
        Check(h.NetworkThread != UnityProbe.ThreadId, "network runs off Unity thread");
        Check(UnityProbe.Created == 0, "no texture work before Tick");
        h.Frame("获取验证码", ("用户名", "changed"));
        Check(GUI.Fields["用户名"] == "alice", "pending fields immutable");
        Check(GUI.Buttons.Values.All(v => !v), "all interactions disabled pending");
        h.Frame("注册新账号"); h.Frame("登录并保存账号"); h.Frame("取消");
        Check(h.Challenges == 1 && h.Logins + h.Registers == 0 && !h.UI.Cancelled, "pending blocks duplicate/cancel/mode");
        gate.SetResult(("captcha-1", Png));
        Poll(() => UnityProbe.Decoded == 1, h.UI);
        h.Frame(); Check(GUI.Draws == 1 && GUI.Buttons["登录并保存账号"], "Tick creates texture and reenables controls");
        Check(!h.ChallengeRegistering, "login challenge mode retained");
    }

    private static void LoginSuccess()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var h = new Harness { LoginResult = () => gate.Task };
        h.Credentials(); h.Frame("登录并保存账号");
        Wait(() => Volatile.Read(ref h.Logins) == 1, "login starts");
        Check(h.Last == ("alice", "my-password", "", ""), "no captcha required for initial login");
        h.Frame("登录并保存账号"); h.Frame("获取验证码"); h.Frame("注册新账号");
        Check(h.Logins == 1 && h.Registers + h.Challenges == 0, "pending duplicate blocked");
        gate.SetResult();
        Wait(() => ((Task)typeof(OFSFRegistrationUI).GetField("_accountTask", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(h.UI)!).IsCompleted,
            "worker finishes without Unity polling");
        Check(!h.UI.Completed && Secret(h.UI, "_password") == "my-password", "worker completion alone cannot mutate UI state");
        h.UI.Tick(); Check(h.UI.Completed, "main-thread Tick publishes account completion");
        h.Frame(); Check(GUI.Fields["密码"] == "", "success clears password");
        Contains("账号已保存");
        Check(!GUI.Buttons["登录并保存账号"] && h.Logins == 1, "no automatic follow-up login");
        h.Frame("关闭"); Check(h.UI.Completed && !h.UI.Cancelled, "success close state");
    }

    private static void ConfirmedFailure()
    {
        using var h = new Harness { RegisterResult = () => Task.FromException(new OFSFRegistrationException("SAFE_SAVE_FAILURE", confirmed: true)) };
        h.Credentials(true); h.Captcha(); h.Frame("注册并保存账号");
        Poll(() => h.UI.RegistrationConfirmed, h.UI); h.Frame();
        Check(!h.UI.Completed && GUI.Fields["密码"] == "my-password", "confirmed failure retains password");
        Check(GUI.Fields["确认密码"] == "my-password", "confirmation retained");
        Contains("不要再次注册"); Contains("ofsf-account.json"); Contains("SAFE_SAVE_FAILURE");
        h.Frame("注册并保存账号"); h.Frame("刷新验证码"); h.Frame("获取验证码"); h.Frame("登录已有账号");
        Check(h.Registers == 1 && h.Challenges == 1 && h.Logins == 0, "confirmed failure blocks all further network");
        Check(!GUI.Buttons["注册并保存账号"], "confirmed retry visibly disabled");
        h.UI.Dispose(); Check(Secret(h.UI, "_password") == "" && Secret(h.UI, "_confirm") == "", "dispose clears retained credentials");
    }

    private static void ErrorSafety()
    {
        foreach (var path in new[] { "login", "register", "challenge" })
        {
            UnityProbe.Reset();
            using var h = new Harness(); h.Credentials(path == "register");
            const string secret = "PASSWORD_REMOTE_BODY_TOKEN";
            if (path == "challenge")
            {
                h.ChallengeResult = () => Task.FromException<(string, byte[])>(new Exception(secret));
                h.Frame("获取验证码");
            }
            else
            {
                if (path == "register") h.Captcha();
                if (path == "register") h.RegisterResult = () => Task.FromException(new Exception(secret));
                else h.LoginResult = () => Task.FromException(new Exception(secret));
                h.Frame(path == "register" ? "注册并保存账号" : "登录并保存账号");
            }
            Poll(() => Secret(h.UI, "_status").Contains("日志"), h.UI); h.Frame();
            Check(!GUI.Labels.Any(s => s.Contains(secret)), path + " exception text redacted");
            Check(GUI.Fields["密码"] == "my-password", path + " failure preserves password");
        }
        using var safe = new Harness { LoginResult = () => Task.FromException(new OFSFRegistrationException("SAFE_CAPTCHA_REQUIRED", captchaRequired: true)) };
        safe.Credentials(); safe.Frame("登录并保存账号"); Poll(() => Secret(safe.UI, "_status") == "SAFE_CAPTCHA_REQUIRED", safe.UI);
        safe.Frame(); Contains("SAFE_CAPTCHA_REQUIRED"); Check(GUI.Buttons["获取验证码"], "safe failure permits fresh challenge");
    }

    private static void ChallengeInvalidation()
    {
        using var h = new Harness(); h.Credentials(); h.Captcha();
        h.Frame("注册新账号");
        Check(UnityProbe.Destroyed == 1 && GUI.Draws == 0 && GUI.Fields["验证码"] == "", "mode switch clears and destroys old captcha");
        h.Frame(null, ("确认密码", "my-password")); h.Frame("注册并保存账号");
        Check(h.Registers == 0, "login captcha cannot authorize registration");
        h.Frame("获取验证码"); Poll(() => UnityProbe.Decoded == 2, h.UI);
        h.Frame(null, ("用户名", "bob"));
        Check(UnityProbe.Destroyed == 2 && GUI.Draws == 0, "username change destroys challenge");
        h.Frame("注册并保存账号"); Check(h.Registers == 0, "other username cannot reuse challenge");
    }

    private static void LoginCaptchaRetry()
    {
        using var h = new Harness { LoginResult = () => Task.FromException(new OFSFRegistrationException("NEEDS_CAPTCHA", captchaRequired: true)) };
        h.Credentials(); h.Frame("登录并保存账号"); Poll(() => Secret(h.UI, "_status") == "NEEDS_CAPTCHA", h.UI);
        h.Captcha(); h.LoginResult = () => Task.CompletedTask;
        h.Frame("登录并保存账号"); Poll(() => h.UI.Completed, h.UI);
        Check(h.Logins == 2 && h.Last == ("alice", "my-password", "captcha-1", "1234"), "captcha retry arguments exact");
        Check(!h.ChallengeRegistering && UnityProbe.Destroyed == 1, "login challenge cleared after success");
    }

    private static void InvalidImages()
    {
        foreach (var image in new[] { new byte[24], new byte[2 * 1024 * 1024 + 1], Png.Select((b, i) => i == 16 ? (byte)255 : b).ToArray() })
        {
            using var h = new Harness { ChallengeResult = () => Task.FromResult(("bad", image)) };
            h.Credentials(); h.Frame("获取验证码"); Poll(() => Secret(h.UI, "_status").Contains("无法加载"), h.UI);
            Check(UnityProbe.Created == 0 && UnityProbe.Decoded == 0, "invalid image rejected before native decode");
        }
    }

    private static void DisposeAndThreading()
    {
        using var h = new Harness(); h.Credentials(true); h.Captcha();
        var wrongThreadRejected = Task.Run(() =>
        {
            try { h.UI.Tick(); return false; }
            catch (InvalidOperationException) { return true; }
        }).GetAwaiter().GetResult();
        Check(wrongThreadRejected, "Tick enforces creating thread");
        Task.Run(() => h.UI.Dispose()).GetAwaiter().GetResult();
        Check(UnityProbe.Destroyed == 0, "off-thread disposal performs no Unity work");
        Check(Secret(h.UI, "_password") == "" && Secret(h.UI, "_confirm") == "", "dispose clears credentials");
        h.UI.Tick(); Check(UnityProbe.Destroyed == 1, "next main-thread Tick releases texture");
        h.UI.Tick(); h.UI.Dispose(); Check(UnityProbe.Destroyed == 1, "cleanup idempotent");
    }

    private static string Secret(OFSFRegistrationUI ui, string name)
        => (string)typeof(OFSFRegistrationUI).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ui)!;
    private static void Contains(string value) => Check(GUI.Labels.Any(s => s.Contains(value)), "visible label contains " + value);
    private static void Poll(Func<bool> condition, OFSFRegistrationUI ui)
        => Wait(() => { ui.Tick(); return condition(); }, "main-thread state transition");
    private static void Wait(Func<bool> condition, string reason)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new Exception("Timeout: " + reason);
            Thread.Yield();
        }
    }
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception("FAIL " + message); _assertions++; }
}
