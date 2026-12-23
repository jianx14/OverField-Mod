using System.Numerics;
using System.Text.Json;

namespace ActionHotUpdateModule;

internal readonly record struct BoneTarget(bool Humanoid, string Name)
{
    public override string ToString() => (Humanoid ? "human:" : "path:") + Name;

    internal static BoneTarget Read(string selector)
    {
        if (selector.StartsWith("human:", StringComparison.Ordinal))
        {
            string name = selector[6..];
            if (name.Length is >= 1 and <= 40 && name.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'))
                return new(true, name);
        }
        else if (selector.StartsWith("path:", StringComparison.Ordinal))
        {
            string path = selector[5..];
            if (path.Length <= 512 && !path.Any(c => char.IsControl(c) || c is '<' or '>' or '\\') &&
                path.Split('/').All(part => part.Length > 0 && part is not ("." or "..")))
                return new(false, path);
        }
        throw new InvalidDataException($"骨骼选择器非法：{selector}");
    }
}

internal sealed record BoneChannel<T>(float[] Times, T[] Values, Func<T, T, float, T> Interpolate)
{
    internal T Sample(float time)
    {
        int next = Array.BinarySearch(Times, time);
        if (next >= 0) return Values[next];
        next = ~next;
        if (next == 0) return Values[0];
        if (next == Times.Length) return Values[^1];
        float previous = Times[next - 1];
        return Interpolate(Values[next - 1], Values[next], (time - previous) / (Times[next] - previous));
    }
}

internal sealed record BoneTrack(BoneTarget Target, BoneChannel<Quaternion>? Rotation, BoneChannel<Vector3>? Offset)
{
    internal static BoneTrack[] Join(IReadOnlyList<ActionClip> segments)
    {
        var indexed = segments.Select(clip => clip.Bones.ToDictionary(bone => bone.Target)).ToArray();
        var targets = indexed[0].Keys;
        foreach (var part in indexed)
            if (part.Count != targets.Count || targets.Any(key => !part.ContainsKey(key)))
                throw new InvalidDataException("同一序列的动作必须使用相同的骨骼选择器");

        return targets.Select(target =>
        {
            var bones = indexed.Select(part => part[target]).ToArray();
            return new BoneTrack(target, JoinChannel(segments, bones.Select(bone => bone.Rotation).ToArray(),
                    Quaternion.Identity, Quaternion.Slerp), JoinChannel(segments, bones.Select(bone => bone.Offset).ToArray(),
                    Vector3.Zero, Vector3.Lerp));
        }).ToArray();
    }

    private static BoneChannel<T>? JoinChannel<T>(IReadOnlyList<ActionClip> segments, BoneChannel<T>?[] channels,
        T neutral, Func<T, T, float, T> interpolate)
    {
        if (channels.All(channel => channel == null)) return null;
        var times = new List<float>();
        var values = new List<T>();
        float start = 0;
        for (int i = 0; i < channels.Length; i++)
        {
            // Adjacent parts share a boundary key. Retain the later part's value.
            if (i != 0)
            {
                times.RemoveAt(times.Count - 1);
                values.RemoveAt(values.Count - 1);
            }
            if (channels[i] is { } channel)
            {
                foreach (float t in channel.Times) times.Add(start + t);
                values.AddRange(channel.Values);
            }
            else
            {
                times.Add(start);
                times.Add(start + segments[i].Duration);
                values.Add(neutral);
                values.Add(neutral);
            }
            start += segments[i].Duration;
        }
        return new(times.ToArray(), values.ToArray(), interpolate);
    }

    internal static BoneTrack[] ReadAll(JsonElement skeleton, float duration)
    {
        var result = new List<BoneTrack>();
        var seen = new HashSet<BoneTarget>();
        foreach (var property in skeleton.EnumerateObject())
        {
            var target = BoneTarget.Read(property.Name);
            if (!seen.Add(target) || result.Count >= 256)
                throw new InvalidDataException($"骨骼轨道重复或超过 256 条：{target}");

            BoneChannel<Quaternion>? rotation = null;
            BoneChannel<Vector3>? offset = null;
            foreach (var channel in property.Value.EnumerateObject())
            {
                switch (channel.Name)
                {
                    case "rotation" when rotation == null:
                        rotation = ReadChannel(channel.Value, duration, 5, ReadRotation, Quaternion.Slerp);
                        break;
                    case "offset" when offset == null:
                        offset = ReadChannel(channel.Value, duration, 4, ReadOffset, Vector3.Lerp);
                        break;
                    default:
                        throw new InvalidDataException($"{target} 的通道非法或重复：{channel.Name}");
                }
            }
            if (rotation == null && offset == null) throw new InvalidDataException($"{target} 没有动作通道");
            result.Add(new(target, rotation, offset));
        }
        return result.ToArray();
    }

    private static BoneChannel<T> ReadChannel<T>(JsonElement data, float duration, int keyWidth,
        Func<JsonElement, T> convert, Func<T, T, float, T> interpolate)
    {
        int count = data.GetArrayLength();
        if (count is < 2 or > 600) throw new InvalidDataException("每条骨骼通道须有 2–600 个关键帧");
        var times = new float[count];
        var values = new T[count];
        int index = 0;
        foreach (var key in data.EnumerateArray())
        {
            if (key.GetArrayLength() != keyWidth) throw new InvalidDataException("骨骼关键帧的分量个数非法");
            float time = ActionLibrary.Number(key[0], 0f, duration);
            if (index == 0 ? time != 0 : time <= times[index - 1])
                throw new InvalidDataException("骨骼关键帧必须从 0 开始且按时间严格递增");
            times[index] = time;
            values[index++] = convert(key);
        }
        if (times[^1] != duration) throw new InvalidDataException("骨骼末帧必须等于动作时长");
        return new(times, values, interpolate);
    }

    private static Quaternion ReadRotation(JsonElement key)
    {
        var q = new Quaternion(ActionLibrary.Number(key[1], -1, 1), ActionLibrary.Number(key[2], -1, 1),
            ActionLibrary.Number(key[3], -1, 1), ActionLibrary.Number(key[4], -1, 1));
        if (q.LengthSquared() < 0.01f) throw new InvalidDataException("四元数不能接近零");
        return Quaternion.Normalize(q);
    }

    private static Vector3 ReadOffset(JsonElement key) => new(ActionLibrary.Number(key[1], -5, 5),
        ActionLibrary.Number(key[2], -5, 5), ActionLibrary.Number(key[3], -5, 5));
}
