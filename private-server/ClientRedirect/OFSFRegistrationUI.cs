using UnityEngine;

namespace OverField.PrivateServer;

/// <summary>
/// The owner alone checks for a missing account file and decides when to open/reopen.
/// Construct and call Tick/OnGUI on the Unity thread. Delegates perform only managed
/// transport work, own their timeouts and atomic save policy, and never touch Unity.
/// This overlay never accesses files or initiates requests without a button click.
/// </summary>
internal sealed class OFSFRegistrationUI : IDisposable
{
    private readonly Func<string, bool, Task<(string Id, byte[] Image)>> _challenge;
    private readonly Func<string, string, string, string, Task> _register, _login;
    private readonly string _endpoint;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private string _username = "", _password = "", _confirm = "", _answer = "";
    private string _captchaId = "", _captchaUsername = "";
    private string _status = "请输入已有账号；没有账号时请选择“注册新账号”。";
    private Task<(string Id, byte[] Image)>? _challengeTask;
    private Task? _accountTask;
    private Texture2D? _image;
    private GUIStyle? _label;
    private bool _registering, _disposed;

    public bool Completed { get; private set; }
    public bool Cancelled { get; private set; }
    // Owner must retain this state across reopen: registration must never be repeated
    // after remote success merely because the local credential file could not be saved.
    public bool RegistrationConfirmed { get; private set; }
    private bool Pending => _challengeTask != null || _accountTask != null;
    private bool CanEdit => !Pending && !Completed && !RegistrationConfirmed && !_disposed;

    public OFSFRegistrationUI(string endpoint,
        Func<string, bool, Task<(string Id, byte[] Image)>> challenge,
        Func<string, string, string, string, Task> register,
        Func<string, string, string, string, Task> login)
    {
        _challenge = challenge ?? throw new ArgumentNullException(nameof(challenge));
        _register = register ?? throw new ArgumentNullException(nameof(register));
        _login = login ?? throw new ArgumentNullException(nameof(login));
        // Display only the origin, never userinfo, query strings, or server text.
        _endpoint = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            && (uri.Scheme == "https" || uri.Scheme == "http")
            ? new UriBuilder(uri.Scheme, uri.Host, uri.Port).Uri.GetLeftPart(UriPartial.Authority)
            : "已配置的 OFSF 服务器";
    }

    /// <summary>Polls completed tasks without waiting; all texture work stays here.</summary>
    public void Tick()
    {
        RequireMainThread();
        if (_disposed || Cancelled)
        {
            ReleaseImage();
            return;
        }
        if (_challengeTask is { IsCompleted: true } task)
        {
            _challengeTask = null;
            try
            {
                var result = task.GetAwaiter().GetResult(); // Already completed.
                if (string.IsNullOrWhiteSpace(result.Id) || result.Id.Length > 4096 || !ValidPng(result.Image))
                    throw new InvalidDataException();
                var image = new Texture2D(2, 2);
                try
                {
                    if (!ImageConversion.LoadImage(image, result.Image, true)) throw new InvalidDataException();
                    ReleaseImage();
                    _image = image;
                    _captchaId = result.Id;
                    _status = "请读取服务器验证码图片并输入答案。";
                }
                catch
                {
                    UnityEngine.Object.Destroy(image);
                    throw;
                }
            }
            catch (Exception ex)
            {
                // Current OF-SF login is optimistic: try without a captcha first;
                // the realm asks for one with HTTP 428 only when required. Match
                // the launcher by fetching that login challenge automatically.
                if (!_registering && ex is OFSFRegistrationException { CaptchaRequired: true })
                {
                    InvalidateCaptcha();
                    BeginChallenge(_username, false, "服务器要求验证码，正在加载登录验证码…");
                    return;
                }
                InvalidateCaptcha();
                _status = SafeError(ex, "无法加载验证码，请重试或查看客户端日志。");
            }
        }
        if (_accountTask is { IsCompleted: true } account)
        {
            _accountTask = null;
            try
            {
                account.GetAwaiter().GetResult(); // Already completed.
                Completed = true;
                _password = _confirm = _answer = "";
                InvalidateCaptcha();
                _status = "账号已保存，可以继续登录游戏。";
                // The owner observes Completed. No follow-up network call here.
            }
            catch (Exception ex)
            {
                InvalidateCaptcha();
                if (ex is OFSFRegistrationException { RegistrationConfirmed: true })
                {
                    RegistrationConfirmed = true;
                    _status = "服务器已创建账号，但本地保存失败。请记下刚输入的用户名和密码，手动保存到 UserData/ofsf-account.json；不要再次注册。\n"
                        + SafeError(ex, "请查看客户端日志。");
                }
                else
                    _status = SafeError(ex, "操作未完成，请查看客户端日志；需要验证码时请重新获取。");
                // Retain passwords on failure so confirmed remote registration can be recovered.
            }
        }
    }

