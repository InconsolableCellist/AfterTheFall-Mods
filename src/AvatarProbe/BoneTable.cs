using System;
using System.Collections.Generic;
using System.Text;
using Il2CppVertigo.PlayerBody;
using Il2CppVertigo.Snowbreed;
using UnityEngine;

namespace AtfAvatarProbe
{
    /// <summary>
    /// The rig of one body as the game stores it: bone names and rest pose from
    /// <c>PlayerBodyGenerationDataBehaviour</c>, plus a parent per bone derived from the rest
    /// pose, because the game does not store parents.
    ///
    /// The derivation: bone i is a child of bone j when
    /// <c>RigBoneState[j].worldPosition + RigBoneState[j].worldRotation * RigBoneState[i].localPosition</c>
    /// equals <c>RigBoneState[i].worldPosition</c> and
    /// <c>RigBoneState[j].worldRotation * RigBoneState[i].localRotation</c> equals
    /// <c>RigBoneState[i].worldRotation</c>. The simpler rule with identity rotations is checked
    /// too and its result logged, because the handoff assumed it.
    ///
    /// Step B builds a proxy skeleton from <see cref="Parent"/>, <see cref="RestLocalPosition"/>
    /// and <see cref="RestLocalRotation"/>, and maps humanoid bones through <see cref="NamedBone"/>.
    /// Nothing here depends on the figure.
    /// </summary>
    public sealed class BoneTable
    {
        private const float PositionTolerance = 0.005f;   // metres
        private const float RotationTolerance = 2f;       // degrees

        public uint RigId;
        public int Count;
        public string[] Names;
        public bool HasRest;
        public Vector3[] RestLocalPosition, RestWorldPosition;
        public Quaternion[] RestLocalRotation, RestWorldRotation;

        /// <summary>Derived parent per bone, -1 for a root.</summary>
        public int[] Parent;
        public float[] ParentPositionError, ParentRotationError;
        /// <summary>More than one bone fitted as parent; the tie went to the highest index before the bone.</summary>
        public bool[] Ambiguous;

        public int Roots, AmbiguousCount, NoFit, IdentityRuleHolds, CyclesBroken;

        /// <summary>
        /// Builds the table from a body's generation data. Count comes from <c>BoneNames</c>,
        /// or from <c>RigBoneState</c> when names are missing. Returns null when neither exists.
        /// </summary>
        public static BoneTable Build(PlayerBodyGenerationDataBehaviour gen, List<string> problems)
        {
            if (!Interop.Alive(gen)) { problems.Add("the body has no PlayerBodyGenerationDataBehaviour"); return null; }

            var t = new BoneTable();
            try { t.RigId = gen.RigId; } catch (Exception e) { problems.Add($"RigId unavailable: {e.GetType().Name}"); }

            string[] names = null;
            try
            {
                var raw = gen.BoneNames;
                if (raw != null)
                {
                    names = new string[raw.Length];
                    for (var i = 0; i < raw.Length; i++) names[i] = raw[i];
                }
            }
            catch (Exception e) { problems.Add($"BoneNames unavailable: {e.GetType().Name}: {e.Message}"); }

            RigBoneStateData[] states = null;
            try
            {
                var raw = gen.RigBoneState;
                if (raw != null)
                {
                    states = new RigBoneStateData[raw.Length];
                    for (var i = 0; i < raw.Length; i++) states[i] = raw[i];
                }
            }
            catch (Exception e) { problems.Add($"RigBoneState unavailable: {e.GetType().Name}: {e.Message}"); }

            if (names == null && states == null) { problems.Add("neither BoneNames nor RigBoneState is set"); return null; }
            if (names != null && states != null && names.Length != states.Length)
                problems.Add($"BoneNames has {names.Length} entries but RigBoneState has {states.Length}; using the smaller");

            t.Count = names != null && states != null ? Math.Min(names.Length, states.Length) : (names?.Length ?? states.Length);
            t.Names = new string[t.Count];
            for (var i = 0; i < t.Count; i++) t.Names[i] = names != null ? names[i] : $"bone {i}";

            t.Parent = new int[t.Count];
            t.ParentPositionError = new float[t.Count];
            t.ParentRotationError = new float[t.Count];
            t.Ambiguous = new bool[t.Count];
            for (var i = 0; i < t.Count; i++) t.Parent[i] = -1;

            if (states == null) { problems.Add("no rest pose, so no parents: the figure gets joints only"); return t; }

            t.HasRest = true;
            t.RestLocalPosition = new Vector3[t.Count];
            t.RestWorldPosition = new Vector3[t.Count];
            t.RestLocalRotation = new Quaternion[t.Count];
            t.RestWorldRotation = new Quaternion[t.Count];
            for (var i = 0; i < t.Count; i++)
            {
                t.RestLocalPosition[i] = states[i].localPosition;
                t.RestWorldPosition[i] = states[i].worldPosition;
                t.RestLocalRotation[i] = states[i].localRotation;
                t.RestWorldRotation[i] = states[i].worldRotation;
            }
            t.DeriveParents();
            return t;
        }

