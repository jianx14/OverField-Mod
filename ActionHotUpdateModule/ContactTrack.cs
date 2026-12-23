using System.Numerics;
using System.Text.Json;

namespace ActionHotUpdateModule;

internal sealed class ContactTrack
{
    private readonly (float Time, Vector2 Weight)[] _keys;

    private ContactTrack((float Time, Vector2 Weight)[] keys) => _keys = keys;

    internal Vector2 Sample(float time)
    {
        if (time <= 0f) return _keys[0].Weight;
        if (time >= _keys[^1].Time) return _keys[^1].Weight;
        int low = 0, high = _keys.Length - 1;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (_keys[middle].Time > time) high = middle;
            else low = middle;
        }
        var a = _keys[low];
        var b = _keys[high];
        return Vector2.Lerp(a.Weight, b.Weight, (time - a.Time) / (b.Time - a.Time));
    }

    internal static ContactTrack Read(JsonElement source, float duration)
    {
        if (source.GetArrayLength() is < 2 or > 901) throw new InvalidDataException("落脚轨道关键帧数量非法");
        var keys = new (float Time, Vector2 Weight)[source.GetArrayLength()];
        int index = 0;
        foreach (var key in source.EnumerateArray())
        {
            if (key.GetArrayLength() != 3) throw new InvalidDataException("落脚关键帧需要时间和左右脚权重");
            float time = ActionLibrary.Number(key[0], 0f, duration);
            if (index == 0 ? time != 0f : time <= keys[index - 1].Time)
                throw new InvalidDataException("落脚关键帧必须从零开始并按时间排序");
            keys[index++] = (time, new(ActionLibrary.Number(key[1], 0f, 1f), ActionLibrary.Number(key[2], 0f, 1f)));
        }
        if (keys[^1].Time != duration) throw new InvalidDataException("落脚轨道必须覆盖整个分段");
        return new(keys);
    }

    internal static ContactTrack? Join(List<ActionClip> segments)
    {
        bool enabled = segments[0].FootContacts != null;
        if (segments.Any(clip => (clip.FootContacts != null) != enabled))
            throw new InvalidDataException("各分段需要一致的落脚轨道");
        if (!enabled) return null;
        var keys = new List<(float Time, Vector2 Weight)>();
        float time = 0;
        foreach (var clip in segments)
        {
            var track = clip.FootContacts!;
            if (keys.Count > 0 && keys[^1].Weight != track._keys[0].Weight)
                throw new InvalidDataException("落脚轨道在接缝处不连续");
            foreach (var key in track._keys.Skip(keys.Count == 0 ? 0 : 1)) keys.Add((key.Time + time, key.Weight));
            time += clip.Duration;
        }
        return new(keys.ToArray());
    }
}
