using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// The closed-form two-bone solve of the Dungeons of Eternity mod's ArmIK and LegIK
    /// (src/CustomAvatars/Avatars), reduced to one function for the mirror instance's
    /// correction: bend the middle joint until the chain is as long as the distance to the
    /// target, then swing the whole chain onto it. Nothing is stretched, so a target out of
    /// reach is pointed at and missed by the shortfall.
    /// </summary>
    public static class TwoBone
    {
        /// <summary>
        /// Solves <paramref name="upper"/> and <paramref name="lower"/> so that
        /// <paramref name="end"/> lands on <paramref name="target"/>. The bend happens in the plane
        /// of the chain and <paramref name="hint"/> (a direction from the upper joint toward where
        /// the middle joint should be). Returns the distance left between the end and the target.
        /// </summary>
        public static float Solve(Transform upper, Transform lower, Transform end, Vector3 target, Vector3 hint)
        {
            var a = upper.position;
            var b = lower.position;
            var c = end.position;
            if (!Finite(a) || !Finite(b) || !Finite(c) || !Finite(target)) return float.NaN;

            var lab = Vector3.Distance(a, b);
            var lcb = Vector3.Distance(b, c);
            if (lab < 1e-5f || lcb < 1e-5f) return Vector3.Distance(c, target);
            var needed = Vector3.Distance(a, target);
            var lat = Mathf.Clamp(needed, 1e-3f, lab + lcb - 1e-3f);

            var current0 = Vector3.Angle(c - a, b - a) * Mathf.Deg2Rad;
            var middle0 = Vector3.Angle(a - b, c - b) * Mathf.Deg2Rad;
            var current1 = Mathf.Acos(Mathf.Clamp((lcb * lcb - lab * lab - lat * lat) / (-2f * lab * lat), -1f, 1f));
            var middle1 = Mathf.Acos(Mathf.Clamp((lat * lat - lab * lab - lcb * lcb) / (-2f * lab * lcb), -1f, 1f));

            // The bend plane: the hint's plane when it gives one, else the plane the chain is
            // already in. A straight chain with no usable hint is only swung.
            var axis = Vector3.Cross(c - a, Vector3.ProjectOnPlane(hint, c - a));
            if (axis.sqrMagnitude < 1e-10f) axis = Vector3.Cross(c - a, b - a);
            if (axis.sqrMagnitude >= 1e-10f)
            {
                axis.Normalize();
                // Turn the chain about its own line first, so the middle joint lies on the
                // hint's side of it before the bend.
                var perp = Vector3.ProjectOnPlane(b - a, c - a);
                var want = Vector3.ProjectOnPlane(hint, c - a);
                if (perp.sqrMagnitude > 1e-10f && want.sqrMagnitude > 1e-10f)
                {
                    var roll = Vector3.SignedAngle(perp, want, c - a);
                    if (float.IsFinite(roll) && Mathf.Abs(roll) > 0.01f)
                    {
                        upper.rotation = Quaternion.AngleAxis(roll, (c - a).normalized) * upper.rotation;
                        b = lower.position;
                        c = end.position;
                        current0 = Vector3.Angle(c - a, b - a) * Mathf.Deg2Rad;
                        middle0 = Vector3.Angle(a - b, c - b) * Mathf.Deg2Rad;
                    }
                }
                // The same bend axis as ArmIK: (c - a) x (b - a) when the chain is bent, the
                // hint's plane, (c - a) x hint, when it is within about 3 degrees of straight.
                var ca = c - a;
                var ba = b - a;
                var bendAxis = Vector3.Cross(ca, ba);
                if (bendAxis.magnitude / Mathf.Max(1e-9f, ca.magnitude * ba.magnitude) < 0.05f) bendAxis = axis;
                bendAxis.Normalize();
                upper.rotation = Quaternion.AngleAxis((current1 - current0) * Mathf.Rad2Deg, bendAxis) * upper.rotation;
                lower.rotation = Quaternion.AngleAxis((middle1 - middle0) * Mathf.Rad2Deg, bendAxis) * lower.rotation;
            }

            var now = end.position;
            upper.rotation = Quaternion.FromToRotation(now - a, target - a) * upper.rotation;
            return Vector3.Distance(end.position, target);
        }

        public static bool Finite(Vector3 v) => !float.IsNaN(v.x + v.y + v.z) && !float.IsInfinity(v.x + v.y + v.z);
    }
}
