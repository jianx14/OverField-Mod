using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BilibiliScreenModule;

/// <summary>Client-local queue and named presets. Duplicate BV/page entries intentionally preserve repeat order.
/// Mutations persist first, then publish memory. Corrupt or externally changed files are never silently replaced.</summary>
public sealed class PlaylistLibrary
{
    public const int MaxEntries = 200, MaxPresets = 20, MaxNameLength = 48, MaxTitleLength = 256;
    public const int MaxFileBytes = 4 * 1024 * 1024;
    private readonly object gate = new();
    private readonly string directory, path;
    private List<PlaylistEntry> entries = new();
    private Dictionary<string, List<PlaylistEntry>> presets = new(StringComparer.OrdinalIgnoreCase);
    private string? fingerprint;
    private bool loaded, blocked;
    private static readonly Regex Bvid = new(@"\ABV[0-9A-Za-z]{10}\z", RegexOptions.CultureInvariant);

    public PlaylistLibrary(string? dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || !Path.IsPathFullyQualified(dataDirectory))
            throw new InvalidOperationException("本地播放列表目录不可用。");
        directory = Path.GetFullPath(dataDirectory);
        path = Path.Combine(directory, "playlists.json");
    }
    public IReadOnlyList<PlaylistEntry> Entries { get { lock (gate) return entries.ToArray(); } }
    public IReadOnlyList<string> PresetNames { get { lock (gate) return presets.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray(); } }

    public void Reload()
    {
        lock (gate)
        {
            try
            {
                byte[]? bytes = ReadFile();
                var next = new List<PlaylistEntry>();
                var saved = new Dictionary<string, List<PlaylistEntry>>(StringComparer.OrdinalIgnoreCase);
                if (bytes != null)
                {
                    JObject root;
                    try
                    {
                        using var text = new StringReader(new UTF8Encoding(false, true).GetString(bytes));
                        using var reader = new JsonTextReader(text) { MaxDepth = 12, DateParseHandling = DateParseHandling.None };
                        root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                        if (reader.Read()) throw new InvalidDataException("播放列表含额外数据。");
                    }
                    catch (Exception ex) when (ex is JsonException || ex is DecoderFallbackException)
                    { throw new InvalidDataException("播放列表文件损坏；原文件已保留。", ex); }
                    RequireFields(root, "version", "entries", "presets");
                    if (root["version"]?.Type != JTokenType.Integer || root["version"]!.ToString() != "1")
                        throw new InvalidDataException("不支持的播放列表版本。");
                    next = ReadEntries(root["entries"]);
                    if (root["presets"] is not JObject presetObject || presetObject.Count > MaxPresets)
                        throw new InvalidDataException("播放列表预设无效或超出上限。");
                    foreach (var preset in presetObject.Properties())
                    {
                        if (!ValidName(preset.Name) || saved.ContainsKey(preset.Name)) throw new InvalidDataException("预设名称无效或重复。");
                        saved.Add(preset.Name, ReadEntries(preset.Value));
                    }
                }
                entries = next; presets = saved; fingerprint = Hash(bytes); loaded = true; blocked = false;
            }
            catch { blocked = true; throw; }
        }
    }
    public void Add(PlaylistEntry entry) => Change((items, _) => { ValidateEntry(entry); if (items.Count == MaxEntries) throw new InvalidOperationException("播放列表最多 200 项。"); items.Add(entry); });
    public void RemoveAt(int index) => Change((items, _) => { CheckIndex(items, index); items.RemoveAt(index); });
    public void Move(int from, int to) => Change((items, _) => { CheckIndex(items, from); CheckIndex(items, to); var item = items[from]; items.RemoveAt(from); items.Insert(to, item); });
    public void Clear() => Change((items, _) => items.Clear());
    public void SavePreset(string name) => Change((items, saved) =>
    {
        CheckName(name);
        if (!saved.ContainsKey(name) && saved.Count == MaxPresets) throw new InvalidOperationException("预设最多 20 个。");
        saved[name] = new List<PlaylistEntry>(items);
    });
    public void LoadPreset(string name) => Change((items, saved) =>
    {
        CheckName(name);
        if (!saved.TryGetValue(name, out var preset)) throw new KeyNotFoundException("找不到播放列表预设。");
        items.Clear(); items.AddRange(preset);
    });
    public void DeletePreset(string name) => Change((_, saved) => { CheckName(name); if (!saved.Remove(name)) throw new KeyNotFoundException("找不到播放列表预设。"); });

    private void Change(Action<List<PlaylistEntry>, Dictionary<string, List<PlaylistEntry>>> edit)
    {
        lock (gate)
        {
            if (blocked) throw new InvalidOperationException("播放列表文件不可写；请先修复文件并重新加载，原文件不会覆盖。");
            if (!loaded) Reload();
            var next = new List<PlaylistEntry>(entries);
            var saved = presets.ToDictionary(p => p.Key, p => new List<PlaylistEntry>(p.Value), StringComparer.OrdinalIgnoreCase);
            edit(next, saved);
            var encoded = Encoding.UTF8.GetBytes(new JObject(
                new JProperty("version", 1), new JProperty("entries", WriteEntries(next)),
                new JProperty("presets", new JObject(saved.Select(p => new JProperty(p.Key, WriteEntries(p.Value)))))).ToString(Formatting.None));
            if (encoded.Length > MaxFileBytes) throw new InvalidOperationException("播放列表文件超出容量上限。");
            try
            {
                if (Hash(ReadFile()) != fingerprint) { blocked = true; throw new InvalidOperationException("播放列表文件已被外部修改；请重新加载后再编辑。"); }
                CheckPath(); Directory.CreateDirectory(directory); CheckPath();
                string temp = Path.Combine(directory, ".playlist-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { output.Write(encoded, 0, encoded.Length); output.Flush(true); }
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch { blocked = true; throw; }
            entries = next; presets = saved; fingerprint = Hash(encoded);
        }
    }
    private byte[]? ReadFile()
    {
        CheckPath();
        if (!File.Exists(path)) return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length == 0 || input.Length > MaxFileBytes) throw new InvalidDataException("播放列表文件为空或超过容量上限。");
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192]; int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        { if (output.Length + count > MaxFileBytes) throw new InvalidDataException("播放列表文件超过容量上限。"); output.Write(buffer, 0, count); }
        return output.ToArray();
    }
    private void CheckPath()
    {
        for (DirectoryInfo? current = new DirectoryInfo(directory); current != null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("播放列表拒绝重定向目录。");
        try { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("播放列表拒绝重定向文件。"); }
        catch (FileNotFoundException) { } catch (DirectoryNotFoundException) { }
    }
    private static string? Hash(byte[]? value) => value == null ? null : Convert.ToHexString(SHA256.HashData(value));
    private static void CheckIndex(List<PlaylistEntry> items, int index) { if (index < 0 || index >= items.Count) throw new ArgumentOutOfRangeException(nameof(index)); }
    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength && name == name.Trim() && !name.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c));
    private static void CheckName(string name) { if (!ValidName(name)) throw new ArgumentException("预设名称须为 1–48 字且不含路径或控制字符。", nameof(name)); }
    private static void ValidateEntry(PlaylistEntry? entry)
    {
        if (entry == null || entry.Bvid == null || !Bvid.IsMatch(entry.Bvid) || entry.Page < 1 || entry.Page > 1000 ||
            string.IsNullOrWhiteSpace(entry.Title) || entry.Title.Length > MaxTitleLength || entry.Title.Any(char.IsControl))
            throw new ArgumentException("播放列表条目无效（BV/P/标题）。");
    }
    private static void RequireFields(JObject obj, params string[] names)
    { if (obj.Count != names.Length || obj.Properties().Any(p => !names.Contains(p.Name, StringComparer.Ordinal))) throw new InvalidDataException("播放列表字段无效。"); }
    private static List<PlaylistEntry> ReadEntries(JToken? value)
    {
        if (value is not JArray array || array.Count > MaxEntries) throw new InvalidDataException("播放列表条目无效或超出上限。");
        var result = new List<PlaylistEntry>();
        foreach (var token in array)
        {
            if (token is not JObject obj) throw new InvalidDataException("播放列表条目无效。");
            RequireFields(obj, "bvid", "page", "title");
            if (obj["bvid"]?.Type != JTokenType.String || obj["title"]?.Type != JTokenType.String || obj["page"]?.Type != JTokenType.Integer || !int.TryParse(obj["page"]!.ToString(), out int page)) throw new InvalidDataException("播放列表条目类型无效。");
            var entry = new PlaylistEntry((string)obj["bvid"]!, page, (string)obj["title"]!);
            try { ValidateEntry(entry); } catch (ArgumentException ex) { throw new InvalidDataException("播放列表条目无效。", ex); }
            result.Add(entry);
        }
        return result;
    }
    private static JArray WriteEntries(IEnumerable<PlaylistEntry> values) => new(values.Select(e => new JObject(new JProperty("bvid", e.Bvid), new JProperty("page", e.Page), new JProperty("title", e.Title))));
}
