using UnityEngine;
using Numerics = System.Numerics;

namespace ActionHotUpdateModule;

internal sealed class FootGrounding
{
    private readonly Transform _model, _hips;
    private readonly Foot _left, _right;
    private readonly ContactTrack _contacts;
    private readonly float _groundOffset, _soleOffset, _legLength;
    private readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> _hits = new(16);
    private Vector3 _priorHips, _writtenHips;
    private bool _movedHips;
    private float _lastTime = -1f, _hipDelta;

    private FootGrounding(Transform model, Transform hips, Foot left, Foot right, ContactTrack contacts)
    {
        _model = model;
        _hips = hips;
        _left = left;
        _right = right;
        _contacts = contacts;
        _legLength = (left.Length + right.Length) / 2f;
        var toe = left.Toe.position.y <= right.Toe.position.y ? left.Toe.position : right.Toe.position;
        float floor = TryFloor(toe, toe.y, out var hit, out _) ? hit : toe.y;
        _groundOffset = floor - model.position.y;
        _soleOffset = Math.Clamp(toe.y - floor, 0f, _legLength * 0.065f);
        left.CalibrateSole(floor + _soleOffset, model.forward);
        right.CalibrateSole(floor + _soleOffset, model.forward);
    }

    internal bool IsLive => _model != null && _hips != null && _left.IsLive && _right.IsLive;
    internal int CorrectedFrames { get; private set; }
    internal int RaycastFrames { get; private set; }
    internal int ReverseKneeFrames { get; private set; }
    internal float PeakSoleError { get; private set; }
    internal float PeakSoleErrorTime { get; private set; }

