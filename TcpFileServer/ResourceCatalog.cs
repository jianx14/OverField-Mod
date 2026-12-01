using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chat.Protocol;
using Microsoft.Win32.SafeHandles;

namespace TcpFileServer
{
    // A request owns its bounded snapshot. Bytes are hashed, validated and sent from the
    // same buffer, never reopened after constructing a manifest or resolving a hash.
    internal static class ResourceCatalog
    {
        private const int MaxItems = 128;
        private const int MaxCandidates = 4096;
        private static readonly Regex Catalog = new Regex("\\A[a-z0-9_-]{1,32}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex Hash = new Regex("\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant);

        internal static byte[] Get(string request, string root, Action<string> rejectReparse,
            Func<SafeFileHandle, string> openedPath)
        {
            string[] parts = request.Split('/');
            if (parts.Length != 3 || parts[0] != "@resources" || !Catalog.IsMatch(parts[1]) ||
                (parts[2] != "manifest.json" && !Hash.IsMatch(parts[2])))
                throw new UnauthorizedAccessException("非法资源路径");
            if (parts[1] != "emoji") throw new FileNotFoundException("未知资源目录");
            string folder = Path.Combine(root, "Resources", parts[1]);
            var entries = new List<Entry>();
            // Hold every existing ancestor against rename/delete and write opens. This
            // closes the directory-swap window for both enumeration and file opening.
            var directories = new List<SafeFileHandle>();
            try
            {
                try
                {
                    var ancestors = new Stack<string>();
                    for (string? p = folder; p != null; p = Path.GetDirectoryName(p)) ancestors.Push(p);
                    foreach (string p in ancestors)
                    {
                        rejectReparse(p);
                        var handle = CreateFile(p, 0x80000000, 1, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
                        if (handle.IsInvalid)
                        {
                            handle.Dispose();
                            throw new IOException("资源目录无法锁定");
                        }
                        directories.Add(handle);
                        if (!string.Equals(openedPath(handle).TrimEnd('\\'), p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                            throw new UnauthorizedAccessException("资源目录已改变");
                        rejectReparse(p);
                    }
                }
                catch (DirectoryNotFoundException) { return Missing(parts[2]); }
                catch (FileNotFoundException) { return Missing(parts[2]); }

                // The candidate cap also bounds hostile directories containing only invalid files.
                string[] candidates = Directory.EnumerateFiles(folder).Take(MaxCandidates + 1).ToArray();
                if (candidates.Length > MaxCandidates) throw new IOException("资源目录文件过多");
                Array.Sort(candidates, StringComparer.Ordinal);
                var hashes = new HashSet<string>(StringComparer.Ordinal);
                foreach (string path in candidates)
                {
                    if (entries.Count == MaxItems) break;
                    string ext = Path.GetExtension(path);
                    if (!ext.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (name.Length < 1 || name.Length > 64 || name != name.Trim() ||
                        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(char.IsControl) || name == "." || name == "..") continue;
                    try
                    {
                        rejectReparse(path);
                        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (!string.Equals(openedPath(file.SafeFileHandle), path, StringComparison.OrdinalIgnoreCase))
                            throw new UnauthorizedAccessException("资源文件已改变");
                        rejectReparse(path);
                        long length = file.Length;
                        if (length < 1 || length > EmojiValidation.MaxBytes) continue;
                        byte[] bytes = new byte[(int)length];
                        int offset = 0;
                        while (offset < bytes.Length)
                        {
                            int n = file.Read(bytes, offset, bytes.Length - offset);
                            if (n == 0) throw new IOException("资源被截断");
                            offset += n;
                        }
                        if (file.Length != length || !EmojiValidation.TryValidate(bytes, out _)) continue;
                        string hash = EmojiValidation.Hash(bytes);
                        if (hashes.Add(hash)) entries.Add(new Entry(hash, name, bytes));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // An operator may replace files while scanning. Omit unreadable,
                        // concurrently written, disappeared or reparse entries; never leak bytes.
                    }
                }
            }
            finally { foreach (var directory in directories) directory.Dispose(); }
            if (parts[2] != "manifest.json")
            {
                Entry? match = entries.Find(e => e.Hash == parts[2]);
                if (match == null) throw new FileNotFoundException("资源不存在或已更新");
                return match.Bytes;
            }
            return Manifest(entries);
        }

        private static byte[] Missing(string leaf)
        {
            if (leaf != "manifest.json") throw new FileNotFoundException("资源不存在");
            return Manifest(new List<Entry>());
        }

        private static byte[] Manifest(List<Entry> entries)
        {
            var items = entries.Select(e => new { hash = e.Hash, name = e.Name, size = e.Bytes.Length }).ToArray();
            string revision = EmojiValidation.Hash(JsonSerializer.SerializeToUtf8Bytes(items));
            return JsonSerializer.SerializeToUtf8Bytes(new { version = 1, revision, items });
        }

        private sealed record Entry(string Hash, string Name, byte[] Bytes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);
    }
}
