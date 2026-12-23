using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using ServerTraffic;

namespace TcpFileServer
{
    // Mirror protocol deliberately lives separately from the request server.  The caller owns
    // the root policy delegates; this class owns the publication transaction and wire framing.
    internal sealed class MirrorSync
    {
        private const int MaxFiles = 10000;
        private const int MaxDirectories = 10000;
        private const int MaxManifestBytes = 8 * 1024 * 1024;
        private const int BufferSize = 64 * 1024;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly string _root;
        private readonly string _rootPrefix;
        private readonly Func<string, string> _validateExisting;
        private readonly Action<string> _rejectReparse;
        private readonly Func<SafeFileHandle, string> _openedPath;
        private TrafficLog? _traffic;

        public SemaphoreSlim PublicationGate { get; } = new SemaphoreSlim(1, 1);

        internal MirrorSync(string root, Func<string, string> validateExisting,
            Action<string> rejectReparse, Func<SafeFileHandle, string> openedPath, TrafficLog? traffic = null)
        {
            _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            _rootPrefix = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
            _validateExisting = validateExisting ?? throw new ArgumentNullException(nameof(validateExisting));
            _rejectReparse = rejectReparse ?? throw new ArgumentNullException(nameof(rejectReparse));
            _openedPath = openedPath ?? throw new ArgumentNullException(nameof(openedPath));
            _traffic = traffic;
        }

        // Program attaches only after MirrorService has validated its configuration, before any work starts.
        internal void AttachTraffic(TrafficLog traffic) => _traffic = traffic;

        public async Task<byte[]> GetManifestAsync(CancellationToken cancellationToken)
        {
            await PublicationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                List<ManifestFile> files = await Task.Run(() => Scan(cancellationToken), cancellationToken).ConfigureAwait(false);
                return SerializeManifest(files);
            }
            finally { PublicationGate.Release(); }
        }