    internal static FootGrounding? Bind(Transform model, Func<HumanBodyBones, Transform?> find,
        Func<Transform, (Vector3 Position, Quaternion Rotation)> rest, ContactTrack? track)
    {
        if (track == null) return null;
        var hips = find(HumanBodyBones.Hips);
        var left = Foot.Bind(find, rest, model.forward, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes);
        var right = Foot.Bind(find, rest, model.forward, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
        if (hips == null || left == null || right == null || left.Length < 0.01f || right.Length < 0.01f) return null;
        return new(model, hips, left, right, track);
    }

    private bool TryFloor(Vector3 p, float reference, out float y, out Vector3 normal)
    {
        float above = _legLength * 0.24f;
        var start = new Vector3(p.x, reference + above, p.z);
        y = -float.MaxValue;
        normal = Vector3.up;
        int count = Physics.RaycastNonAlloc(start, Vector3.down, _hits, _legLength * 0.63f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            var hit = _hits[i];
            var t = hit.transform;
            if (hit.normal.y < 0.55f || t == null || t == _model || t.IsChildOf(_model) || _model.IsChildOf(t)) continue;
            if (hit.point.y <= y) continue;
            y = hit.point.y;
            normal = hit.normal;
        }
        return y > -float.MaxValue;
    }

    internal void Apply(float time, float weight)
    {
        float reference = _model.position.y + _groundOffset;
        float dt = _lastTime < 0f ? 0.1f : Math.Max(0f, time - _lastTime);
        _lastTime = time;
        float blend = 1f - MathF.Exp(-dt / 0.055f);
        var contact = _contacts.Sample(time);
        var forward = _model.forward;
        var left = Prepare(_left, reference, contact.X, blend, weight, forward);
        var right = Prepare(_right, reference, contact.Y, blend, weight, forward);
        if (left.Hit || right.Hit) RaycastFrames++;
        float support = _left.Contact + _right.Contact;
        float hipsGoal = support > 1e-3f
            ? Math.Clamp((left.Delta * _left.Contact + right.Delta * _right.Contact) / support,
                -_legLength * 0.23f, _legLength * 0.13f) * Math.Max(_left.Contact, _right.Contact) : 0f;
        _hipDelta = Mathf.Lerp(_hipDelta, hipsGoal, blend);
        if (Math.Abs(_hipDelta * weight) > 0.0001f)
        {
            _priorHips = _hips.localPosition;
            _hips.position += Vector3.up * (_hipDelta * weight);
            _writtenHips = _hips.localPosition;
            _movedHips = true;
        }
        bool correctedLeft = _left.Apply(left.Target, left.Rotation, forward, weight, out bool leftReversed);
        bool correctedRight = _right.Apply(right.Target, right.Rotation, forward, weight, out bool rightReversed);
        if (_movedHips || correctedLeft || correctedRight) CorrectedFrames++;
        if (leftReversed || rightReversed) ReverseKneeFrames++;
        if (weight >= 0.95f)
        {
            float error = Math.Max(SoleError(_left.Gap(left.Plane, _left.Ankle.rotation), contact.X),
                SoleError(_right.Gap(right.Plane, _right.Ankle.rotation), contact.Y));
            if (error > PeakSoleError)
            {
                PeakSoleError = error;
                PeakSoleErrorTime = time;
            }
        }
    }

    private readonly record struct GroundPlane(Vector3 Point, Vector3 Normal)
    {
        internal float Gap(Vector3 p) => Vector3.Dot(Point - p, Normal) / Normal.y;
    }

    private (Vector3 Target, Quaternion Rotation, GroundPlane Plane, float Delta, bool Hit) Prepare(
        Foot foot, float reference, float contact, float blend, float weight, Vector3 forward)
    {
        var ankle = foot.Ankle.position;
        bool hit = TryFloor(ankle, reference, out float floor, out var normal);
        foot.FilterSurface((hit ? floor : reference) - reference, normal, contact, blend);
        ankle.y = reference + foot.FloorOffset + _soleOffset;
        var plane = new GroundPlane(ankle, foot.Normal);
        var rotation = foot.AlignToGround(weight, blend, forward);
        float gap = foot.Gap(plane, rotation);
        float delta = foot.FilterCorrection(gap, _legLength * 0.008f, blend);
        return (foot.Ankle.position + Vector3.up * (delta * weight), rotation, plane, delta, hit);
    }

    private static float SoleError(float gap, float contact) => gap >= 0f ? gap : -gap * contact;

    internal void Restore()
    {
        _left.Restore();
        _right.Restore();
        if (_movedHips && _hips != null && (_hips.localPosition - _writtenHips).sqrMagnitude < 1e-10f)
            _hips.localPosition = _priorHips;
        _movedHips = false;
    }

    private sealed class Foot
    {
        private readonly Transform _thigh, _knee;
        internal Transform Ankle { get; }
        internal Transform Toe { get; }
        private Vector3 _heel;
        private Vector3 _heading;
        private Quaternion _soleBasis;
        private readonly Quaternion _thighBasis, _shinBasis;
        private float _delta;
        private bool _hasSurface;
        internal float FloorOffset { get; private set; }
        internal float Contact { get; private set; }
        internal Vector3 Normal { get; private set; } = Vector3.up;
        private Quaternion _oldThigh, _oldKnee, _oldAnkle, _newThigh, _newKnee, _newAnkle;
        private bool _written;

        private Foot(Transform thigh, Transform knee, Transform ankle, Transform toe, Quaternion thighBasis, Quaternion shinBasis)
        {
            (_thigh, _knee, Ankle, Toe) = (thigh, knee, ankle, toe);
            _thighBasis = thighBasis;
            _shinBasis = shinBasis;
        }

        internal bool IsLive => _thigh != null && _knee != null && Ankle != null && Toe != null;
        internal float Length => Vector3.Distance(_thigh.position, _knee.position) + Vector3.Distance(_knee.position, Ankle.position);
        internal Vector3 Heel => Ankle.TransformPoint(_heel);

        internal static Foot? Bind(Func<HumanBodyBones, Transform?> find,
            Func<Transform, (Vector3 Position, Quaternion Rotation)> rest, Vector3 modelForward,
            HumanBodyBones thighName, HumanBodyBones kneeName, HumanBodyBones ankleName, HumanBodyBones toeName)
        {
            var thigh = find(thighName);
            var knee = find(kneeName);
            var ankle = find(ankleName);
            var toe = find(toeName);
            if (thigh == null || knee == null || ankle == null || toe == null ||
                !knee.IsChildOf(thigh) || !ankle.IsChildOf(knee) || !toe.IsChildOf(ankle)) return null;
            var upper = rest(thigh);
            var lower = rest(knee);
            var foot = rest(ankle);
            var front = Vector3.ProjectOnPlane(rest(toe).Position - foot.Position, Vector3.up).normalized;
            if (front.sqrMagnitude < 0.5f) front = Vector3.ProjectOnPlane(modelForward, Vector3.up).normalized;
            var thighAxis = (lower.Position - upper.Position).normalized;
            var shinAxis = (foot.Position - lower.Position).normalized;
            if (thighAxis.sqrMagnitude < 0.5f || shinAxis.sqrMagnitude < 0.5f ||
                Vector3.Cross(thighAxis, front).sqrMagnitude < 0.01f || Vector3.Cross(shinAxis, front).sqrMagnitude < 0.01f) return null;
            return new(thigh, knee, ankle, toe,
                Quaternion.Inverse(upper.Rotation) * Quaternion.LookRotation(thighAxis, front),
                Quaternion.Inverse(lower.Rotation) * Quaternion.LookRotation(shinAxis, front));
        }

        internal void CalibrateSole(float soleY, Vector3 forward)
        {
            var heel = Ankle.position - (Toe.position - Ankle.position) * 0.24f;
            heel.y = Math.Min(Toe.position.y, Math.Max(soleY, Ankle.position.y - Length * 0.12f));
            _heel = Ankle.InverseTransformPoint(heel);
            var direction = Vector3.ProjectOnPlane(Toe.position - heel, Vector3.up);
            if (direction.sqrMagnitude < 1e-6f) direction = Vector3.ProjectOnPlane(forward, Vector3.up);
            _heading = direction.normalized;
            _soleBasis = Quaternion.Inverse(Ankle.rotation) * Quaternion.LookRotation(direction, Vector3.up);
        }

        internal void FilterSurface(float floorOffset, Vector3 normal, float contact, float blend)
        {
            if (!_hasSurface) blend = 1f;
            FloorOffset = Mathf.Lerp(FloorOffset, floorOffset, blend);
            Normal = Vector3.Lerp(Normal, normal, blend).normalized;
            Contact = Mathf.Lerp(Contact, contact, blend);
            _hasSurface = true;
        }

        internal float FilterCorrection(float gap, float tolerance, float blend)
        {
            float goal = gap >= 0f ? gap : gap * Contact;
            _delta = Mathf.Lerp(_delta, goal, blend);
            if (gap > 0f) _delta = Math.Max(_delta, gap - tolerance);
            if (gap < 0f)
            {
                float release = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.04f, 0.18f, Contact));
                _delta = Mathf.Lerp(_delta, Math.Max(_delta, goal), release);
            }
            return _delta;
        }

