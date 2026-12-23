using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ActionHotUpdateModule;

internal enum ArmTrack { LeftUpper, LeftLower, RightUpper, RightLower }

internal sealed record DirectionKey(float Time, Vector3 Direction);

internal sealed record DirectionTrack(ArmTrack Bone, DirectionKey[] Keys)
{
    public Vector3 Sample(float time)
    {
        if (time <= 0) return Keys[0].Direction;
        if (time >= Keys[^1].Time) return Keys[^1].Direction;
        int lo = 0, hi = Keys.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (Keys[mid].Time > time) hi = mid;
            else lo = mid;
        }
        var a = Keys[lo];
        var b = Keys[hi];
        return Vector3.Normalize(Vector3.Lerp(a.Direction, b.Direction, (time - a.Time) / (b.Time - a.Time)));
    }
}

internal sealed record ActionClip(string Id, string? Label, float Duration, float Fade, DirectionTrack[] Tracks, BoneTrack[] Bones,
    bool KeepHandsOutsideTorso = false, DirectionTrack[]? ArmDirections = null, ContactTrack? FootContacts = null)
{
    public string DisplayName => Label == null ? Id : $"{Id}（{Label}）";

    public float Weight(float time)
    {
        float ramp = Math.Clamp(Math.Min(time, Duration - time) / Fade, 0f, 1f);
        return ramp * ramp * (3f - 2f * ramp);
    }
}