        public async Task SyncOnceAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535 || timeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException();
            byte[] remoteBytes = await RequestAsync(host, port, "@mirror/manifest.json", timeout, cancellationToken).ConfigureAwait(false);
            List<ManifestFile> remote = ParseManifest(remoteBytes);
            foreach (ManifestFile file in remote) ValidateRelative(file.Path);
            // Reject file/directory collisions before any download or local write.
            var paths = new HashSet<string>(remote.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            foreach (ManifestFile file in remote)
                for (string? p = Path.GetDirectoryName(file.Path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                    if (paths.Contains(p.Replace('\\', '/'))) throw new IOException("清单文件与目录冲突");

            await PublicationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            List<ManifestFile> local;
            try { local = await Task.Run(() => Scan(cancellationToken), cancellationToken).ConfigureAwait(false); }
            finally { PublicationGate.Release(); }

            var localByPath = local.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
            var tempFiles = new List<(ManifestFile File, string Temp)>();
            string parentRoot = Path.GetDirectoryName(_root) ?? throw new IOException("镜像根目录必须具有同盘父目录");
            string tempRoot = Path.Combine(parentRoot,
                ".mirror-" + Guid.NewGuid().ToString("N"));
            int downloaded = 0, skipped = 0;
            using var tempLocks = new DirectoryLocks(this);
            tempLocks.AddAncestors(parentRoot);
            try
            {
                Directory.CreateDirectory(tempRoot);
                tempLocks.Add(tempRoot);
                foreach (ManifestFile file in remote)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (localByPath.TryGetValue(file.Path, out ManifestFile? old) &&
                        old.Size == file.Size && old.Sha256.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }
                    string temp = Path.Combine(tempRoot, downloaded.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    await DownloadToTempAsync(host, port, file, temp, timeout, cancellationToken).ConfigureAwait(false);
                    tempFiles.Add((file, temp));
                    downloaded++;
                }

                await PublicationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    using var targetLocks = new DirectoryLocks(this);
                    targetLocks.AddAncestors(_root);
                    // Preflight every target before publishing any bytes. Directory handles
                    // stay open without delete sharing until the entire commit finishes.
                    foreach ((ManifestFile file, _) in tempFiles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string target = ValidateRelative(file.Path);
                        EnsureParentSafe(target, targetLocks);
                        if (File.Exists(target) || Directory.Exists(target))
                        {
                            _rejectReparse(target);
                            if (Directory.Exists(target)) throw new IOException("目标是目录");
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    // Once the commit starts, finish it even if cancellation arrives. Every
                    // individual move is atomic; version.json is always the last replacement.
                    foreach ((ManifestFile file, string temp) in tempFiles.OrderBy(x =>
                        x.File.Path.Equals("version.json", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
                        File.Move(temp, ValidateRelative(file.Path), true);
                }
                finally { PublicationGate.Release(); }
                Console.WriteLine($"[MIRROR] 下载 {downloaded}，跳过 {skipped}");
            }
            finally
            {
                tempLocks.Dispose();
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
                catch (Exception) { /* best effort cleanup after cancellation/crash */ }
            }
        }

        private List<ManifestFile> Scan(CancellationToken token)
        {
            var output = new List<ManifestFile>();
            var stack = new Stack<string>();
            using var locks = new DirectoryLocks(this);
            locks.AddAncestors(_root);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int directories = 1;
            stack.Push(_root);
            while (stack.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                string directory = stack.Pop();
                _rejectReparse(directory);
                locks.Add(directory);
                foreach (string child in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    _rejectReparse(child);
                    if (Directory.Exists(child))
                    {
                        if (++directories > MaxDirectories) throw new IOException("镜像目录过多");
                        stack.Push(child);
                        continue;
                    }
                    if (!File.Exists(child)) continue;
                    string relative = Path.GetRelativePath(_root, child).Replace(Path.DirectorySeparatorChar, '/');
                    ValidateRelative(relative);
                    if (!seen.Add(relative)) throw new IOException("本地路径大小写重复");
                    _validateExisting(relative);
                    using var stream = new FileStream(child, FileMode.Open, FileAccess.Read,
                        FileShare.Read | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
                    string actual = _openedPath(stream.SafeFileHandle);
                    if (!IsUnderRoot(actual) || !actual.Equals(child, StringComparison.OrdinalIgnoreCase))
                        throw new UnauthorizedAccessException("文件越出服务根目录或已改变");
                    _rejectReparse(child);
                    long size = stream.Length;
                    if (size > int.MaxValue) throw new IOException("文件超出协议长度上限");
                    string hash = HashStream(stream, token);
                    if (stream.Length != size || stream.Position != size) throw new IOException("文件在读取期间改变");
                    output.Add(new ManifestFile(relative, size, hash));
                    if (output.Count > MaxFiles) throw new IOException("文件过多");
                }
            }
            output.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
            return output;
        }

        private async Task DownloadToTempAsync(string host, int port, ManifestFile file, string temp,
            TimeSpan timeout, CancellationToken token)
        {
            await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            string hash = await ReceiveAsync(host, port, file.Path, output, int.MaxValue, file.Size, timeout, token).ConfigureAwait(false);
            if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("远端文件校验失败");
            await output.FlushAsync(token).ConfigureAwait(false);
        }

        private async Task<byte[]> RequestAsync(string host, int port, string name, TimeSpan timeout, CancellationToken token)
        {
            using var output = new MemoryStream();
            await ReceiveAsync(host, port, name, output, MaxManifestBytes, null, timeout, token).ConfigureAwait(false);
            return output.ToArray();
        }

        private async Task<string> ReceiveAsync(string host, int port, string name, Stream output,
            int maxLength, long? expectedLength, TimeSpan timeout, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            linked.CancelAfter(timeout);
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            using Stream stream = _traffic?.Wrap(client.GetStream(), "upstream") ?? client.GetStream();
            byte[] nameBytes = StrictUtf8.GetBytes(name);
            if (nameBytes.Length == 0 || nameBytes.Length > 4096) throw new IOException("请求名过长");
            byte[] request = new byte[4 + nameBytes.Length];
            BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(0, 4), nameBytes.Length);
            nameBytes.CopyTo(request, 4);
            await stream.WriteAsync(request.AsMemory(), linked.Token).ConfigureAwait(false);
            byte[] header = new byte[5];
            await ReadExactAsync(stream, header, linked.Token).ConfigureAwait(false);
            byte status = header[0];
            int length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
            if (status > 2 || length < 0 || length > maxLength ||
                (status != 0 && length > 64 * 1024) || (status == 1 && length != 0) ||
                (status == 0 && expectedLength.HasValue && length != expectedLength.Value))
                throw new IOException("远端响应长度非法");
            if (status != 0) throw new IOException($"远端拒绝请求，状态 {status}");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[BufferSize];
            int remaining = length;
            while (remaining > 0)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), linked.Token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("远端响应截断");
                sha.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), linked.Token).ConfigureAwait(false);
                remaining -= read;
            }
            byte[] probe = new byte[1];
            int extra = await stream.ReadAsync(probe.AsMemory(), linked.Token).ConfigureAwait(false);
            if (extra != 0) throw new IOException("远端响应超出声明长度");
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }

        private string ValidateRelative(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith("@", StringComparison.Ordinal) ||
                path.IndexOf('\\') >= 0 || path.IndexOf(':') >= 0 || path.IndexOf('\0') >= 0 ||
                Path.IsPathRooted(path) || StrictUtf8.GetByteCount(path) > 4096)
                throw new UnauthorizedAccessException("非法镜像路径");
            string[] parts = path.Split('/');
            foreach (string part in parts)
            {
                if (part.Length == 0 || part == "." || part == ".." || part != part.TrimEnd(' ', '.') ||
                    char.IsWhiteSpace(part[part.Length - 1]) ||
                    part.Any(char.IsControl) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsDeviceName(part))
                    throw new UnauthorizedAccessException("非法镜像路径");
            }
            string full = Path.GetFullPath(Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsUnderRoot(full)) throw new UnauthorizedAccessException("非法镜像路径");
            return full;
        }

        private void EnsureParentSafe(string target, DirectoryLocks locks)
        {
            string? parent = Path.GetDirectoryName(target);
            if (parent == null) throw new UnauthorizedAccessException("非法镜像路径");
            string relative = Path.GetRelativePath(_root, parent);
            string current = _root;
            if (relative == ".") return;
            foreach (string part in relative.Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                if (!Directory.Exists(current)) Directory.CreateDirectory(current);
                _rejectReparse(current);
                locks.Add(current);
            }
        }

        private bool IsUnderRoot(string path) => path.Equals(_root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(_rootPrefix, StringComparison.OrdinalIgnoreCase);

        private static bool IsDeviceName(string value)
        {
            string stem = value.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            return stem is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                 ((stem[3] >= '1' && stem[3] <= '9') || stem[3] == '¹' || stem[3] == '²' || stem[3] == '³'));
        }

        private static string HashStream(Stream stream, CancellationToken token)
        {
            using var sha = SHA256.Create();
            byte[] buffer = new byte[BufferSize];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer, 0, read, null, 0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        }

        private static byte[] SerializeManifest(List<ManifestFile> files)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1,
                files = files.Select(f => new { path = f.Path, size = f.Size, sha256 = f.Sha256 }) });
            if (bytes.Length > MaxManifestBytes) throw new IOException("清单过大");
            return bytes;
        }

        private static List<ManifestFile> ParseManifest(byte[] bytes)
        {
            if (bytes.Length > MaxManifestBytes) throw new IOException("清单过大");
            using JsonDocument doc = JsonDocument.Parse(bytes);
            JsonElement root = doc.RootElement;
            RejectDuplicateProperties(root);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement v) ||
                v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version != 1 ||
                !root.TryGetProperty("files", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
                throw new IOException("清单格式非法");
            var result = new List<ManifestFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement item in array.EnumerateArray())
            {
                RejectDuplicateProperties(item);
                if (result.Count >= MaxFiles || item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("path", out JsonElement p) || p.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("size", out JsonElement s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out long size) || size < 0 || size > int.MaxValue ||
                    !item.TryGetProperty("sha256", out JsonElement h) || h.ValueKind != JsonValueKind.String)
                    throw new IOException("清单文件项非法");
                string path = p.GetString() ?? "";
                string hash = h.GetString() ?? "";
                if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)) || !seen.Add(path)) throw new IOException("清单路径或哈希重复");
                result.Add(new ManifestFile(path, size, hash.ToLowerInvariant()));
            }
            result.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
            return result;
        }

        private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(offset), token).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException("远端响应截断");
                offset += n;
            }
        }

        private static void RejectDuplicateProperties(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object) throw new IOException("清单对象类型错误");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
                if (!names.Add(property.Name)) throw new IOException("清单属性重复");
        }

        private sealed class DirectoryLocks : IDisposable
        {
            private readonly MirrorSync _owner;
            private readonly Dictionary<string, SafeFileHandle> _handles = new Dictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
            internal DirectoryLocks(MirrorSync owner) { _owner = owner; }
            internal void AddAncestors(string directory)
            {
                var parents = new Stack<string>();
                for (string? p = directory; p != null; p = Path.GetDirectoryName(p)) parents.Push(p);
                foreach (string p in parents) Add(p);
            }
            internal void Add(string directory)
            {
                if (_handles.ContainsKey(directory)) return;
                _owner._rejectReparse(directory);
                if (!Directory.Exists(directory)) throw new IOException("目标不是目录");
                // File rename requests write access to the containing directory. Permit
                // that access, while withholding delete sharing to prevent directory swaps.
                SafeFileHandle handle = CreateFile(directory, 0x80000000, 3, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
                try
                {
                    if (handle.IsInvalid) throw new IOException("无法锁定镜像目录", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
                    if (!string.Equals(Path.TrimEndingDirectorySeparator(_owner._openedPath(handle)),
                        Path.TrimEndingDirectorySeparator(directory), StringComparison.OrdinalIgnoreCase))
                        throw new UnauthorizedAccessException("镜像目录已改变");
                    _owner._rejectReparse(directory);
                    _handles.Add(directory, handle);
                }
                catch { handle.Dispose(); throw; }
            }
            public void Dispose()
            {
                foreach (SafeFileHandle handle in _handles.Values) handle.Dispose();
                _handles.Clear();
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);

        private sealed record ManifestFile(string Path, long Size, string Sha256);
    }
}
