using Il2Cpp;
using Il2CppInutan;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ActionHotUpdateModule;

internal sealed class CharacterPose
{
    private readonly Unit _unit;
    private readonly Transform _model;
    private readonly int _scene;
    private readonly Segment[] _segments;
    private readonly SkeletonPose _skeleton;
    internal string BindingSummary => _skeleton.Count == 0 && _skeleton.Missing == 0 ? "" :
        $"，骨骼绑定 {_skeleton.Count}/{_skeleton.Count + _skeleton.Missing}，其中 {_skeleton.EstimatedRestCount} 条使用估算初始姿势" +
        (_skeleton.HasArmDirections ? "，双臂方向重定向已启用" : "") +
        (_skeleton.ClearanceFrames.HasValue ? "，手部躯干避让已启用" : "") +
        (_skeleton.HasGrounding ? "，脚底贴地已启用" : "") + _skeleton.TailBindingSummary;
    internal string CorrectionSummary => _skeleton.ClearanceSummary + _skeleton.GroundingSummary + _skeleton.TailSummary;

    private CharacterPose(Unit unit, Transform model, Segment[] segments, SkeletonPose skeleton)
    {
        _unit = unit;
        _model = model;
        _segments = segments;
        _skeleton = skeleton;
        _scene = SceneManager.GetActiveScene().handle;
    }

    public static CharacterPose Bind(ActionClip clip, Unit? target = null)
    {
        var unit = target ?? ScenePlayers.LocalUnit;
        var model = unit?.UnitScripts?.UnitRoot_Model?.transform;
        if (unit == null || model == null || !model.gameObject.activeInHierarchy)
            throw new InvalidOperationException("角色模型尚未加载，请进入场景后再播放");

        var animator = unit!.UnitScripts.mAnimator;
        var bones = new Dictionary<string, Transform>(StringComparer.Ordinal);
        foreach (var bone in model!.GetComponentsInChildren<Transform>(true))
            bones.TryAdd(bone.name, bone);

        var segments = new List<Segment>();
        foreach (var track in clip.Tracks)
        {
            (HumanBodyBones from, HumanBodyBones to, string side, string start, string end) = track.Bone switch
            {
                ArmTrack.LeftUpper => (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, "L", "UpperArm", "Forearm"),
                ArmTrack.LeftLower => (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, "L", "Forearm", "Hand"),
                ArmTrack.RightUpper => (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, "R", "UpperArm", "Forearm"),
                ArmTrack.RightLower => (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, "R", "Forearm", "Hand"),
                _ => throw new ArgumentOutOfRangeException()
            };
            bones.TryGetValue($"Bip001 {side} {start}", out var joint);
            bones.TryGetValue($"Bip001 {side} {end}", out var child);
            if ((joint == null || child == null) && animator != null && animator.isInitialized && animator.isHuman)
            {
                joint = animator.GetBoneTransform(from);
                child = animator.GetBoneTransform(to);
            }
            if (joint == null || child == null || joint == child || !joint!.IsChildOf(model) || !child!.IsChildOf(joint))
                throw new InvalidOperationException($"角色缺少可用的 {track.Bone} 骨骼链");
            segments.Add(new Segment(track, joint, child));
        }
        var skeleton = SkeletonPose.Bind(clip, model, animator, bones);
        if (segments.Count == 0 && skeleton.Count == 0)
            throw new InvalidOperationException("当前角色没有该动作需要的骨骼");
        return new CharacterPose(unit, model, segments.ToArray(), skeleton);
    }

    public bool IsCurrent(Unit? target = null)
    {
        var unit = target ?? ScenePlayers.LocalUnit;
        return unit != null && unit.Pointer == _unit.Pointer && _model != null && _model.gameObject.activeInHierarchy &&
               unit.UnitScripts?.UnitRoot_Model?.transform == _model && SceneManager.GetActiveScene().handle == _scene &&
               _segments.All(segment => segment.IsLive) && _skeleton.IsLive;
    }

    public bool Apply(float time, float weight)
    {
        if (weight <= 0f) return false;
        var facing = _model.rotation;
        bool wrote = _skeleton.Apply(time, weight);
        foreach (var segment in _segments)
        {
            var direction = segment.Track.Sample(time);
            wrote |= segment.Apply(facing * new Vector3(direction.X, direction.Y, direction.Z), weight);
        }
        return wrote;
    }

    public void Restore()
    {
        for (int i = _segments.Length - 1; i >= 0; i--) _segments[i].Restore();
        _skeleton.Restore();
    }

    private sealed class Segment
    {
        private readonly Transform _joint;
        private readonly Transform _child;
        private Quaternion _original;
        private Quaternion _applied;
        private bool _hasWrite;

        public Segment(DirectionTrack track, Transform joint, Transform child)
        {
            Track = track;
            _joint = joint;
            _child = child;
        }

        public DirectionTrack Track { get; }
        public bool IsLive => _joint != null && _child != null && _child.gameObject.activeInHierarchy;

        public bool Apply(Vector3 target, float weight)
        {
            var current = _child.position - _joint.position;
            if (current.sqrMagnitude < 0.000001f) return false;
            _original = _joint.localRotation;
            _joint.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(current, target), weight) * _joint.rotation;
            _applied = _joint.localRotation;
            _hasWrite = true;
            return true;
        }

        public void Restore()
        {
            if (!_hasWrite) return;
            _hasWrite = false;
            // Keep any newer local rotation already written by the game.
            if (_joint != null && Math.Abs(Quaternion.Dot(_joint.localRotation, _applied)) > 0.999999f)
                _joint.localRotation = _original;
        }
    }
}