    public void OnGUI()
    {
        Tick();
        if (_disposed || Cancelled) return;
        _label ??= new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false };
        var width = Math.Min(560f, Math.Max(300f, Screen.width - 24f));
        var left = (Screen.width - width) / 2f;
        var top = Math.Max(12f, (Screen.height - 640f) / 2f);
        GUI.Box(new Rect(left, top, width, 640), "OFSF 账号设置");
        var x = left + 18f;
        var w = width - 36f;
        GUI.Label(new Rect(x, top + 28, w, 38), "服务器：" + _endpoint, _label);
        GUI.Label(new Rect(x, top + 69, w, 42),
            "用户名和密码将以明文保存在 UserData/ofsf-account.json。", _label);
        var enabled = GUI.enabled;
        try
        {
            GUI.enabled = enabled && CanEdit;
            if (GUI.Button(new Rect(x, top + 115, w / 2 - 4, 30), _registering ? "登录已有账号" : "● 登录已有账号"))
                SetMode(false);
            if (GUI.Button(new Rect(x + w / 2 + 4, top + 115, w / 2 - 4, 30), _registering ? "● 注册新账号" : "注册新账号"))
                SetMode(true);
            GUI.Label(new Rect(x, top + 157, 115, 26), "用户名", _label);
            var username = GUI.TextField(new Rect(x + 120, top + 157, w - 120, 26), _username, 128);
            if (username != _username)
            {
                _username = username;
                InvalidateCaptcha();
            }
            GUI.Label(new Rect(x, top + 192, 115, 26), "密码", _label);
            _password = GUI.PasswordField(new Rect(x + 120, top + 192, w - 120, 26), _password, '*', 256);
            if (_registering)
            {
                GUI.Label(new Rect(x, top + 227, 115, 26), "确认密码", _label);
                _confirm = GUI.PasswordField(new Rect(x + 120, top + 227, w - 120, 26), _confirm, '*', 256);
            }
            else
                GUI.Label(new Rect(x, top + 227, w, 28), "已有账号可直接登录；服务器要求验证码时再获取。", _label);
            if (GUI.Button(new Rect(x, top + 266, w, 30), _image == null ? "获取验证码" : "刷新验证码"))
                RequestCaptcha();
            // A click above can start a request in this same OnGUI event.
            GUI.enabled = enabled && CanEdit;
            if (_image != null)
                GUI.DrawTexture(new Rect(x, top + 307, w, 85), _image, ScaleMode.ScaleToFit);
            else
                GUI.Label(new Rect(x, top + 324, w, 50), "点击“获取验证码”加载服务器图片。", _label);
            GUI.Label(new Rect(x, top + 403, 115, 26), "验证码", _label);
            _answer = GUI.TextField(new Rect(x + 120, top + 403, w - 120, 26), _answer, 128);
            if (GUI.Button(new Rect(x, top + 443, w, 32), _registering ? "注册并保存账号" : "登录并保存账号")) Submit();
            GUI.enabled = enabled;
            GUI.Label(new Rect(x, top + 486, w, 100), _status, _label);
            // A submitted operation cannot be undone by closing the overlay.
            GUI.enabled = enabled && !Pending;
            if (GUI.Button(new Rect(x, top + 597, w, 28), Completed ? "关闭" : "取消"))
            {
                if (!Completed) Cancelled = true;
                Dispose();
            }
        }
        finally { GUI.enabled = enabled; }
    }

    private void SetMode(bool registering)
    {
        if (!CanEdit || _registering == registering) return;
        _registering = registering;
        _confirm = "";
        InvalidateCaptcha();
        _status = registering ? "注册需确认密码并填写服务器验证码。" : "请输入已有账号；需要时可获取验证码。";
    }

    private void RequestCaptcha()
    {
        if (!CanEdit) return;
        if (string.IsNullOrWhiteSpace(_username))
        {
            _status = "请先输入用户名。";
            return;
        }
        BeginChallenge(_username, _registering, "正在加载服务器验证码…");
    }

    private void BeginChallenge(string username, bool registering, string status)
    {
        if (_disposed || Cancelled || Pending) return;
        InvalidateCaptcha();
        _captchaUsername = username;
        _status = status;
        // Even a delegate with synchronous setup cannot block Unity's event loop.
        _challengeTask = Task.Run(() => _challenge(username, registering));
    }

    private void Submit()
    {
        if (!CanEdit) return;
        if (string.IsNullOrWhiteSpace(_username) || _password.Length == 0)
        {
            _status = "请输入用户名和密码。";
            return;
        }
        if (_registering && _password != _confirm)
        {
            _status = "两次输入的密码不一致。";
            return;
        }
        if (_registering && (_image == null || _captchaId.Length == 0 || _captchaUsername != _username))
        {
            _status = "请先为此用户名获取验证码。";
            return;
        }
        if ((_registering || _captchaId.Length != 0) && string.IsNullOrWhiteSpace(_answer))
        {
            _status = "请输入验证码。";
            return;
        }
        var username = _username;
        var password = _password;
        var id = _captchaId;
        var answer = _answer;
        var action = _registering ? _register : _login;
        _status = _registering ? "正在注册并保存账号…" : "正在登录并保存账号…";
        _accountTask = Task.Run(() => action(username, password, id, answer));
    }

    private static string SafeError(Exception ex, string fallback)
        => ex is OFSFRegistrationException safe ? safe.SafeMessage : fallback;

    private void InvalidateCaptcha()
    {
        _captchaId = _captchaUsername = _answer = "";
        ReleaseImage();
    }

    private void ReleaseImage()
    {
        if (_image == null) return;
        UnityEngine.Object.Destroy(_image);
        _image = null;
    }

    private void RequireMainThread()
    {
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("Account UI must run on its creating Unity thread.");
    }

    private static bool ValidPng(byte[]? image)
    {
        // Bound the compressed payload and PNG dimensions before native decoding.
        if (image == null || image.Length < 24 || image.Length > 2 * 1024 * 1024) return false;
        ReadOnlySpan<byte> signature = stackalloc byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (!image.AsSpan(0, 8).SequenceEqual(signature) || image[12] != 'I' || image[13] != 'H'
            || image[14] != 'D' || image[15] != 'R') return false;
        var width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(16, 4));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(20, 4));
        return width > 0 && width <= 2048 && height > 0 && height <= 1024;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _password = _confirm = _answer = _captchaId = _captchaUsername = "";
        Observe(_challengeTask);
        Observe(_accountTask);
        _challengeTask = null;
        _accountTask = null;
        // Shutdown can arrive off-thread: the next main-thread Tick releases texture.
        if (Environment.CurrentManagedThreadId == _thread) Tick();
    }

    private static void Observe(Task? task)
    {
        if (task == null) return;
        _ = task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
