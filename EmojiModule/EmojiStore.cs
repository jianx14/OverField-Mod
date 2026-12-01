using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Chat.Protocol;

namespace EmojiModule;

// Owned by a single background resource worker. Original filenames never become cache paths.
internal sealed class EmojiStore
{
    internal sealed class Item { public string Hash { get; set; } = ""; public string Name { get; set; } = ""; }
    private readonly string _root;
    private readonly List<Item> _items = new();
    public IReadOnlyList<Item> Items => _items;
    // Only the remote catalog controls selectable entries.
    public EmojiStore(string root)
    {
        _root = root; Directory.CreateDirectory(_root);
        if (!File.Exists(Index)) return;
        try
        {
            foreach (var item in JsonConvert.DeserializeObject<List<Item>>(File.ReadAllText(Index)) ?? new())
                if (item != null && ValidHash(item.Hash) && !string.IsNullOrWhiteSpace(item.Name) && item.Name.Length <= 64 && !item.Name.Any(char.IsControl) &&
                    _items.Count < 128 && !_items.Any(x => x.Hash == item.Hash) && File.Exists(ImagePath(item.Hash))) _items.Add(item);
        }
        catch (JsonException) { _items.Clear(); } // Recover from a damaged local index via the next server refresh.
    }
    private string Index => Path.Combine(_root, "catalog.json");
    public static bool ValidHash(string hash) => Regex.IsMatch(hash ?? "", "\\A[0-9a-f]{64}\\z");
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private string ImagePath(string hash) => ValidHash(hash) ? Path.Combine(_root, hash + ".image") : throw new InvalidDataException("表情 ID 无效");
    public byte[]? Read(string hash)
    {
        string path = ImagePath(hash);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 128 * 1024) return null;
        byte[] bytes = File.ReadAllBytes(path);
        return Hash(bytes) == hash && EmojiValidation.TryValidate(bytes, out _) ? bytes : null;
    }
    public void Cache(string hash, byte[] bytes)
    {
        if (!ValidHash(hash) || Hash(bytes) != hash || !EmojiValidation.TryValidate(bytes, out var error))
            throw new InvalidDataException("表情图片或校验值无效");
        if (Read(hash) != null) return;
        var existing = Directory.GetFiles(_root, "*.image").Select(x => new FileInfo(x)).OrderBy(x => x.LastWriteTimeUtc).ToList();
        long total = existing.Sum(x => x.Length);
        foreach (var file in existing)
        {
            if (total + bytes.Length <= 32 * 1024 * 1024) break;
            if (_items.Any(x => file.Name == x.Hash + ".image")) continue;
            total -= file.Length; file.Delete();
        }
        if (total + bytes.Length > 32 * 1024 * 1024) throw new IOException("本地表情缓存已满");
        string path = ImagePath(hash), temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes); File.Move(temp, path, true);
    }
    public void ReplaceCatalog(IEnumerable<Item> entries)
    {
        var items = entries.ToList();
        if (items.Count > 128 || items.Select(x => x.Hash).Distinct().Count() != items.Count || items.Any(x => !ValidHash(x.Hash) || string.IsNullOrWhiteSpace(x.Name) || x.Name.Length > 64 || x.Name.Any(char.IsControl) || Read(x.Hash) == null))
            throw new InvalidDataException("远程表情清单或本地资源不完整");
        File.WriteAllText(Index + ".tmp", JsonConvert.SerializeObject(items, Formatting.Indented)); File.Move(Index + ".tmp", Index, true);
        _items.Clear(); _items.AddRange(items);
    }
}
