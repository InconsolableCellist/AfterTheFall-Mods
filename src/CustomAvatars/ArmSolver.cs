using System;
using AtfAvatarProbe;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// A two-bone analytic IK for the first-person avatar's arms, aimed at the wrist targets that
    /// <see cref="AvatarHands"/> derives from the game's gloves.
    ///
    /// Copied from the Dungeons of Eternity mod's <c>src/CustomAvatars/Avatars/ArmIK.cs</c>. Kept
    /// as it was: the rest-position restore of the hand before measuring, the collarbone yield
    /// toward an out-of-reach target, the split stretch, the bend in the pole's plane when the arm
    /// is straight, the elbow roll toward a body-relative pole with the head clearance, the
    /// pronation split between forearm and wrist, the NaN firewall. Changed: the target is a
    /// position, a rotation and a finger direction handed in each frame instead of a Transform;
    /// the hand's rotation is already in the avatar's own bone convention (AvatarHands measured
    /// it from the knuckles), so ArmIK's HandFromTargetFrame is gone; the game-rig comparison is
    /// gone (there is no game body in first person); the ModConfig entries are this mod's
    /// settings (<c>arm_stretch</c>, <c>hand_lock</c>, <c>forearm_twist</c>) or the constants
    /// ArmIK shipped with as defaults.
    /// </summary>
    public sealed class ArmSolver
    {
        // ArmIK's ModConfig defaults.
        private const float ShoulderYieldDegrees = 25f;
        private const float StretchUpperShare = 0.7f;
        private const float WristTwistLimitDegrees = 75f;
        private const float PoleHandWeight = 1f;
        private const float PoleFollowRate = 20f;
        private const float ElbowHeadClearance = 0.15f;

        public sealed class Arm
        {
            public string Side;
            public Transform Shoulder, Upper, Fore, Hand;
            public Vector3 UpperRestScale = Vector3.one, ForeRestScale = Vector3.one, HandRestScale = Vector3.one;
            /// <summary>The hand's own size factor from hand_fit, on top of its rest scale.</summary>
            public float HandFit = 1f;
            public Quaternion HandRestLocal = Quaternion.identity;
            public Vector3 HandRestLocalPos;
            public Vector3 ForeAxisLocal = Vector3.forward;
            public float CurrentScale = 1f, CurrentUpperScale = 1f, CurrentForeScale = 1f;
            public bool Stretched;

            // The target, set each frame before Apply.
            public bool HasTarget;
            public Vector3 TargetPos;
            public Quaternion TargetRot = Quaternion.identity;
            public Vector3 TargetFingers = Vector3.forward;
            /// <summary>False while the glove's rotation is not known: the hand keeps its rest angle on the forearm.</summary>
            public bool UseRotation = true;
            /// <summary>True when the hand lock stopped at hand_reach_slack this frame.</summary>
            public bool Clamped;

            public float LastNatural, LastNeeded, LastScale, LastMiss, LastExpectedMiss, LastElbow;
            public float LastWristTwist, LastForearmTake;
            public float CurrentYield;
            public Quaternion PreYieldLocal, YieldedLocal;
            public bool HasYield;
            public Vector3 Pole;
            public bool HasPole;
            public float LastRoll, LastHeadPush;
            public bool BentFromPole;
        }

        private struct Body
        {
            public Vector3 Up, Right, Forward, Head;
            public bool HasHead;
        }

        public Arm Left { get; private set; }
        public Arm Right { get; private set; }
        private Transform _root, _hips, _neck, _head;

        public bool HasArms => Left != null || Right != null;

        public string Build(AvatarModel model)
        {
            Left = BuildArm(model, "Left");
            Right = BuildArm(model, "Right");
            _root = model.Nodes[0];
            _hips = model.Bone("Hips");
            _neck = model.Bone("Neck") ?? model.Bone("Head") ?? model.Bone("UpperChest") ?? model.Bone("Chest");
            _head = model.Bone("Head");
            var count = (Left != null ? 1 : 0) + (Right != null ? 1 : 0);
            return count == 0 ? "no arm bones could be resolved" : $"{count} arm(s) driven from the glove wrist targets";
        }

        private static Arm BuildArm(AvatarModel model, string side)
        {
            var shoulder = model.Bone(side + "Shoulder");
            var upper = model.Bone(side + "UpperArm");
            var fore = model.Bone(side + "LowerArm");
            var hand = model.Bone(side + "Hand");
            if (upper == null || fore == null || hand == null) return null;
            var arm = new Arm
            {
                Side = side,
                Shoulder = shoulder,
                Upper = upper, Fore = fore, Hand = hand,
                UpperRestScale = upper.localScale,
                ForeRestScale = fore.localScale,
                HandRestScale = hand.localScale,
                HandRestLocal = hand.localRotation,
                HandRestLocalPos = hand.localPosition,
            };
            var axis = hand.localPosition;
            if (axis.sqrMagnitude < 1e-10f)
            {
                try { axis = fore.InverseTransformDirection(hand.position - fore.position); } catch { }
            }
            arm.ForeAxisLocal = axis.sqrMagnitude > 1e-10f ? axis.normalized : Vector3.forward;
            return arm;
        }

        /// <summary>Solve both arms. Call after the spine is posed.</summary>
        public void Apply()
        {
            var body = MeasureBody();
            Solve(Left, body);
            Solve(Right, body);
        }

        private Body MeasureBody()
        {
            var body = new Body();
            Vector3 up = Vector3.zero, right = Vector3.zero;
            try
            {
                if (Left != null && Right != null) right = Right.Upper.position - Left.Upper.position;
                if (Interop.Alive(_hips) && Interop.Alive(_neck)) up = _neck.position - _hips.position;
                if (Interop.Alive(_head)) { body.Head = _head.position; body.HasHead = true; }
                if (Interop.Alive(_root))
                {
                    if (right.sqrMagnitude < 1e-8f) right = _root.right;
                    if (up.sqrMagnitude < 1e-8f) up = _root.up;
                }
            }
            catch { }
            if (!TwoBone.Finite(up) || up.sqrMagnitude < 1e-8f) up = Vector3.up;
            if (!TwoBone.Finite(right) || right.sqrMagnitude < 1e-8f) right = Vector3.right;
            up.Normalize();
            right = Vector3.ProjectOnPlane(right, up);
            if (right.sqrMagnitude < 1e-8f) right = Vector3.ProjectOnPlane(Vector3.forward, up);
            right.Normalize();
            body.Up = up;
            body.Right = right;
            body.Forward = Vector3.Cross(right, up);
            return body;
        }

        /// <summary>Puts the bone scales and the hand's rest position back.</summary>
        public void Release()
        {
            foreach (var arm in new[] { Left, Right })
            {
                if (arm == null) continue;
                try { RestScales(arm); arm.Hand.localPosition = arm.HandRestLocalPos; } catch { }
            }
        }

        public static string Describe(Arm arm)
        {
            if (arm == null) return "-";
            if (!arm.HasTarget) return "no target";
            var yield = arm.CurrentYield >= 0.5f ? $", shoulder {arm.CurrentYield:0} degrees" : "";
            var head = arm.LastHeadPush > 0.001f ? $", head push {arm.LastHeadPush * 100f:0}%" : "";
            var reach = arm.LastNatural > 1e-4f ? arm.LastNeeded / arm.LastNatural : 0f;
            return $"wrist miss {arm.LastMiss:0.000} m{(Settings.Current.HandLock ? (arm.Clamped ? $" (hand_lock moved the hand only hand_reach_slack {Settings.Current.HandReachSlack:0.00} m)" : " (hand_lock moves the hand the rest)") : "")} " +
                   $"(geometry {arm.LastExpectedMiss:0.000} m, reach used {reach:0.00} of the arm's length {arm.LastNatural:0.000} m, " +
                   $"stretch x{arm.LastScale:0.00}{yield}), elbow {arm.LastElbow:0} degrees, " +
                   $"wrist twist {arm.LastWristTwist:0}, forearm {arm.LastForearmTake:0}, elbow roll {arm.LastRoll:0}{head}" +
                   $"{(arm.BentFromPole ? ", bent from the pole" : "")}";
        }

        private static Quaternion TwistAbout(Quaternion q, Vector3 axis)
        {
            var r = new Vector3(q.x, q.y, q.z);
            var projected = Vector3.Project(r, axis);
            var twist = new Quaternion(projected.x, projected.y, projected.z, q.w);
            var lengthSq = twist.x * twist.x + twist.y * twist.y + twist.z * twist.z + twist.w * twist.w;
            if (lengthSq < 1e-8f) return Quaternion.identity;
            var inverseLength = 1f / Mathf.Sqrt(lengthSq);
            return new Quaternion(twist.x * inverseLength, twist.y * inverseLength, twist.z * inverseLength, twist.w * inverseLength);
        }

        private static float SignedTwistDegrees(Quaternion twist, Vector3 axis)
        {
            var along = twist.x * axis.x + twist.y * axis.y + twist.z * axis.z;
            var degrees = 2f * Mathf.Atan2(along, twist.w) * Mathf.Rad2Deg;
            while (degrees > 180f) degrees -= 360f;
            while (degrees <= -180f) degrees += 360f;
            return degrees;
        }

        /// <summary>ArmIK.YieldShoulder: the collarbone turns toward a target out of reach, by at most 25 degrees.</summary>
        private static void YieldShoulder(Arm arm)
        {
            if (!Interop.Alive(arm.Shoulder)) return;
            if (arm.HasYield && arm.Shoulder.localRotation == arm.YieldedLocal)
                arm.Shoulder.localRotation = arm.PreYieldLocal;
            arm.HasYield = false;

            var pivot = arm.Shoulder.position;
            var from = arm.Upper.position - pivot;
            var to = arm.TargetPos - pivot;
            if (from.sqrMagnitude < 1e-8f || to.sqrMagnitude < 1e-8f) return;

            var wanted = 0f;
            var full = Quaternion.FromToRotation(from, to);
            full.ToAngleAxis(out var fullAngle, out var axis);
            if (axis.sqrMagnitude < 1e-8f || float.IsNaN(fullAngle)) return;

            var reach = Vector3.Distance(arm.Upper.position, arm.Fore.position) / arm.CurrentUpperScale +
                        Vector3.Distance(arm.Fore.position, arm.Hand.position) / arm.CurrentForeScale;
            var distance = Vector3.Distance(arm.Upper.position, arm.TargetPos);
            var deficit = distance - reach;
            if (deficit > 0f)
            {
                var gain = distance - Vector3.Distance(pivot + full * from, arm.TargetPos);
                if (gain > 1e-4f) wanted = Mathf.Min(fullAngle * Mathf.Clamp01(deficit / gain), ShoulderYieldDegrees);
            }

            arm.CurrentYield = Mathf.Lerp(arm.CurrentYield, wanted, 0.35f);
            if (arm.CurrentYield < 0.01f) { arm.CurrentYield = 0f; return; }
            arm.PreYieldLocal = arm.Shoulder.localRotation;
            arm.Shoulder.rotation = Quaternion.AngleAxis(arm.CurrentYield, axis) * arm.Shoulder.rotation;
            arm.YieldedLocal = arm.Shoulder.localRotation;
            arm.HasYield = true;
        }

        private static void RestScales(Arm arm)
        {
            arm.Upper.localScale = arm.UpperRestScale;
            arm.Fore.localScale = arm.ForeRestScale;
            arm.Hand.localScale = arm.HandRestScale * arm.HandFit;
        }

        private static void ApplyStretch(Arm arm, float su, float sf)
        {
            arm.Upper.localScale = arm.UpperRestScale * su;
            arm.Fore.localScale = arm.ForeRestScale * (sf / su);
            arm.Hand.localScale = arm.HandRestScale * arm.HandFit / sf;
        }

        private static void SplitStretch(float s, float labRest, float lcbRest, out float su, out float sf)
        {
            var extra = (s - 1f) * (labRest + lcbRest);
            su = 1f + StretchUpperShare * extra / labRest;
            sf = 1f + (1f - StretchUpperShare) * extra / lcbRest;
            if (!float.IsFinite(su) || su < 1f) su = 1f;
            if (!float.IsFinite(sf) || sf < 1f) sf = 1f;
        }

        private static void Solve(Arm arm, in Body body)
        {
            if (arm == null || !Interop.Alive(arm.Upper) || !Interop.Alive(arm.Fore) || !Interop.Alive(arm.Hand)) return;
            if (!arm.HasTarget)
            {
                // No target: the arm hangs at rest, with the hand at its own size or hidden.
                arm.Stretched = false;
                arm.CurrentScale = arm.CurrentUpperScale = arm.CurrentForeScale = 1f;
                RestScales(arm);
                arm.Hand.localPosition = arm.HandRestLocalPos;
                return;
            }

            try
            {
                if (!TwoBone.Finite(arm.Upper.position) || !TwoBone.Finite(arm.Fore.position) ||
                    !TwoBone.Finite(arm.Hand.position) || !TwoBone.Finite(arm.TargetPos) ||
                    !float.IsFinite(arm.CurrentScale) || arm.CurrentScale < 0.5f)
                {
                    arm.CurrentScale = arm.CurrentUpperScale = arm.CurrentForeScale = 1f;
                    arm.Stretched = false;
                    arm.CurrentYield = 0f;
                    arm.HasYield = false;
                    arm.HasPole = false;
                    RestScales(arm);
                    return;
                }

                // ArmIK: put the hand back on the end of the forearm before measuring anything.
                arm.Hand.localPosition = arm.HandRestLocalPos;
                if (!arm.Stretched) arm.Hand.localScale = arm.HandRestScale * arm.HandFit;

                YieldShoulder(arm);

                var a = arm.Upper.position;
                var b = arm.Fore.position;
                var c = arm.Hand.position;
                var t = arm.TargetPos;
                var poleHint = PoleHint(arm, body);

                var labRest = Vector3.Distance(a, b) / arm.CurrentUpperScale;
                var lcbRest = Vector3.Distance(b, c) / arm.CurrentForeScale;
                if (labRest < 1e-5f || lcbRest < 1e-5f) return;

                var natural = labRest + lcbRest;
                var needed = Vector3.Distance(a, t);
                var maxStretch = 1f + Mathf.Clamp(Settings.Current.ArmStretch, 0f, 1f);
                var wantScale = Mathf.Clamp(needed / natural, 1f, maxStretch);
                arm.LastNatural = natural;
                arm.LastNeeded = needed;
                arm.LastScale = wantScale;

                var s = wantScale;
                float su = 1f, sf = 1f;
                if (s > 1.0001f)
                {
                    SplitStretch(s, labRest, lcbRest, out su, out sf);
                    ApplyStretch(arm, su, sf);
                    arm.Stretched = true;
                }
                else if (arm.Stretched) { s = 1f; arm.Stretched = false; RestScales(arm); }
                else s = 1f;
                arm.CurrentScale = s;
                arm.CurrentUpperScale = su;
                arm.CurrentForeScale = sf;

                var lab = labRest * su;
                var lcb = lcbRest * sf;
                arm.LastExpectedMiss = Mathf.Max(0f, needed - (lab + lcb));
                var lat = Mathf.Clamp(needed, 1e-3f, lab + lcb - 1e-3f);

                var current0 = Vector3.Angle(c - a, b - a) * Mathf.Deg2Rad;
                var elbow0 = Vector3.Angle(a - b, c - b) * Mathf.Deg2Rad;
                var current1 = Mathf.Acos(Mathf.Clamp((lcb * lcb - lab * lab - lat * lat) / (-2f * lab * lat), -1f, 1f));
                var elbow1 = Mathf.Acos(Mathf.Clamp((lat * lat - lab * lab - lcb * lcb) / (-2f * lab * lcb), -1f, 1f));

                var ca = c - a;
                var ba = b - a;
                var axis = Vector3.Cross(ca, ba);
                var sine = axis.magnitude / Mathf.Max(1e-9f, ca.magnitude * ba.magnitude);
                arm.BentFromPole = false;
                if (sine < 0.05f)
                {
                    arm.BentFromPole = true;
                    axis = Vector3.Cross(ca, poleHint);
                    if (axis.sqrMagnitude < 1e-10f) axis = Vector3.Cross(ca, body.Up);
                    if (axis.sqrMagnitude < 1e-10f) axis = Vector3.Cross(ca, body.Right);
                }
                if (axis.sqrMagnitude >= 1e-10f)
                {
                    axis.Normalize();
                    arm.Upper.rotation = Quaternion.AngleAxis((current1 - current0) * Mathf.Rad2Deg, axis) * arm.Upper.rotation;
                    arm.Fore.rotation = Quaternion.AngleAxis((elbow1 - elbow0) * Mathf.Rad2Deg, axis) * arm.Fore.rotation;
                }

                var handNow = arm.Hand.position;
                arm.Upper.rotation = Quaternion.FromToRotation(handNow - a, t - a) * arm.Upper.rotation;
                arm.LastMiss = Vector3.Distance(arm.Hand.position, t);

                RollElbow(arm, body, a, t, poleHint);

                if (arm.UseRotation)
                {
                    Pronate(arm, arm.TargetRot);
                    arm.Hand.rotation = arm.TargetRot;
                }
                arm.LastElbow = Vector3.Angle(arm.Upper.position - arm.Fore.position, arm.Hand.position - arm.Fore.position);

                // hand_lock closes the last gap, but never more than hand_reach_slack past the
                // arm's reach: 0.5.0 pulled a hand bone 4 m after a glove the game had left behind,
                // stretching the mesh across the room. Beyond the slack the arm points at the
                // target at full length and the miss stays in the log.
                if (Settings.Current.HandLock)
                {
                    var gap = t - arm.Hand.position;
                    var slack = Mathf.Max(0f, Settings.Current.HandReachSlack);
                    arm.Clamped = gap.magnitude > slack;
                    arm.Hand.position += arm.Clamped ? gap.normalized * slack : gap;
                }
            }
            catch { /* one bad frame must not stop the other arm */ }
        }

        private static Vector3 PoleHint(Arm arm, in Body body)
        {
            var outward = arm.Side == "Left" ? -body.Right : body.Right;
            var hint = -body.Up + outward * 0.6f - body.Forward * 0.4f;
            hint += -arm.TargetFingers * PoleHandWeight;
            return hint;
        }

        private static void RollElbow(Arm arm, in Body body, Vector3 a, Vector3 t, Vector3 poleHint)
        {
            arm.LastRoll = 0f;
            arm.LastHeadPush = 0f;
            var n = t - a;
            if (n.sqrMagnitude < 1e-6f) return;
            n.Normalize();

            var elbow = arm.Fore.position;
            var elbowPerp = Vector3.ProjectOnPlane(elbow - a, n);
            var radius = elbowPerp.magnitude;
            if (radius < 1e-3f) return;

            var wanted = Vector3.ProjectOnPlane(poleHint, n);
            if (wanted.sqrMagnitude < 1e-8f) wanted = elbowPerp;
            wanted.Normalize();

            if (body.HasHead)
            {
                var center = a + n * Vector3.Dot(elbow - a, n);
                var distance = Vector3.Distance(center + wanted * radius, body.Head);
                if (distance < ElbowHeadClearance)
                {
                    var away = Vector3.ProjectOnPlane(center - body.Head, n);
                    if (away.sqrMagnitude > 1e-8f)
                    {
                        var push = 1f - distance / ElbowHeadClearance;
                        wanted = Vector3.Slerp(wanted, away.normalized, push);
                        arm.LastHeadPush = push;
                    }
                }
            }

            var local = new Vector3(Vector3.Dot(wanted, body.Right), Vector3.Dot(wanted, body.Up), Vector3.Dot(wanted, body.Forward));
            if (arm.HasPole && TwoBone.Finite(arm.Pole) && arm.Pole.sqrMagnitude > 1e-8f)
            {
                var dt = Mathf.Clamp(Time.deltaTime, 0f, 0.1f);
                local = Vector3.Slerp(arm.Pole, local, 1f - Mathf.Exp(-PoleFollowRate * dt));
            }
            arm.Pole = local;
            arm.HasPole = true;

            var pole = body.Right * local.x + body.Up * local.y + body.Forward * local.z;
            var polePerp = Vector3.ProjectOnPlane(pole, n);
            if (polePerp.sqrMagnitude < 1e-8f) return;
            var roll = Vector3.SignedAngle(elbowPerp, polePerp, n);
            if (!float.IsFinite(roll)) return;
            arm.LastRoll = roll;
            if (Mathf.Abs(roll) < 0.01f) return;
            arm.Upper.rotation = Quaternion.AngleAxis(roll, n) * arm.Upper.rotation;
        }

        private static void Pronate(Arm arm, Quaternion handRotation)
        {
            var share = Mathf.Clamp01(Settings.Current.ForearmTwist);
            var handLocal = Quaternion.Inverse(arm.Fore.rotation) * handRotation;
            var deviation = handLocal * Quaternion.Inverse(arm.HandRestLocal);
            var twist = TwistAbout(deviation, arm.ForeAxisLocal);
            var angle = SignedTwistDegrees(twist, arm.ForeAxisLocal);
            var take = angle * share;
            var left = angle - take;
            if (Mathf.Abs(left) > WristTwistLimitDegrees) take += left - Mathf.Sign(left) * WristTwistLimitDegrees;
            arm.LastWristTwist = angle - take;
            arm.LastForearmTake = take;
            if (Mathf.Abs(take) < 0.01f) return;
            arm.Fore.rotation = arm.Fore.rotation * Quaternion.AngleAxis(take, arm.ForeAxisLocal);
        }
    }
}
