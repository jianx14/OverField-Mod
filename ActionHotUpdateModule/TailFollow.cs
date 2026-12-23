using MelonLoader;
using UnityEngine;

namespace ActionHotUpdateModule;

internal sealed class TailFollow
{
    private readonly Transform _hips, _mount, _outfit;
    private Vector3 _hipRelativePosition, _previousPosition, _writtenPosition;
    private Quaternion _hipRelativeRotation, _previousRotation, _writtenRotation;
    private bool _captured, _written;

    internal int Frames { get; private set; }
    internal float PeakShift { get; private set; }
    internal string MountName => _mount.name;

    private TailFollow(Transform hips, Transform mount, Transform outfit)
    {
        _hips = hips;
        _mount = mount;
        _outfit = outfit;
    }

    internal static TailFollow? Bind(Transform hips)
    {
        var rigRoot = hips.parent;
        if (rigRoot == null || rigRoot.name != "Bip001") return null;
        var socket = rigRoot.Find("Pelvis");
        if (socket == null || socket == hips) return null;
        var outfit = socket.Find("Fashion_63@pend_pelvis_avatar");
        if (outfit == null) return null;

        // Match the deforming bones across LODs. Moving only a skinned renderer's Transform
        // will not carry its vertices when the skin is bound to a separate bone hierarchy.
        bool needsFollow = false;
        bool sharesSocket = false;
        foreach (var renderer in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!renderer.name.StartsWith("fas_63_pend_pelvis", StringComparison.Ordinal)) continue;
            foreach (var bone in renderer.bones)
            {
                if (bone == null || bone == hips || bone.IsChildOf(hips)) continue;
                if (bone != socket && !bone.IsChildOf(socket))
                {
                    MelonLogger.Warning($"[Action] 尾饰骨骼 {bone.name} 位于 Pelvis 挂点之外，未绑定尾饰跟随");
                    return null;
                }
                needsFollow = true;
                sharesSocket |= bone != outfit && !bone.IsChildOf(outfit);
            }
        }
        return needsFollow ? new(hips, sharesSocket ? socket : outfit, outfit) : null;
    }

    internal void Capture()
    {
        _captured = _mount != null && _outfit != null && _outfit.gameObject.activeInHierarchy;
        if (!_captured) return;
        _hipRelativePosition = _hips.InverseTransformPoint(_mount!.position);
        _hipRelativeRotation = Quaternion.Inverse(_hips.rotation) * _mount.rotation;
    }

    internal void Apply()
    {
        if (!_captured) return;
        _captured = false;
        var position = _hips.TransformPoint(_hipRelativePosition);
        var rotation = _hips.rotation * _hipRelativeRotation;
        float shift = Vector3.Distance(_mount.position, position);
        if (shift < 1e-5f && Math.Abs(Quaternion.Dot(_mount.rotation, rotation)) > 0.9999999f) return;

        _previousPosition = _mount.localPosition;
        _previousRotation = _mount.localRotation;
        _mount.SetPositionAndRotation(position, rotation);
        _writtenPosition = _mount.localPosition;
        _writtenRotation = _mount.localRotation;
        _written = true;
        Frames++;
        PeakShift = Math.Max(PeakShift, shift);
    }

    internal void Restore()
    {
        _captured = false;
        if (!_written) return;
        _written = false;
        if (_mount == null) return;
        if ((_mount.localPosition - _writtenPosition).sqrMagnitude < 1e-10f)
            _mount.localPosition = _previousPosition;
        if (Math.Abs(Quaternion.Dot(_mount.localRotation, _writtenRotation)) > 0.999999f)
            _mount.localRotation = _previousRotation;
    }
}
