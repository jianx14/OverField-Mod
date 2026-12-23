using UnityEngine;

namespace ActionHotUpdateModule;

internal sealed class SkeletonPose
{
    private readonly BoundBone[] _bones;
    private readonly TorsoClearance? _clearance;
    private readonly FootGrounding? _grounding;
    private readonly TailFollow? _tail;
    internal int Count => _bones.Length;
    internal int Missing { get; }
    internal int EstimatedRestCount { get; }
    internal int? ClearanceFrames => _clearance?.CorrectedFrames;
    internal string ClearanceSummary => _clearance?.CorrectedFrames is int count
        ? $"，手部躯干避让 {count} 帧，躯干包络残余 {_clearance.ResidualFrames} 帧" +
          (_clearance.ResidualFrames > 0 ? $"（最深 {_clearance.PeakResidual:F3} 游戏单位，{_clearance.PeakResidualTime:F2} 秒，{_clearance.PeakResidualSide}）" : "")
        : "";
    internal bool HasArmDirections => _clearance?.HasArmDirections ?? false;
    internal bool HasGrounding => _grounding != null;
    internal string GroundingSummary => _grounding == null ? "" :
        $"，落脚修正 {_grounding.CorrectedFrames} 帧，膝盖反弯修正 {_grounding.ReverseKneeFrames} 帧，物理地面命中 {_grounding.RaycastFrames} 帧，最大鞋底估算偏差 {_grounding.PeakSoleError:F3}（{_grounding.PeakSoleErrorTime:F2} 秒）";
    internal string TailBindingSummary => _tail == null ? "" : $"，Fashion_63 尾饰跟随已启用（{_tail.MountName}）";
    internal string TailSummary => _tail == null ? "" : $"，尾饰跟随 {_tail.Frames} 帧，最大位移 {_tail.PeakShift:F3}";
    internal bool IsLive => _bones.All(bone => bone.Joint != null) && (_clearance?.IsLive ?? true) && (_grounding?.IsLive ?? true);

    private SkeletonPose(BoundBone[] bones, int missing, int estimatedRestCount, TorsoClearance? clearance = null,
        FootGrounding? grounding = null, TailFollow? tail = null)
    {
        _bones = bones;
        Missing = missing;
        EstimatedRestCount = estimatedRestCount;
        _clearance = clearance;
        _grounding = grounding;
        _tail = tail;
    }

    internal static SkeletonPose Bind(ActionClip clip, Transform model, Animator? animator,
        Dictionary<string, Transform> namedBones)
    {
        var tracks = clip.Bones;
        if (tracks.Length == 0) return new(Array.Empty<BoundBone>(), 0, 0);
        var rig = new RestPose(model, animator);
        var used = new HashSet<int>();
        var result = new List<BoundBone>();
        int estimatedRestCount = 0;
        foreach (var track in tracks)
        {
            var joint = track.Target.Humanoid
                ? FindHumanBone(track.Target.Name, animator, namedBones)
                : FindPath(model, track.Target.Name);
            if (joint == null || joint == model || !joint!.IsChildOf(model)) continue;
            if (!used.Add(joint.GetInstanceID())) throw new InvalidOperationException($"同一个关节匹配到多个轨道：{track.Target}");
            var state = rig.Get(joint);
            if (state.Estimated) estimatedRestCount++;
            result.Add(new BoundBone(track, joint, state.LocalRotation, state.LocalPosition,
                state.ParentFrame, state.ParentMatrix.inverse));
        }
        Transform? Find(HumanBodyBones bone)
        {
            var joint = FindHumanBone(bone.ToString(), animator, namedBones);
            return joint != null && joint != model && joint.IsChildOf(model) ? joint : null;
        }
        var clearance = TorsoClearance.Bind(model, Find, clip);
        (Vector3 Position, Quaternion Rotation) Rest(Transform joint)
        {
            var state = rig.Get(joint);
            return (model.TransformPoint(state.Matrix.MultiplyPoint3x4(Vector3.zero)), model.rotation * state.Frame);
        }
        var grounding = FootGrounding.Bind(model, Find, Rest, clip.FootContacts);
        var hips = Find(HumanBodyBones.Hips);
        var tail = hips != null && used.Contains(hips.GetInstanceID()) ? TailFollow.Bind(hips) : null;
        return new(result.ToArray(), tracks.Length - result.Count, estimatedRestCount, clearance, grounding, tail);
    }

