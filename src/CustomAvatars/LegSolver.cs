using AtfAvatarProbe;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// A two-bone analytic IK for the first-person avatar's legs, aimed at the feet that
    /// <see cref="BodySolver"/> plants on the floor.
    ///
    /// Copied from the Dungeons of Eternity mod's <c>src/CustomAvatars/Avatars/LegIK.cs</c>
    /// (the 0.42.11 version with the continuous kneecap roll). Kept: the foot's rest position
    /// restored before measuring, the kneecap axis captured at build from the hip line and the
    /// hip-to-foot line and stored in the thigh's frame, the thigh rolled about the hip-to-foot
    /// line until the kneecap faces the hint, the closed-form bend, the swing, the foot keeping
    /// the rotation it had before the solve. Changed: the target is a world position handed in
    /// (there is no game foot in first person), the knee hint is the body's forward instead of
    /// the vanilla knee, the legs are not stretched (the handoff wants no stretched limbs; a foot
    /// out of reach is pointed at and the miss is logged), and the final foot lock is gone so a
    /// foot never pulls off the end of its shin.
    /// </summary>
    public sealed class LegSolver
    {
        public sealed class Leg
        {
            public string Side;
            public Transform Upper, Lower, Foot;
            public Vector3 FootRestLocalPos;
            public Vector3 KneeLocal;
            public bool HasKneeLocal;
            public float LastNatural, LastNeeded, LastMiss, LastKnee, LastRoll;
            public bool HasTarget;
            public Vector3 Target;
            public Quaternion FootRotation;
        }

        public Leg Left { get; private set; }
        public Leg Right { get; private set; }

        public string Build(AvatarModel model)
        {
            Left = BuildLeg(model, "Left");
            Right = BuildLeg(model, "Right");
            CaptureKnee(Left, Right);
            CaptureKnee(Right, Left);
            var count = (Left != null ? 1 : 0) + (Right != null ? 1 : 0);
            return count == 0 ? "no leg bones found" : $"{count} leg(s) solved to the planted feet" +
                   $"{(Left != null && !Left.HasKneeLocal ? "; left kneecap axis not measured" : "")}{(Right != null && !Right.HasKneeLocal ? "; right kneecap axis not measured" : "")}";
        }

        private static Leg BuildLeg(AvatarModel model, string side)
        {
            var upper = model.Bone(side + "UpperLeg");
            var lower = model.Bone(side + "LowerLeg");
            var foot = model.Bone(side + "Foot");
            if (upper == null || lower == null || foot == null) return null;
            return new Leg { Side = side, Upper = upper, Lower = lower, Foot = foot, FootRestLocalPos = foot.localPosition };
        }

        /// <summary>LegIK.CaptureKnee: forward is (hip-to-foot line) x (hip line, left to right), stored in the thigh's frame.</summary>
        private static void CaptureKnee(Leg leg, Leg other)
        {
            if (leg == null || other == null) return;
            try
            {
                var down = leg.Foot.position - leg.Upper.position;
                var hipRight = leg.Side == "Left" ? other.Upper.position - leg.Upper.position : leg.Upper.position - other.Upper.position;
                var forward = Vector3.ProjectOnPlane(Vector3.Cross(down, hipRight), down);
                if (forward.sqrMagnitude < 1e-10f) return;
                leg.KneeLocal = leg.Upper.InverseTransformDirection(forward.normalized);
                leg.HasKneeLocal = true;
            }
            catch { }
        }

        public void Apply(Vector3 modelRight, Vector3 modelForward)
        {
            Solve(Left, modelRight, modelForward);
            Solve(Right, modelRight, modelForward);
        }

        public void Release()
        {
            foreach (var leg in new[] { Left, Right })
                if (leg != null) { try { leg.Foot.localPosition = leg.FootRestLocalPos; } catch { } }
        }

        public static string Describe(Leg leg, float floor)
        {
            if (leg == null) return "-";
            if (!leg.HasTarget) return "no target";
            var footHeight = Interop.Alive(leg.Foot) ? leg.Foot.position.y - floor : float.NaN;
            var reach = leg.LastNatural > 1e-4f ? leg.LastNeeded / leg.LastNatural : 0f;
            return $"knee {leg.LastKnee:0} degrees, ankle {footHeight:0.000} m above the floor, miss {leg.LastMiss:0.000} m " +
                   $"(reach used {reach:0.00} of {leg.LastNatural:0.000} m), kneecap turned {leg.LastRoll:0} degrees";
        }

        private static void Solve(Leg leg, Vector3 modelRight, Vector3 modelForward)
        {
            if (leg == null || !leg.HasTarget) return;
            if (!Interop.Alive(leg.Upper) || !Interop.Alive(leg.Lower) || !Interop.Alive(leg.Foot)) return;
            try
            {
                var t = leg.Target;
                leg.Foot.localPosition = leg.FootRestLocalPos;
                if (!TwoBone.Finite(leg.Upper.position) || !TwoBone.Finite(t)) return;

                var a = leg.Upper.position;
                var b = leg.Lower.position;
                var c = leg.Foot.position;
                var lab = Vector3.Distance(a, b);
                var lcb = Vector3.Distance(b, c);
                if (lab < 1e-5f || lcb < 1e-5f) return;
                var needed = Vector3.Distance(a, t);
                leg.LastNatural = lab + lcb;
                leg.LastNeeded = needed;
                var lat = Mathf.Clamp(needed, 1e-3f, lab + lcb - 1e-3f);

                var hint = Vector3.ProjectOnPlane(modelForward, c - a);
                if (hint.sqrMagnitude < 1e-8f) hint = modelForward;

                if (leg.HasKneeLocal)
                {
                    var kneecap = Vector3.ProjectOnPlane(leg.Upper.TransformDirection(leg.KneeLocal), c - a);
                    var roll = kneecap.sqrMagnitude > 1e-8f ? Vector3.SignedAngle(kneecap, hint, c - a) : 0f;
                    leg.LastRoll = roll;
                    if (Mathf.Abs(roll) > 0.01f)
                    {
                        leg.Upper.rotation = Quaternion.AngleAxis(roll, (c - a).normalized) * leg.Upper.rotation;
                        b = leg.Lower.position;
                        c = leg.Foot.position;
                    }
                }
                else if (Vector3.Dot(Vector3.ProjectOnPlane(b - a, c - a), hint) < 0f)
                {
                    leg.Upper.rotation = Quaternion.AngleAxis(180f, (c - a).normalized) * leg.Upper.rotation;
                    b = leg.Lower.position;
                    c = leg.Foot.position;
                }

                var current0 = Vector3.Angle(c - a, b - a) * Mathf.Deg2Rad;
                var knee0 = Vector3.Angle(a - b, c - b) * Mathf.Deg2Rad;
                var current1 = Mathf.Acos(Mathf.Clamp((lcb * lcb - lab * lab - lat * lat) / (-2f * lab * lat), -1f, 1f));
                var knee1 = Mathf.Acos(Mathf.Clamp((lat * lat - lab * lab - lcb * lcb) / (-2f * lab * lcb), -1f, 1f));

                var axis = Vector3.Cross(c - a, hint);
                if (axis.sqrMagnitude < 1e-8f) axis = -modelRight;
                if (axis.sqrMagnitude < 1e-8f) return;
                axis.Normalize();
                leg.Upper.rotation = Quaternion.AngleAxis((current1 - current0) * Mathf.Rad2Deg, axis) * leg.Upper.rotation;
                leg.Lower.rotation = Quaternion.AngleAxis((knee1 - knee0) * Mathf.Rad2Deg, axis) * leg.Lower.rotation;

                var footNow = leg.Foot.position;
                leg.Upper.rotation = Quaternion.FromToRotation(footNow - a, t - a) * leg.Upper.rotation;
                leg.LastMiss = Vector3.Distance(leg.Foot.position, t);
                leg.LastKnee = Vector3.Angle(leg.Upper.position - leg.Lower.position, leg.Foot.position - leg.Lower.position);
                leg.Foot.rotation = leg.FootRotation;
            }
            catch { /* one bad frame must not stop the other leg */ }
        }
    }
}