internal sealed class ActionLibrary
{
    internal const int LegacyMaxBytes = 256 * 1024;
    internal const int MaxBytes = 8 * 1024 * 1024;
    private static readonly Regex ValidId = new("^[a-z0-9_-]{1,32}$", RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, ArmTrack> BoneNames = new(StringComparer.Ordinal)
    {
        ["leftUpper"] = ArmTrack.LeftUpper, ["leftLower"] = ArmTrack.LeftLower,
        ["rightUpper"] = ArmTrack.RightUpper, ["rightLower"] = ArmTrack.RightLower
    };
    private readonly Dictionary<string, ActionClip> _clips;

    private ActionLibrary(Dictionary<string, ActionClip> clips) => _clips = clips;
    public IEnumerable<ActionClip> Clips => _clips.Values.OrderBy(clip => clip.Id, StringComparer.Ordinal);
    public bool TryGet(string id, out ActionClip clip) => _clips.TryGetValue(id, out clip!);

    public ActionLibrary WithOverlay(ActionLibrary overlay)
    {
        var clips = new Dictionary<string, ActionClip>(_clips, _clips.Comparer);
        foreach (var (id, clip) in overlay._clips) clips[id] = clip;
        return new ActionLibrary(clips);
    }

    internal ActionLibrary WithoutRetiredPresets()
    {
        var clips = new Dictionary<string, ActionClip>(_clips, _clips.Comparer);
        foreach (string id in new[] { "cheer", "point", "salute", "shrug", "stretch", "wave" })
            clips.Remove(id);
        return new ActionLibrary(clips);
    }

    public static ActionLibrary Read(Stream input, bool allowEmpty = false)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        for (int size; (size = input.Read(buffer, 0, buffer.Length)) != 0;)
        {
            if (bytes.Length + size > MaxBytes) throw new InvalidDataException("动作文件超过 8 MiB");
            bytes.Write(buffer, 0, size);
        }
        ReadOnlyMemory<byte> json = bytes.GetBuffer().AsMemory(0, (int)bytes.Length);
        if (json.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        var root = doc.RootElement;
        int schema = root.GetProperty("schema").GetInt32();
        if (schema is not (1 or 2)) throw new InvalidDataException("动作 schema 必须为 1 或 2");
        if (schema == 1 && bytes.Length > LegacyMaxBytes) throw new InvalidDataException("schema 1 动作文件超过 256 KiB");
        var motions = root.GetProperty("actions");
        int count = motions.GetArrayLength();
        if (count > 32 || (count == 0 && !allowEmpty)) throw new InvalidDataException("动作数量超出范围");

        var clips = new Dictionary<string, ActionClip>(StringComparer.OrdinalIgnoreCase);
        foreach (var motion in motions.EnumerateArray())
        {
            var (id, label) = ReadIdentity(motion, clips);
            float duration = Number(motion.GetProperty("duration"), 0.2f, 30f);
            float fade = Number(motion.GetProperty("fade"), 0.05f, Math.Min(2f, duration / 2f));
            var tracks = motion.TryGetProperty("tracks", out var directions)
                ? ReadDirections(directions, id, duration) : Array.Empty<DirectionTrack>();
            BoneTrack[] bones = schema == 2 && motion.TryGetProperty("bones", out var skeleton)
                ? BoneTrack.ReadAll(skeleton, duration) : Array.Empty<BoneTrack>();
            if (tracks.Length == 0 && bones.Length == 0) throw new InvalidDataException($"{id} 没有骨骼轨道");
            if (tracks.Length > 0 && bones.Length > 0) throw new InvalidDataException($"{id} 不能混用 tracks 和 bones");
            bool clearance = schema == 2 && motion.TryGetProperty("keepHandsOutsideTorso", out var enabled) && enabled.GetBoolean();
            if (clearance && bones.Length == 0) throw new InvalidDataException($"{id} 的躯干避让需要全身骨骼轨道");
            DirectionTrack[]? armDirections = null;
            if (schema == 2 && motion.TryGetProperty("armDirections", out var aims))
            {
                armDirections = ReadDirections(aims, id, duration);
                if (armDirections.Length != BoneNames.Count || bones.Length == 0)
                    throw new InvalidDataException($"{id} 需要完整的双臂方向和全身骨骼轨道");
            }
            ContactTrack? footContacts = null;
            if (schema == 2 && motion.TryGetProperty("footContacts", out var contacts))
            {
                if (bones.Length == 0) throw new InvalidDataException($"{id} 的落脚轨道需要全身骨骼轨道");
                footContacts = ContactTrack.Read(contacts, duration);
            }
            clips.Add(id, new ActionClip(id, label, duration, fade, tracks, bones, clearance, armDirections, footContacts));
        }
        if (schema == 2 && root.TryGetProperty("sequences", out var sequences))
        {
            if (clips.Count + sequences.GetArrayLength() > 32) throw new InvalidDataException("动作和序列总数超过 32");
            var parts = new Dictionary<string, ActionClip>(clips, clips.Comparer);
            var used = new HashSet<string>(clips.Comparer);
            foreach (var sequence in sequences.EnumerateArray())
            {
                var (id, label) = ReadIdentity(sequence, clips);
                var ids = sequence.GetProperty("parts");
                if (ids.GetArrayLength() is < 2 or > 32) throw new InvalidDataException($"{id} 的分段数非法");
                var segments = new List<ActionClip>();
                foreach (var part in ids.EnumerateArray())
                {
                    string name = part.GetString() ?? "";
                    if (!parts.TryGetValue(name, out var clip) || clip.Bones.Length == 0 || !used.Add(name))
                        throw new InvalidDataException($"{id} 包含无效或重复使用的骨骼动作分段：{name}");
                    segments.Add(clip);
                }
                float duration = segments.Aggregate(0f, (time, clip) => time + clip.Duration);
                bool clearance = segments[0].KeepHandsOutsideTorso;
                if (segments.Any(clip => clip.KeepHandsOutsideTorso != clearance))
                    throw new InvalidDataException($"{id} 的各分段需要一致的躯干避让选项");
                clips.Add(id, new ActionClip(id, label, duration, segments[0].Fade,
                    Array.Empty<DirectionTrack>(), BoneTrack.Join(segments), clearance, JoinArmDirections(segments), ContactTrack.Join(segments)));
            }
        }
        return new ActionLibrary(clips);
    }

    private static (string Id, string? Label) ReadIdentity(JsonElement item, Dictionary<string, ActionClip> clips)
    {
        string id = item.GetProperty("id").GetString() ?? "";
        if (!ValidId.IsMatch(id) || clips.ContainsKey(id)) throw new InvalidDataException("动作 ID 非法或重复");
        string? label = item.TryGetProperty("label", out var value) ? value.GetString() : null;
        if (label != null && (string.IsNullOrWhiteSpace(label) || label.Length > 32 ||
            label.Any(c => char.IsControl(c) || c == '<' || c == '>')))
            throw new InvalidDataException($"{id} 的显示名非法");
        return (id, label);
    }

    private static DirectionTrack[] ReadDirections(JsonElement directions, string id, float duration)
    {
        var tracks = new SortedDictionary<ArmTrack, DirectionTrack>();
        foreach (var property in directions.EnumerateObject())
        {
            if (!BoneNames.TryGetValue(property.Name, out var bone) || tracks.ContainsKey(bone))
                throw new InvalidDataException($"{id} 的骨骼轨道非法或重复: {property.Name}");
            tracks.Add(bone, ParseTrack(bone, property.Value, duration));
        }
        return tracks.Values.ToArray();
    }

    private static DirectionTrack[]? JoinArmDirections(List<ActionClip> segments)
    {
        var first = segments[0].ArmDirections;
        if (segments.Any(clip => (clip.ArmDirections == null) != (first == null)))
            throw new InvalidDataException("各分段需要一致的双臂方向轨道");
        if (first == null) return null;
        var result = new DirectionTrack[first.Length];
        for (int i = 0; i < result.Length; i++)
        {
            float start = 0;
            var keys = new List<DirectionKey>();
            foreach (var clip in segments)
            {
                var track = clip.ArmDirections![i];
                if (keys.Count > 0 && Vector3.Dot(keys[^1].Direction, track.Keys[0].Direction) < 0.9999f)
                    throw new InvalidDataException("双臂方向在接缝处不连续");
                foreach (var key in track.Keys.Skip(keys.Count == 0 ? 0 : 1))
                    keys.Add(key with { Time = start + key.Time });
                start += clip.Duration;
            }
            result[i] = new DirectionTrack(first[i].Bone, keys.ToArray());
        }
        return result;
    }

    private static DirectionTrack ParseTrack(ArmTrack bone, JsonElement track, float duration)
    {
        int count = track.GetArrayLength();
        if (count is < 2 or > 600) throw new InvalidDataException("每条轨道须有 2–600 个关键帧");
        var keys = new DirectionKey[count];
        int index = 0;
        foreach (var frame in track.EnumerateArray())
        {
            if (frame.GetArrayLength() != 4) throw new InvalidDataException("关键帧必须为 [秒, x, y, z]");
            float time = Number(frame[0], 0f, duration);
            if (index == 0 ? time != 0 : time <= keys[index - 1].Time)
                throw new InvalidDataException("关键帧必须从 0 开始且按时间严格递增");
            var direction = new Vector3(Number(frame[1], -1, 1), Number(frame[2], -1, 1), Number(frame[3], -1, 1));
            if (direction.LengthSquared() < 0.01f) throw new InvalidDataException("骨骼方向不能接近零向量");
            direction = Vector3.Normalize(direction);
            if (index > 0 && Vector3.Dot(direction, keys[index - 1].Direction) < -0.99f)
                throw new InvalidDataException("相邻方向接近反向，请补一帧过渡");
            keys[index++] = new DirectionKey(time, direction);
        }
        if (keys[^1].Time != duration) throw new InvalidDataException("最后一帧必须等于动作时长");
        return new DirectionTrack(bone, keys);
    }

    internal static float Number(JsonElement item, float minimum, float maximum)
    {
        if (!item.TryGetSingle(out float value) || !float.IsFinite(value) || value < minimum || value > maximum)
            throw new InvalidDataException($"数值必须在 {minimum}–{maximum} 之间");
        return value;
    }
}