        private void DeriveParents()
        {
            for (var i = 0; i < Count; i++)
            {
                var best = -1;
                var bestScore = float.MaxValue;
                var bestPos = 0f;
                var bestRot = 0f;
                var fits = 0;
                var identityFit = false;

                for (var j = 0; j < Count; j++)
                {
                    if (j == i) continue;
                    var predicted = RestWorldPosition[j] + RestWorldRotation[j] * RestLocalPosition[i];
                    var pos = (predicted - RestWorldPosition[i]).magnitude;
                    var rot = Quaternion.Angle(RestWorldRotation[j] * RestLocalRotation[i], RestWorldRotation[i]);

                    if ((RestWorldPosition[j] + RestLocalPosition[i] - RestWorldPosition[i]).magnitude < PositionTolerance) identityFit = true;

                    if (pos >= PositionTolerance || rot >= RotationTolerance) continue;
                    fits++;
                    // 1 mm counts as much as 1 degree. On a tie, the later index wins: the rig is
                    // stored depth first, so a parent comes before its children.
                    var score = pos + rot * 0.001f;
                    if (score < bestScore - 1e-6f || (Math.Abs(score - bestScore) <= 1e-6f && j < i && j > best))
                    {
                        best = j; bestScore = score; bestPos = pos; bestRot = rot;
                    }
                }

                if (identityFit) IdentityRuleHolds++;

                if (best < 0)
                {
                    // A root stores its world pose as its local pose. Anything else that fits no
                    // parent is counted separately so a broken derivation shows in the log.
                    var isRoot = (RestWorldPosition[i] - RestLocalPosition[i]).magnitude < PositionTolerance &&
                                 Quaternion.Angle(RestWorldRotation[i], RestLocalRotation[i]) < RotationTolerance;
                    if (isRoot) Roots++; else NoFit++;
                    continue;
                }

                Parent[i] = best;
                ParentPositionError[i] = bestPos;
                ParentRotationError[i] = bestRot;
                if (fits > 1) { Ambiguous[i] = true; AmbiguousCount++; }
            }

            // A cycle would hang any walk up the tree. Break it at the bone that closes it.
            for (var i = 0; i < Count; i++)
            {
                var p = Parent[i];
                var steps = 0;
                while (p >= 0 && steps++ <= Count) p = Parent[p];
                if (p >= 0 || steps > Count) { Parent[i] = -1; CyclesBroken++; }
            }
        }

