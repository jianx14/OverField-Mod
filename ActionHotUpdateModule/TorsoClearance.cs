using UnityEngine;
using Numerics = System.Numerics;

namespace ActionHotUpdateModule;

internal sealed class TorsoClearance
{
    private readonly Transform _hips;
    private readonly Arm _left, _right;
    private readonly float _forwardSign;
    private readonly bool _keepHandsOutsideTorso;
    private readonly DirectionTrack[]? _aims;

    private TorsoClearance(Transform hips, Arm left, Arm right, float forwardSign, ActionClip clip)
    {
        _hips = hips;
        _left = left;
        _right = right;
        _forwardSign = forwardSign;
        _keepHandsOutsideTorso = clip.KeepHandsOutsideTorso;
        _aims = clip.ArmDirections;
    }

    internal bool IsLive => _hips != null && _left.IsLive && _right.IsLive;
    private int _correctedFrames;
    internal int? CorrectedFrames => _keepHandsOutsideTorso ? _correctedFrames : null;
    internal int ResidualFrames { get; private set; }
    internal float PeakResidual { get; private set; }
    internal float PeakResidualTime { get; private set; }
    internal string PeakResidualSide { get; private set; } = "";
    internal bool HasArmDirections => _aims != null;

    internal static TorsoClearance? Bind(Transform model, Func<HumanBodyBones, Transform?> find, ActionClip clip)
    {
        if (!clip.KeepHandsOutsideTorso && clip.ArmDirections == null) return null;
        var hips = find(HumanBodyBones.Hips);
        var left = Arm.Bind(find, true);
        var right = Arm.Bind(find, false);
        if (hips == null || left == null || right == null) return null;
        var span = right.Shoulder.position - left.Shoulder.position;
        var up = (right.Shoulder.position + left.Shoulder.position) * 0.5f - hips.position;
        var normal = Vector3.Cross(span, up).normalized;
        Vector3 ToeDirection(HumanBodyBones footName, HumanBodyBones toeName)
        {
            var foot = find(footName);
            var toe = find(toeName);
            return foot != null && toe != null ? (toe.position - foot.position).normalized : Vector3.zero;
        }
        var toes = ToeDirection(HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes) +
                   ToeDirection(HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
        float facing = Vector3.Dot(normal, toes);
        if (Math.Abs(facing) < 0.35f) facing = Vector3.Dot(normal, model.forward);
        float sign = facing >= 0 ? 1f : -1f;
        return new(hips, left, right, sign, clip);
    }

    internal void Apply(float time, float weight)
    {
        var hips = _hips.position;
        var left = _left.Shoulder.position;
        var right = _right.Shoulder.position;
        var span = right - left;
        var torso = (left + right) * 0.5f - hips;
        float width = span.magnitude, height = torso.magnitude;
        if (height < 0.01f || width < 0.01f) return;
        var up = torso / height;
        var front = Vector3.Cross(span, up).normalized * _forwardSign;
        if (front.sqrMagnitude < 0.5f) return;
        var side = Vector3.Cross(up, front) * _forwardSign;
        if (_aims != null)
        {
            Vector3 Direction(ArmTrack bone)
            {
                var v = _aims[(int)bone].Sample(time);
                return side * v.X + up * v.Y + front * v.Z;
            }
            _left.Aim(Direction(ArmTrack.LeftUpper), Direction(ArmTrack.LeftLower), weight);
            _right.Aim(Direction(ArmTrack.RightUpper), Direction(ArmTrack.RightLower), weight);
        }
        if (!_keepHandsOutsideTorso) return;
        // Two overlapping volumes cover the chest and hips without tapering at the waist.
        var chest = new Ellipsoid(hips + torso * 0.71f, side, up, front, width * 0.64f, height * 0.55f, width * 0.57f);
        var abdomen = new Ellipsoid(hips + torso * 0.15f, side, up, front, width * 0.60f, height * 0.59f, width * 0.54f);
        bool leftCorrected = _left.Apply(chest, abdomen, weight, out float leftResidual);
        bool rightCorrected = _right.Apply(chest, abdomen, weight, out float rightResidual);
        if (leftCorrected || rightCorrected) _correctedFrames++;
        float residual = Math.Max(leftResidual, rightResidual);
        if (weight >= 0.95f && residual > width * 0.01f)
        {
            ResidualFrames++;
            if (residual > PeakResidual)
            {
                PeakResidual = residual;
                PeakResidualTime = time;
                PeakResidualSide = leftResidual >= rightResidual ? "左臂" : "右臂";
            }
        }
    }

    internal void Restore()
    {
        _left.Restore();
        _right.Restore();
    }

    private readonly record struct Ellipsoid(Vector3 Center, Vector3 Side, Vector3 Up, Vector3 Front,
        float Width, float Height, float Depth)
    {
        internal void Measure(Vector3 point, ref float push, ref float depth)
        {
            var p = point - Center;
            Numerics.Vector3 normalized = new(Vector3.Dot(Side, p) / Width, Vector3.Dot(Up, p) / Height, Vector3.Dot(Front, p) / Depth);
            push = Math.Max(push, Depth * ArmClearanceMath.ForwardClearance(normalized));
            depth = Math.Max(depth, Math.Min(Width, Math.Min(Height, Depth)) * ArmClearanceMath.InteriorDepth(normalized));
        }
    }

    private sealed class Arm
    {
        internal Transform Shoulder { get; }
        private readonly Transform _elbow, _wrist;
        private readonly (Transform Joint, Transform? Parent)[] _fingers;
        private RotationWrite _upperWrite, _lowerWrite, _handWrite;

        private Arm(Transform shoulder, Transform elbow, Transform wrist, (Transform, Transform?)[] fingers)
        {
            Shoulder = shoulder;
            _elbow = elbow;
            _wrist = wrist;
            _fingers = fingers;
        }

        internal bool IsLive => Shoulder != null && _elbow != null && _wrist != null;

        internal static Arm? Bind(Func<HumanBodyBones, Transform?> find, bool left)
        {
            var shoulder = find(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            var elbow = find(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            var wrist = find(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            if (shoulder == null || elbow == null || wrist == null || elbow == shoulder || wrist == elbow ||
                !elbow.IsChildOf(shoulder) || !wrist.IsChildOf(elbow)) return null;

            var fingers = new List<(Transform, Transform?)>();
            string side = left ? "Left" : "Right";
            foreach (string finger in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
            {
                for (int i = 0; i < 3; i++)
                {
                    string jointName = i switch { 0 => "Proximal", 1 => "Intermediate", _ => "Distal" };
                    var joint = find(Enum.Parse<HumanBodyBones>(side + finger + jointName));
                    if (joint == null || joint == wrist || !joint.IsChildOf(wrist)) break;
                    fingers.Add((joint, i > 0 ? joint.parent : null));
                }
            }
            return new(shoulder, elbow, wrist, fingers.ToArray());
        }

        internal void Aim(Vector3 upper, Vector3 lower, float weight)
        {
            AimSegment(Shoulder, _elbow, upper, weight, ref _upperWrite);
            AimSegment(_elbow, _wrist, lower, weight, ref _lowerWrite);
        }

        private static void AimSegment(Transform joint, Transform child, Vector3 direction, float weight, ref RotationWrite write)
        {
            var current = child.position - joint.position;
            if (current.sqrMagnitude < 1e-8f) return;
            var swing = Quaternion.FromToRotation(current, direction);
            write.Set(joint, Quaternion.Slerp(Quaternion.identity, swing, weight) * joint.rotation);
        }

        private (float Push, float Depth) Measure(Ellipsoid chest, Ellipsoid abdomen)
        {
            var elbow = _elbow.position;
            var wrist = _wrist.position;
            float push = 0f, depth = 0f;
            void Sample(Vector3 point)
            {
                chest.Measure(point, ref push, ref depth);
                abdomen.Measure(point, ref push, ref depth);
            }

            Sample(wrist);
            Sample(Vector3.Lerp(elbow, wrist, 0.5f));
            Sample(Vector3.Lerp(elbow, wrist, 0.75f));
            if (_fingers.Length == 0) Sample(wrist + (wrist - elbow) * 0.25f);
            foreach (var (joint, parent) in _fingers)
            {
                if (joint == null) continue;
                var knuckle = joint.position;
                Sample(knuckle);
                if (parent != null) Sample(knuckle + (knuckle - parent.position) * 0.8f);
                else Sample((knuckle + wrist) * 0.5f);
            }
            return (push, depth);
        }

        internal bool Apply(Ellipsoid chest, Ellipsoid abdomen, float weight, out float residual)
        {
            var measured = Measure(chest, abdomen);
            var shoulder = Shoulder.position;
            var handRotation = _wrist.rotation;
            bool corrected = false;
            int passes = weight >= 0.95f ? 3 : 1;
            for (int i = 0; i < passes && measured.Push > chest.Depth * 0.005f; i++)
            {
                var elbow = _elbow.position;
                var wrist = _wrist.position;
                var previousUpper = Shoulder.rotation;
                var previousLower = _elbow.rotation;
                var target = wrist + chest.Front * (measured.Push * weight);
                if (!ArmClearanceMath.Solve(ToNumerics(shoulder), ToNumerics(elbow), ToNumerics(wrist), ToNumerics(target),
                        ToNumerics(chest.Front), out var newElbow, out var newWrist)) break;

                _upperWrite.Set(Shoulder, Quaternion.FromToRotation(elbow - shoulder, ToUnity(newElbow) - shoulder) * previousUpper);
                _lowerWrite.Set(_elbow, Quaternion.FromToRotation(_wrist.position - _elbow.position, ToUnity(newWrist) - _elbow.position) * _elbow.rotation);
                _handWrite.Set(_wrist, handRotation);

                var next = Measure(chest, abdomen);
                if (next.Depth > measured.Depth + chest.Depth * 0.001f ||
                    (i > 0 && next.Depth >= measured.Depth && next.Push >= measured.Push))
                {
                    _upperWrite.Set(Shoulder, previousUpper);
                    _lowerWrite.Set(_elbow, previousLower);
                    _handWrite.Set(_wrist, handRotation);
                    break;
                }
                measured = next;
                corrected = true;
            }
            residual = measured.Depth;
            return corrected;
        }

        internal void Restore()
        {
            _handWrite.Restore(_wrist);
            _lowerWrite.Restore(_elbow);
            _upperWrite.Restore(Shoulder);
        }
    }

    private struct RotationWrite
    {
        private Quaternion _before, _written;
        private bool _active;

        internal void Set(Transform joint, Quaternion rotation)
        {
            if (!_active) _before = joint.localRotation;
            joint.rotation = rotation;
            _written = joint.localRotation;
            _active = true;
        }

        internal void Restore(Transform joint)
        {
            if (_active && joint != null && Math.Abs(Quaternion.Dot(joint.localRotation, _written)) > 0.999999f)
                joint.localRotation = _before;
            _active = false;
        }
    }

    private static Numerics.Vector3 ToNumerics(Vector3 v) => new(v.x, v.y, v.z);
    private static Vector3 ToUnity(Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