        internal Quaternion AlignToGround(float weight, float blend, Vector3 modelForward)
        {
            var animated = Ankle.rotation;
            var forward = animated * _soleBasis * Vector3.forward;
            var tangent = Vector3.ProjectOnPlane(forward, Normal);
            var previous = Vector3.ProjectOnPlane(_heading, Normal).normalized;
            if (previous.sqrMagnitude < 0.5f) previous = Vector3.ProjectOnPlane(modelForward, Normal).normalized;
            if (previous.sqrMagnitude < 0.5f) return animated;
            float yawConfidence = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.12f, 0.45f, tangent.magnitude));
            _heading = yawConfidence > 0f ? Vector3.Slerp(previous, tangent.normalized, blend * yawConfidence) : previous;
            var flat = Quaternion.LookRotation(_heading, Normal);
            float pitch = Mathf.Asin(Mathf.Clamp(Vector3.Dot(forward, Normal), -1f, 1f)) * Mathf.Rad2Deg;
            // Ease into toe support only when the source animation has a pronounced heel lift.
            float toeSupport = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(24f, 50f, -pitch));
            float rollFreePitch = Mathf.Clamp(pitch, -55f, 0f) * toeSupport;
            var target = flat * Quaternion.Euler(-rollFreePitch, 0f, 0f) * Quaternion.Inverse(_soleBasis);
            return Quaternion.Slerp(animated, target, Mathf.SmoothStep(0f, 1f, Contact) * weight);
        }

        internal float Gap(GroundPlane plane, Quaternion rotation)
        {
            var p = Ankle.position;
            var adjustment = rotation * Quaternion.Inverse(Ankle.rotation);
            return Math.Max(plane.Gap(p + adjustment * (Heel - p)), plane.Gap(p + adjustment * (Toe.position - p)));
        }

        internal bool Apply(Vector3 target, Quaternion orientation, Vector3 kneeForward, float weight, out bool reverseCorrected)
        {
            reverseCorrected = false;
            var thigh = _thigh.position;
            var knee = _knee.position;
            var ankle = Ankle.position;
            var thighFrame = _thigh.rotation * _thighBasis;
            var bendForward = thighFrame * Vector3.up;
            var reach = (target - thigh).normalized;
            if (Vector3.ProjectOnPlane(bendForward, reach).sqrMagnitude < 0.01f)
                bendForward = Vector3.Cross(reach, thighFrame * Vector3.right);
            if (bendForward.sqrMagnitude < 0.01f) bendForward = kneeForward;
            var upperDirection = (knee - thigh).normalized;
            var lowerDirection = (ankle - knee).normalized;
            bool reverse = Vector3.Dot(upperDirection - lowerDirection, bendForward) < -0.008f;
            // Keep the hinge alignment active as ankle displacement passes through zero.
            bool solve = ArmClearanceMath.Solve(ToNumerics(thigh), ToNumerics(knee), ToNumerics(ankle), ToNumerics(target),
                Numerics.Vector3.UnitY, out var nextKnee, out var nextAnkle, ToNumerics(bendForward), constrainBend: true);
            if (!solve && Math.Abs(Quaternion.Dot(Ankle.rotation, orientation)) > 0.999999f) return false;
            _oldThigh = _thigh.localRotation;
            _oldKnee = _knee.localRotation;
            _oldAnkle = Ankle.localRotation;
            if (solve)
            {
                reverseCorrected = reverse;
                var upperAxis = (ToUnity(nextKnee) - thigh).normalized;
                var lowerAxis = (ToUnity(nextAnkle) - ToUnity(nextKnee)).normalized;
                var hinge = Vector3.Cross(upperAxis, lowerAxis).normalized;
                var upper = Quaternion.LookRotation(upperAxis, Vector3.Cross(upperAxis, hinge)) * Quaternion.Inverse(_thighBasis);
                var lower = Quaternion.LookRotation(lowerAxis, Vector3.Cross(lowerAxis, hinge)) * Quaternion.Inverse(_shinBasis);
                _thigh.rotation = Quaternion.Slerp(
                    Quaternion.FromToRotation(upperDirection, upperAxis) * _thigh.rotation, upper, weight);
                var toAnkle = ToUnity(nextAnkle) - _knee.position;
                _knee.rotation = Quaternion.Slerp(
                    Quaternion.FromToRotation(Ankle.position - _knee.position, toAnkle) * _knee.rotation, lower, weight);
            }
            Ankle.rotation = orientation;
            _newThigh = _thigh.localRotation;
            _newKnee = _knee.localRotation;
            _newAnkle = Ankle.localRotation;
            _written = true;
            return true;
        }

        internal void Restore()
        {
            if (!_written) return;
            RestoreJoint(Ankle, _oldAnkle, _newAnkle);
            RestoreJoint(_knee, _oldKnee, _newKnee);
            RestoreJoint(_thigh, _oldThigh, _newThigh);
            _written = false;
        }

        private static void RestoreJoint(Transform joint, Quaternion old, Quaternion written)
        {
            if (joint != null && Math.Abs(Quaternion.Dot(joint.localRotation, written)) > 0.999999f)
                joint.localRotation = old;
        }

        private static Numerics.Vector3 ToNumerics(Vector3 v) => new(v.x, v.y, v.z);
        private static Vector3 ToUnity(Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    }
}