        /// <summary>Writes the derivation to the log, once per rig.</summary>
        public void Log(NamedBone[] named)
        {
            ProbeLog.Line($"Rig {RigId}: {Count} bones. Parents derived from the rest pose with rotations: " +
                          $"{Count - Roots - NoFit} bones have a parent, {Roots} are roots, {NoFit} fit no parent, " +
                          $"{AmbiguousCount} had more than one fitting parent, {CyclesBroken} cycles broken. " +
                          $"The identity-rotation rule (parent world + own local) fits {IdentityRuleHolds} of {Count}.");
            if (!HasRest) return;

            var labels = new string[Count];
            if (named != null)
                for (var k = 0; k < named.Length; k++)
                    labels[named[k].Index] = labels[named[k].Index] == null ? named[k].Label : labels[named[k].Index] + ", " + named[k].Label;

            ProbeLog.Line("```");
            ProbeLog.Line("index  name                          parent                        pos err  rot err  named index");
            for (var i = 0; i < Count; i++)
            {
                var parent = Parent[i] < 0 ? "(root)" : $"{Parent[i]} {Names[Parent[i]]}";
                ProbeLog.Line($"{i,5}  {Names[i],-28}  {parent,-28}  {ParentPositionError[i] * 1000f,5:0.0}mm  {ParentRotationError[i],5:0.0}°" +
                              $"{(Ambiguous[i] ? "  (tie)" : "")}  {labels[i] ?? ""}");
            }
            ProbeLog.Line("```");

            if (named == null) return;
            int leftNeg = 0, left = 0, rightPos = 0, right = 0;
            for (var k = 0; k < named.Length; k++)
            {
                var x = RestWorldPosition[named[k].Index].x;
                if (named[k].Side < 0) { left++; if (x < 0f) leftNeg++; }
                else if (named[k].Side > 0) { right++; if (x > 0f) rightPos++; }
            }
            ProbeLog.Line($"Sides at rest: {leftNeg} of {left} Left* named bones have x < 0, {rightPos} of {right} Right* named bones have x > 0.");
        }
    }

    /// <summary>One of the body's named bone indices, such as <c>LeftElbowTransformIndex</c>.</summary>
    public struct NamedBone
    {
        public string Label;   // the property name without "TransformIndex"
        public int Index;
        public int Side;       // -1 for Left*, 1 for Right*, 0 otherwise
    }

    public static class NamedBones
    {
        // Every *TransformIndex property on PlayerBodyBehaviour. Labels are the property names.
        private static readonly (string Label, Func<PlayerBodyBehaviour, int> Index)[] Table =
        {
            ("Hip", b => b.HipTransformIndex),
            ("Spine", b => b.SpineTransformIndex),
            ("Chest", b => b.ChestTransformIndex),
            ("UpperChest", b => b.UpperChestTransformIndex),
            ("Neck", b => b.NeckTransformIndex),
            ("Head", b => b.HeadTransformIndex),
            ("LeftEye", b => b.LeftEyeTransformIndex),
            ("RightEye", b => b.RightEyeTransformIndex),
            ("LeftShoulder", b => b.LeftShoulderTransformIndex),
            ("LeftUpperArm", b => b.LeftUpperArmTransformIndex),
            ("LeftElbow", b => b.LeftElbowTransformIndex),
            ("LeftElbowSecondary", b => b.LeftElbowSecondaryTransformIndex),
            ("LeftHand", b => b.LeftHandTransformIndex),
            ("RightShoulder", b => b.RightShoulderTransformIndex),
            ("RightUpperArm", b => b.RightUpperArmTransformIndex),
            ("RightElbow", b => b.RightElbowTransformIndex),
            ("RightElbowSecondary", b => b.RightElbowSecondaryTransformIndex),
            ("RightHand", b => b.RightHandTransformIndex),
            ("LeftUpperLeg", b => b.LeftUpperLegTransformIndex),
            ("LeftKnee", b => b.LeftKneeTransformIndex),
            ("LeftKneeSecondary", b => b.LeftKneeSecondaryTransformIndex),
            ("LeftFoot", b => b.LeftFootTransformIndex),
            ("RightUpperLeg", b => b.RightUpperLegTransformIndex),
            ("RightKnee", b => b.RightKneeTransformIndex),
            ("RightKneeSecondary", b => b.RightKneeSecondaryTransformIndex),
            ("RightFoot", b => b.RightFootTransformIndex),
            ("LeftUpperArmRoll", b => b.LeftUpperArmRollTransformIndex),
            ("LeftLowerArmRoll", b => b.LeftLowerArmRollTransformIndex),
            ("RightUpperArmRoll", b => b.RightUpperArmRollTransformIndex),
            ("RightLowerArmRoll", b => b.RightLowerArmRollTransformIndex),
            ("LeftUpperLegRoll", b => b.LeftUpperLegRollTransformIndex),
            ("LeftLowerLegRoll", b => b.LeftLowerLegRollTransformIndex),
            ("RightUpperLegRoll", b => b.RightUpperLegRollTransformIndex),
            ("RightLowerLegRoll", b => b.RightLowerLegRollTransformIndex),
        };