    private static Transform? FindHumanBone(string name, Animator? animator, Dictionary<string, Transform> namedBones)
    {
        if (!Enum.TryParse<HumanBodyBones>(name, out var human) || human == HumanBodyBones.LastBone)
            throw new InvalidOperationException($"未知 Humanoid 骨骼：{name}");
        if (animator != null && animator.isInitialized && animator.isHuman)
        {
            var joint = animator.GetBoneTransform(human);
            if (joint != null) return joint;
        }
        string? fallback = BipName(human);
        return fallback != null && namedBones.TryGetValue(fallback, out var transform) ? transform : null;
    }

    private static Transform? FindPath(Transform model, string path)
    {
        var parent = model;
        foreach (string part in path.Split('/'))
        {
            Transform? found = null;
            for (int i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i);
                if (!string.Equals(child.name, part, StringComparison.Ordinal)) continue;
                if (found != null) throw new InvalidOperationException($"骨骼路径不唯一：{path}");
                found = child;
            }
            if (found == null) return null;
            parent = found!;
        }
        return parent;
    }

    private static string? BipName(HumanBodyBones human)
    {
        string? center = human switch
        {
            HumanBodyBones.Hips => "Pelvis", HumanBodyBones.Spine => "Spine", HumanBodyBones.Chest => "Spine1",
            HumanBodyBones.UpperChest => "Spine2", HumanBodyBones.Neck => "Neck", HumanBodyBones.Head => "Head", _ => null
        };
        if (center != null) return "Bip001 " + center;
        var name = human.ToString();
        bool left = name.StartsWith("Left", StringComparison.Ordinal);
        if (!left && !name.StartsWith("Right", StringComparison.Ordinal)) return null;
        string limb = name[(left ? 4 : 5)..];
        string? segment = limb switch
        {
            "Shoulder" => "Clavicle", "UpperArm" => "UpperArm", "LowerArm" => "Forearm", "Hand" => "Hand",
            "UpperLeg" => "Thigh", "LowerLeg" => "Calf", "Foot" => "Foot", "Toes" => "Toe0", _ => FingerName(limb)
        };
        return segment == null ? null : $"Bip001 {(left ? "L" : "R")} {segment}";
    }

    private static string? FingerName(string limb)
    {
        string[] fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
        for (int i = 0; i < fingers.Length; i++)
        {
            if (!limb.StartsWith(fingers[i], StringComparison.Ordinal)) continue;
            return limb[fingers[i].Length..] switch
            {
                "Proximal" => $"Finger{i}", "Intermediate" => $"Finger{i}1", "Distal" => $"Finger{i}2", _ => null
            };
        }
        return null;
    }

    internal bool Apply(float time, float weight)
    {
        _tail?.Capture();
        foreach (var bone in _bones) bone.Apply(time, weight);
        _grounding?.Apply(time, weight);
        _clearance?.Apply(time, weight);
        _tail?.Apply();
        return _bones.Length != 0;
    }

    internal void Restore()
    {
        _tail?.Restore();
        _clearance?.Restore();
        _grounding?.Restore();
        foreach (var bone in _bones) bone.Restore();
    }

    private readonly record struct RestTransform(Quaternion Rotation, Vector3 Position, Vector3 Scale, string ParentName);

    private readonly record struct RestState(Quaternion LocalRotation, Vector3 LocalPosition,
        Quaternion ParentFrame, Matrix4x4 ParentMatrix, Quaternion Frame, Matrix4x4 Matrix, bool Estimated);

    private sealed class RestPose
    {
        private readonly Dictionary<string, RestTransform> _avatar = new(StringComparer.Ordinal);
        private readonly Dictionary<int, RestState> _computed = new();
        private readonly Transform _model;
        private Dictionary<int, RestTransform>? _mesh;

        internal RestPose(Transform model, Animator? animator)
        {
            _model = model;
            _computed.Add(model.GetInstanceID(), new(Quaternion.identity, Vector3.zero, Quaternion.identity, Matrix4x4.identity,
                Quaternion.identity, Matrix4x4.identity, false));
            var avatar = animator != null ? animator.avatar : null;
            if (avatar == null || !avatar!.isValid || !avatar.isHuman) return;
            var skeleton = avatar.humanDescription.skeleton;
            if (skeleton == null) return;
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            foreach (var bone in skeleton)
            {
                if (bone == null || string.IsNullOrEmpty(bone.name)) continue;
                if (!_avatar.TryAdd(bone.name, new(bone.rotation, bone.position, bone.scale, bone.parentName)))
                    ambiguous.Add(bone.name);
            }
            foreach (string name in ambiguous) _avatar.Remove(name);
        }

        internal RestState Get(Transform joint)
        {
            int id = joint.GetInstanceID();
            if (_computed.TryGetValue(id, out var state)) return state;
            var parent = joint.parent!;
            var ancestor = Get(parent);
            bool hasRest = _avatar.TryGetValue(joint.name, out var rest) &&
                (string.IsNullOrEmpty(rest.ParentName) || rest.ParentName == parent.name);
            if (!hasRest) hasRest = (_mesh ??= ReadMeshRest()).TryGetValue(id, out rest);
            if (!hasRest) rest = new(joint.localRotation, joint.localPosition, joint.localScale, parent.name);
            state = new(rest.Rotation, rest.Position, ancestor.Frame, ancestor.Matrix, ancestor.Frame * rest.Rotation,
                ancestor.Matrix * Matrix4x4.TRS(rest.Position, rest.Rotation, rest.Scale), !hasRest || ancestor.Estimated);
            _computed.Add(id, state);
            return state;
        }

        private Dictionary<int, RestTransform> ReadMeshRest()
        {
            var result = new Dictionary<int, RestTransform>();
            foreach (var renderer in _model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = renderer.sharedMesh;
                if (mesh == null) continue;
                var bones = renderer.bones;
                var bindPoses = mesh!.bindposes;
                if (bones == null || bindPoses == null || bones.Length != bindPoses.Length) continue;
                var index = new Dictionary<int, int>();
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] is { } bone && bone != null) index.TryAdd(bone.GetInstanceID(), i);
                }

                for (int i = 0; i < bones.Length; i++)
                {
                    var bone = bones[i];
                    if (bone == null || result.ContainsKey(bone!.GetInstanceID())) continue;
                    var parent = bone.parent;
                    if (parent == null || !index.TryGetValue(parent!.GetInstanceID(), out int parentIndex)) continue;
                    // Bind matrices are inverse bone transforms in the same mesh space.
                    var local = bindPoses[parentIndex] * bindPoses[i].inverse;
                    var scale = local.lossyScale;
                    if (scale.x <= 1e-6f || scale.y <= 1e-6f || scale.z <= 1e-6f) continue;
                    result.Add(bone.GetInstanceID(), new(local.rotation, local.GetColumn(3), scale, parent.name));
                }
            }
            return result;
        }
    }

    private sealed class BoundBone
    {
        private readonly BoneTrack _track;
        private readonly Quaternion _restRotation, _parentFrame, _toParent;
        private readonly Vector3 _restPosition;
        private readonly Matrix4x4 _modelToRestParent;
        private Quaternion _previousRotation, _writtenRotation;
        private Vector3 _previousPosition, _writtenPosition;
        private bool _hasRotation, _hasPosition;
        internal Transform Joint { get; }

        internal BoundBone(BoneTrack track, Transform joint, Quaternion restRotation, Vector3 restPosition,
            Quaternion parentFrame, Matrix4x4 modelToRestParent)
        {
            _track = track;
            Joint = joint;
            _restRotation = restRotation;
            _restPosition = restPosition;
            _parentFrame = parentFrame;
            _toParent = Quaternion.Inverse(parentFrame);
            _modelToRestParent = modelToRestParent;
        }

        internal void Apply(float time, float weight)
        {
            if (_track.Rotation != null)
            {
                var sample = _track.Rotation.Sample(time);
                var target = _toParent * new Quaternion(sample.X, sample.Y, sample.Z, sample.W) * _parentFrame * _restRotation;
                _previousRotation = Joint.localRotation;
                _writtenRotation = Quaternion.Slerp(_previousRotation, target, weight);
                Joint.localRotation = _writtenRotation;
                _hasRotation = true;
            }
            if (_track.Offset != null)
            {
                var sample = _track.Offset.Sample(time);
                var offset = _modelToRestParent.MultiplyVector(new Vector3(sample.X, sample.Y, sample.Z));
                _previousPosition = Joint.localPosition;
                _writtenPosition = Vector3.Lerp(_previousPosition, _restPosition + offset, weight);
                Joint.localPosition = _writtenPosition;
                _hasPosition = true;
            }
        }

        internal void Restore()
        {
            if (Joint != null)
            {
                if (_hasRotation && Math.Abs(Quaternion.Dot(Joint.localRotation, _writtenRotation)) > 0.999999f)
                    Joint.localRotation = _previousRotation;
                if (_hasPosition && (Joint.localPosition - _writtenPosition).sqrMagnitude < 1e-10f)
                    Joint.localPosition = _previousPosition;
            }
            _hasRotation = _hasPosition = false;
        }
    }
}
