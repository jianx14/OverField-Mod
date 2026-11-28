using System;
using System.IO;
using System.Security;
using System.Text;

namespace BilibiliScreenModule
{
    /// <summary>
    /// Local opt-in authorization. The user manually places a SESSDATA value (or Cookie header
    /// contents) in gameRoot/UserData/BilibiliScreen/session.txt. Nothing is sent to chat or logged.
    /// This implementation deliberately does not persist a second copy or automatically delete the
    /// plaintext on import. Explicit Forget deletes only the fixed local session.txt after path checks.
    /// Call Reload explicitly from the game UI, not on every frame. Parsing is local, not a login check.
    /// </summary>
    public sealed class LocalBilibiliAuth
    {
        internal const int MaxFileBytes = 16384;
        internal const int MaxSessionLength = 4096;
        private readonly object gate = new object();
        private readonly string? root;
        private readonly string? sessionPath;
        private string? current;
        private string status = "未加载本地授权";

        public LocalBilibiliAuth(string? gameRoot)
        {
            status = "本地授权不可用（游戏根目录无效）";
            try
            {
                // Validate syntactically only. Never resolve a relative path against the cwd,
                // and never touch the filesystem when the supplied root is unavailable.
                if (string.IsNullOrWhiteSpace(gameRoot) || !Path.IsPathFullyQualified(gameRoot)) return;
                string fullRoot = Path.GetFullPath(gameRoot);
                if (fullRoot.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return;
                if (OperatingSystem.IsWindows())
                {
                    // GetFullPath permits wildcard characters and colons in path components.
                    // Preserve the supported extended-length prefix and the drive separator.
                    string components = fullRoot.StartsWith(@"\\?\", StringComparison.Ordinal) ? fullRoot.Substring(4) : fullRoot;
                    if (components.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0) return;
                    foreach (char c in components) if (c < 0x20) return;
                    int colon = components.IndexOf(':');
                    if (colon >= 0 && (colon != 1 || components.IndexOf(':', colon + 1) >= 0)) return;
                }
                string fullSessionPath = Path.Combine(fullRoot, "UserData", "BilibiliScreen", "session.txt");
                root = fullRoot;
                sessionPath = fullSessionPath;
                status = "未加载本地授权";
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is SecurityException)
            {
                // Remain disabled. Do not echo paths or an underlying exception.
            }
        }

        /// <summary>The raw validated SESSDATA, or null. Sensitive: use only for Bilibili API requests;
        /// never display, log, serialize or send through a channel message.</summary>
        public string? Current { get { lock (gate) return current; } }
        public bool HasSession { get { lock (gate) return current != null; } }
        /// <summary>Fixed, credential-free text safe for the local UI. No paths or exception messages.</summary>
        public string Status { get { lock (gate) return status; } }

        /// <summary>Bounded synchronous local read suitable for an explicit main-thread UI action.
        /// Failure clears the previous session. Does not create, modify or delete any file.</summary>
        public bool Reload()
        {
            lock (gate)
            {
                current = null;
                if (root == null || sessionPath == null)
                { status = "本地授权不可用（游戏根目录无效）"; return false; }
                try
                {
                    // Refuse redirected directories/files. All path segments are program-controlled
                    // beneath the canonical game root; this class never accepts an import filename.
                    if (!IsOrdinaryPath()) { status = "本地授权文件缺失或路径不可用"; return false; }
                    using var stream = new FileStream(sessionPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (stream.Length <= 0 || stream.Length > MaxFileBytes)
                    { status = "本地授权文件为空或过长"; return false; }
                    byte[] bytes = new byte[MaxFileBytes + 1];
                    try
                    {
                        int count = 0, read;
                        while (count < bytes.Length && (read = stream.Read(bytes, count, bytes.Length - count)) > 0) count += read;
                        if (count > MaxFileBytes) { status = "本地授权文件过长"; return false; }
                        // Validate before decoding; Encoding.ASCII alone would silently replace Unicode.
                        for (int i = 0; i < count; i++)
                            if (bytes[i] < 0x20 || bytes[i] > 0x7e)
                            { status = "本地授权格式无效"; return false; }
                        if (!TryParse(Encoding.ASCII.GetString(bytes, 0, count), out var parsed))
                        { status = "本地授权格式无效"; return false; }
                        current = parsed;
                        status = "已加载本地授权（原文文件保留；尚未联网验证）";
                        return true;
                    }
                    finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException || ex is NotSupportedException || ex is ArgumentException)
                {
                    status = "无法读取本地授权文件";
                    return false;
                }
            }
        }

        /// <summary>Explicitly clear memory and delete only the fixed local session.txt.
        /// Refuses reparse paths. Check Status for failure (memory is still cleared).
        /// Managed strings already handed to callers cannot be securely erased.</summary>
        public void Forget()
        {
            lock (gate)
            {
                current = null;
                if (root == null || sessionPath == null)
                { status = "已清除内存授权；本地授权不可用（游戏根目录无效）"; return; }
                try
                {
                    // A missing file is already forgotten. Check ancestors before testing presence,
                    // and never follow a dangling link through File.Exists's false result.
                    if (!IsOrdinaryPath(allowMissing: true))
                    { status = "已清除内存授权；拒绝删除重定向路径，请手动移除本地授权文件"; return; }
                    if (File.Exists(sessionPath)) File.Delete(sessionPath);
                    status = "已清除本地授权";
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException || ex is NotSupportedException || ex is ArgumentException)
                { status = "已清除内存授权；文件删除失败，请手动移除本地授权文件"; }
            }
        }

        private bool IsOrdinaryPath(bool allowMissing = false)
        {
            if (root == null || sessionPath == null) return false;
            // Check every existing ancestor too, so a game root containing a junction is rejected.
            for (DirectoryInfo? directory = new DirectoryInfo(root); directory != null; directory = directory.Parent)
                if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            string userData = Path.Combine(root, "UserData");
            string directoryPath = Path.Combine(userData, "BilibiliScreen");
            foreach (string path in new[] { userData, directoryPath, sessionPath })
            {
                try { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false; }
                catch (FileNotFoundException) { return allowMissing; }
                catch (DirectoryNotFoundException) { return allowMissing; }
            }
            return true;
        }

        internal static bool TryParse(string? text, out string? session)
        {
            session = null;
            if (string.IsNullOrEmpty(text) || text.Length > MaxFileBytes) return false;
            foreach (char c in text) if (c < 0x20 || c > 0x7e) return false;
            text = text.Trim(' ');
            string? candidate = null;
            if (text.IndexOf('=') < 0 && text.IndexOf(';') < 0) candidate = text;
            else
            {
                // Treat '=' / ';' as Cookie syntax, never as a raw header to forward.
                // Duplicate SESSDATA is ambiguous and rejected. Other cookies are discarded.
                foreach (string part in text.Split(';'))
                {
                    string item = part.Trim(' ');
                    if (item.Length == 0) continue;
                    int equals = item.IndexOf('=');
                    if (equals <= 0) return false;
                    string key = item.Substring(0, equals).Trim(' ');
                    if (!string.Equals(key, "SESSDATA", StringComparison.Ordinal)) continue;
                    if (candidate != null) return false;
                    candidate = item.Substring(equals + 1);
                }
            }
            if (string.IsNullOrEmpty(candidate) || candidate.Length > MaxSessionLength) return false;
            // RFC 6265 cookie-octet: visible ASCII except double quote, comma, semicolon,
            // backslash and whitespace. Preserve percent encoding verbatim; never URL-decode.
            foreach (char c in candidate)
                if (c < 0x21 || c > 0x7e || c == '"' || c == ',' || c == ';' || c == '\\') return false;
            session = candidate;
            return true;
        }
    }
}