        /// <summary>
        /// Reads the body's named indices. An index outside 0..boneCount-1 is dropped and
        /// reported, because GetBonePosition with a bad index reads outside native memory.
        /// </summary>
        public static NamedBone[] Read(PlayerBodyBehaviour body, int boneCount, List<string> problems)
        {
            var result = new List<NamedBone>(Table.Length);
            for (var i = 0; i < Table.Length; i++)
            {
                int index;
                try { index = Table[i].Index(body); }
                catch (Exception e) { problems.Add($"{Table[i].Label}TransformIndex unavailable: {e.GetType().Name}"); continue; }
                if (index < 0 || index >= boneCount)
                {
                    problems.Add($"{Table[i].Label}TransformIndex is {index}, outside 0..{boneCount - 1}; skipped");
                    continue;
                }
                var label = Table[i].Label;
                result.Add(new NamedBone
                {
                    Label = label,
                    Index = index,
                    Side = label.StartsWith("Left", StringComparison.Ordinal) ? -1 : label.StartsWith("Right", StringComparison.Ordinal) ? 1 : 0,
                });
            }
            return result.ToArray();
        }

        public static string Signature(NamedBone[] named)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < named.Length; i++) sb.Append(named[i].Index).Append(',');
            return sb.ToString();
        }
    }

    /// <summary>
    /// What the figure draws: one joint per distinct named bone index, and one link from each
    /// joint to its nearest ancestor (in the derived tree) that is also a joint.
    /// </summary>
    public sealed class ProbeSkeleton
    {
        public int[] JointBone;      // bone index per joint
        public int[] JointSide;
        public string[] JointLabel;
        public int[] LinkChild;      // joint slot
        public int[] LinkParent;     // joint slot
        public int HeadJoint = -1;

        public static ProbeSkeleton Build(BoneTable table, NamedBone[] named)
        {
            var sk = new ProbeSkeleton();
            var slotOfBone = new Dictionary<int, int>();
            var bones = new List<int>();
            var sides = new List<int>();
            var labels = new List<string>();
            for (var k = 0; k < named.Length; k++)
            {
                if (slotOfBone.TryGetValue(named[k].Index, out var existing))
                {
                    labels[existing] += "/" + named[k].Label;
                    continue;
                }
                slotOfBone[named[k].Index] = bones.Count;
                if (named[k].Label == "Head") sk.HeadJoint = bones.Count;
                bones.Add(named[k].Index);
                sides.Add(named[k].Side);
                labels.Add(named[k].Label);
            }
            sk.JointBone = bones.ToArray();
            sk.JointSide = sides.ToArray();
            sk.JointLabel = labels.ToArray();

            var child = new List<int>();
            var parent = new List<int>();
            if (table != null && table.HasRest)
            {
                for (var s = 0; s < sk.JointBone.Length; s++)
                {
                    var p = table.Parent[sk.JointBone[s]];
                    var guard = 0;
                    while (p >= 0 && guard++ <= table.Count)
                    {
                        if (slotOfBone.TryGetValue(p, out var ps)) { child.Add(s); parent.Add(ps); break; }
                        p = table.Parent[p];
                    }
                }
            }
            sk.LinkChild = child.ToArray();
            sk.LinkParent = parent.ToArray();
            return sk;
        }

        public string Describe()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < LinkChild.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(JointLabel[LinkParent[i]]).Append(" -> ").Append(JointLabel[LinkChild[i]]);
            }
            return sb.ToString();
        }
    }
}
