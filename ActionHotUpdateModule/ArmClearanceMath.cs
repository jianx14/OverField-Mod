using System.Numerics;

namespace ActionHotUpdateModule;

internal static class ArmClearanceMath
{
    internal static float InteriorDepth(Vector3 normalizedPoint) => Math.Max(0f, 1f - normalizedPoint.Length());

    // Coordinates are normalized by the ellipsoid radii. Model forward is positive Z.
    internal static float ForwardClearance(Vector3 point)
    {
        float crossSection = 1f - point.X * point.X - point.Y * point.Y;
        if (crossSection <= 0f) return 0f;
        float front = MathF.Sqrt(crossSection);
        if (point.Z >= front || point.Z <= -front - 0.35f) return 0f;
        // Ease correction on behind the torso, so exiting the back does not snap the arm.
        float entry = Smooth((point.Z + front + 0.35f) / 0.35f);
        float edge = Smooth(crossSection / 0.07f);
        return (front - point.Z) * entry * edge;
    }

    private static float Smooth(float value)
    {
        var t = Math.Clamp(value, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    internal static bool Solve(Vector3 shoulder, Vector3 elbow, Vector3 wrist, Vector3 target, Vector3 forward,
        out Vector3 newElbow, out Vector3 newWrist, Vector3? bendFallback = null, bool constrainBend = false)
    {
        newElbow = elbow;
        newWrist = wrist;
        float upper = Vector3.Distance(shoulder, elbow), lower = Vector3.Distance(elbow, wrist);
        float reach = Vector3.Distance(target, shoulder);
        float margin = Math.Min(upper, lower) * 0.001f;
        if (margin < 1e-6f || reach < 1e-5f) return false;
        float maxReach = upper + lower - margin;
        if (reach > maxReach)
        {
            // Slide along the torso surface instead of clamping toward the shoulder,
            // which could put the wrist back behind the clearance plane.
            var relative = target - shoulder;
            float depth = Math.Clamp(Vector3.Dot(relative, forward), -maxReach, maxReach);
            var tangent = Orthogonal(relative, forward);
            float available = MathF.Sqrt(Math.Max(0f, maxReach * maxReach - depth * depth));
            float tangentLength = tangent.Length();
            if (tangentLength > available) tangent *= available / tangentLength;
            target = shoulder + depth * forward + tangent;
            reach = Vector3.Distance(target, shoulder);
        }
        if (reach < 1e-5f) return false;
        var axis = (target - shoulder) / reach;
        reach = Math.Clamp(reach, Math.Abs(upper - lower) + margin, maxReach);
        var bend = Orthogonal(elbow - shoulder, axis);
        var anatomical = Orthogonal(bendFallback ?? forward, axis);
        if (constrainBend && anatomical.LengthSquared() > 1e-7f)
        {
            anatomical = Vector3.Normalize(anatomical);
            float forwardBend = Vector3.Dot(bend, anatomical);
            // Keep the pole in the anatomical half-plane, with a gradual cap on outward rotation.
            var lateral = bend - forwardBend * anatomical;
            float lateralLimit = Math.Max(0f, forwardBend) * 1.43f;
            float lateralLength = lateral.Length();
            if (lateralLength > lateralLimit) lateral *= lateralLimit / lateralLength;
            bend = anatomical * Math.Max(forwardBend, Math.Min(upper, lower) * 0.04f) + lateral;
        }
        else if (bend.LengthSquared() < 1e-7f) bend = anatomical;
        if (bend.LengthSquared() < 1e-7f) return false;
        float along = (upper * upper - lower * lower + reach * reach) / (2f * reach);
        float rise = MathF.Sqrt(Math.Max(0f, upper * upper - along * along));
        newElbow = shoulder + axis * along + Vector3.Normalize(bend) * rise;
        newWrist = shoulder + axis * reach;
        return true;
    }

    private static Vector3 Orthogonal(Vector3 vector, Vector3 normal) => vector - Vector3.Dot(vector, normal) * normal;
}
