using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using CustomAvatars.Avatars;
using Il2CppVertigo.Snowbreed;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// Drives an avatar's humanoid bones from the game's bone poses directly, without a proxy
    /// skeleton. This is less code than a proxy skeleton plus a copy of the Dungeons of Eternity
    /// PoseRetargeter, which takes Transforms and an Animator that this game does not have.
    ///
    /// The two rigs rest in different poses (the game's arms point out sideways with the
    /// forearms forward; an avatar stands in or near a T-pose). So at build time each avatar
    /// bone is turned, in thought, onto the game's rest pose:
    ///   1. a body frame per rig (up from hips to head, right along the hip line) gives one
    ///      rotation F from the avatar's model space into the game's model space;
    ///   2. per bone, the rest direction is from the bone to the next bone in its chain on each
    ///      rig; where a second line exists (the hip line for hips and legs, the shoulder line for
    ///      the spine, neck and head, the shin for a foot) both directions are matched, else only
    ///      the first (shoulders, arms, hands);
    ///   3. that gives a rotation A per bone. The bone's world rotation each frame is then
    ///      gameWorld(t) * inverse(gameRest) * A * F * avatarRest.
    /// The hips are placed at the game's hips, their offset from the body's root scaled by the
    /// ratio of the two rigs' hip heights. Fingers, toes, eyes, jaw and every other bone keep
    /// their rest pose relative to their parent.
    /// </summary>
    public sealed class Retarget
    {
        /// <summary>Humanoid bone (Unity HumanBodyBones name), the game's named index label, the next bones of its chain.</summary>
        private static readonly (string Humanoid, string Game, string[] Next, string[] Previous)[] Map =
        {
            ("Hips", "Hip", new[] { "Spine" }, new string[0]),
            ("Spine", "Spine", new[] { "Chest", "UpperChest", "Neck" }, new[] { "Hips" }),
            ("Chest", "Chest", new[] { "UpperChest", "Neck" }, new[] { "Spine" }),
            ("UpperChest", "UpperChest", new[] { "Neck" }, new[] { "Chest" }),
            ("Neck", "Neck", new[] { "Head" }, new[] { "UpperChest", "Chest" }),
            ("Head", "Head", new string[0], new[] { "Neck", "UpperChest", "Chest" }),
            ("LeftShoulder", "LeftShoulder", new[] { "LeftUpperArm" }, new string[0]),
            ("LeftUpperArm", "LeftUpperArm", new[] { "LeftLowerArm" }, new[] { "LeftShoulder" }),
            ("LeftLowerArm", "LeftElbow", new[] { "LeftHand" }, new[] { "LeftUpperArm" }),
            ("LeftHand", "LeftHand", new string[0], new[] { "LeftLowerArm" }),
            ("RightShoulder", "RightShoulder", new[] { "RightUpperArm" }, new string[0]),
            ("RightUpperArm", "RightUpperArm", new[] { "RightLowerArm" }, new[] { "RightShoulder" }),
            ("RightLowerArm", "RightElbow", new[] { "RightHand" }, new[] { "RightUpperArm" }),
            ("RightHand", "RightHand", new string[0], new[] { "RightLowerArm" }),
            ("LeftUpperLeg", "LeftUpperLeg", new[] { "LeftLowerLeg" }, new string[0]),
            ("LeftLowerLeg", "LeftKnee", new[] { "LeftFoot" }, new[] { "LeftUpperLeg" }),
            ("LeftFoot", "LeftFoot", new string[0], new[] { "LeftLowerLeg" }),
            ("RightUpperLeg", "RightUpperLeg", new[] { "RightLowerLeg" }, new string[0]),
            ("RightLowerLeg", "RightKnee", new[] { "RightFoot" }, new[] { "RightUpperLeg" }),
            ("RightFoot", "RightFoot", new string[0], new[] { "RightLowerLeg" }),
        };

        private sealed class Bone
        {
            public string Humanoid;
            public int Game = -1;
            public Transform Avatar;
            public int Depth;
            public Quaternion K;              // inverse(gameRest) * A * F * avatarRest
            public Quaternion GameRestInverse;
            public Vector3 GameRestDir;       // game model space, for the rotation check
            public int GameChild = -1;        // game bone the direction points at, -1 when none
            public Transform AvatarChild;     // avatar bone the direction points at
            public string Alignment;
            /// <summary>Lower arms only: the hand whose roll about the forearm this bone takes a share of.</summary>
            public Bone TwistFrom;
            /// <summary>The forearm's axis toward the hand, in the avatar lower arm's own space.</summary>
            public Vector3 TwistAxis;
            // Sampled in Drive.
            public Vector3 P;
            public Quaternion R;
        }

        private readonly PlayerBodyBehaviour _body;
        private readonly Transform _bodyTr;
        private readonly Transform _root;
        private readonly Vector3 _storedRootScale;
        private readonly List<Bone> _bones = new List<Bone>();
        private Bone _hips;
        private Quaternion _f = Quaternion.identity;

        private readonly float _gameHead, _gameHips, _avatarHead, _avatarHips;
        private float _appliedBodyScale = -1f;
        private float _multiplier = 1f, _hipsFactor = 1f;
        private int _scaleLines;

        public string ScaleLine { get; private set; } = "not applied yet";
        /// <summary>The factor on the avatar's stored root scale, for the first-person instance to match.</summary>
        public float Multiplier => _multiplier;
        public float AppliedBodyScale => _appliedBodyScale;
        public string CorrectionLine { get; private set; } = "mirror correction: not run yet";
        public float WorstCorrectionBefore { get; private set; }
        public float WorstCorrectionAfter { get; private set; }
        public readonly List<string> BoneLines = new List<string>();
        public string FrameLine { get; private set; } = "";
        public bool Drivable => _hips != null && _bones.Count > 0;

        // Diagnostics, from the last Drive.
        public string LastPoseLine { get; private set; } = "not sampled yet";
        public float WorstMiss { get; private set; }
        public float WorstDirection { get; private set; }
        public float WorstGameCheck { get; private set; }

        private Retarget(PlayerBodyBehaviour body, Transform bodyTr, Transform root, Vector3 storedRootScale,
                         float gameHead, float gameHips, float avatarHead, float avatarHips)
        {
            _body = body; _bodyTr = bodyTr; _root = root; _storedRootScale = storedRootScale;
            _gameHead = gameHead; _gameHips = gameHips; _avatarHead = avatarHead; _avatarHips = avatarHips;
        }

        /// <summary>
        /// Must be called while the avatar root stands at the origin with no rotation and its
        /// stored scale, so the avatar's transforms read as its model space.
        /// </summary>
        public static Retarget Build(PlayerBodyBehaviour body, Transform bodyTr, BoneTable table, NamedBone[] named,
                                     Transform root, Dictionary<string, Transform> avatarBones, Vector3 storedRootScale,
                                     AvatarManifest manifest, List<string> log)
        {
            var gameIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var nb in named) if (!gameIndex.ContainsKey(nb.Label)) gameIndex[nb.Label] = nb.Index;

            int G(string humanoid)
            {
                foreach (var m in Map) if (m.Humanoid == humanoid) return gameIndex.TryGetValue(m.Game, out var gi) ? gi : -1;
                return -1;
            }
            Transform A(string humanoid) => avatarBones.TryGetValue(humanoid, out var t) ? t : null;
            bool Both(string humanoid) => G(humanoid) >= 0 && A(humanoid) != null;
            Vector3 GP(int i) => table.RestWorldPosition[i];

            // Rest heights (model space; the avatar's with its stored root scale).
            var gHead = G("Head");
            var gHips = G("Hips");
            var aHead = A("Head");
            var aHips = A("Hips");
            if (gHead < 0 || gHips < 0 || aHead == null || aHips == null)
            {
                log.Add($"no retargeting: hips or head missing (game hips {(gHips >= 0 ? "found" : "MISSING")}, head {(gHead >= 0 ? "found" : "MISSING")}; " +
                        $"avatar hips {(aHips != null ? "found" : "MISSING")}, head {(aHead != null ? "found" : "MISSING")})");
                return null;
            }
            var rt = new Retarget(body, bodyTr, root, storedRootScale, GP(gHead).y, GP(gHips).y, aHead.position.y, aHips.position.y);

            // The feet at rest on each rig, to show whether both stand on their origin.
            var feet = new List<string>();
            foreach (var foot in new[] { "LeftFoot", "RightFoot" })
            {
                var gf = G(foot);
                var af = A(foot);
                feet.Add($"{foot} game y {(gf >= 0 ? GP(gf).y.ToString("0.###") : "-")}, avatar y {(af != null ? af.position.y.ToString("0.###") : "-")}");
            }
            log.Add($"rest heights (model space, metres): game head {rt._gameHead:0.###}, hips {rt._gameHips:0.###}; avatar head {rt._avatarHead:0.###}, hips {rt._avatarHips:0.###} " +
                    $"(with its stored root scale {storedRootScale.y:0.####}); {string.Join("; ", feet)}");
            if (manifest?.rig != null)
            {
                var rootScale = manifest.rig.rootScale > 0f ? manifest.rig.rootScale : 1f;
                log.Add($"manifest cross-check: headHeight {manifest.rig.headHeight:0.###} x rootScale {rootScale:0.####} = {manifest.rig.headHeight * rootScale:0.###} " +
                        $"(the avatar's head measured here: {rt._avatarHead:0.###})");
            }

            // Body frames: right along the hip line (else the shoulder line), up from hips to head.
            bool Line(string l, string r, out Vector3 game, out Vector3 avatar)
            {
                game = avatar = Vector3.zero;
                if (!Both(l) || !Both(r)) return false;
                game = GP(G(r)) - GP(G(l));
                avatar = A(r).position - A(l).position;
                return game.sqrMagnitude > 1e-8f && avatar.sqrMagnitude > 1e-8f;
            }
            var hipLine = Line("LeftUpperLeg", "RightUpperLeg", out var gHipLine, out var aHipLine);
            var shoulderLine = Line("LeftUpperArm", "RightUpperArm", out var gShoulderLine, out var aShoulderLine);
            var gUp = GP(gHead) - GP(gHips);
            var aUp = aHead.position - aHips.position;
            if (hipLine || shoulderLine)
            {
                var gRight = hipLine ? gHipLine : gShoulderLine;
                var aRight = hipLine ? aHipLine : aShoulderLine;
                var gFwd = Vector3.Cross(gRight, gUp);
                var aFwd = Vector3.Cross(aRight, aUp);
                var gFrame = Quaternion.LookRotation(gFwd, gUp);
                var aFrame = Quaternion.LookRotation(aFwd, aUp);
                rt._f = gFrame * Quaternion.Inverse(aFrame);
                rt.FrameLine = $"body frames from the {(hipLine ? "hip" : "shoulder")} line and hips-to-head: game forward {Interop.Vec(gFwd.normalized)}, up {Interop.Vec(gUp.normalized)}; " +
                               $"avatar forward {Interop.Vec(aFwd.normalized)}, up {Interop.Vec(aUp.normalized)}; F turns the avatar by {Quaternion.Angle(Quaternion.identity, rt._f):0.#} degrees";
            }
            else rt.FrameLine = "body frames: no hip line and no shoulder line on both rigs, so F is the identity";
            log.Add(rt.FrameLine);
            var f = rt._f;

            var roll = Settings.Current.HandRoll;
            foreach (var m in Map)
            {
                var gi = G(m.Humanoid);
                var at = A(m.Humanoid);
                if (gi < 0 || at == null)
                {
                    rt.BoneLines.Add($"{m.Humanoid}: not driven (game {m.Game} {(gi >= 0 ? $"= bone {gi} {table.Names[gi]}" : "MISSING")}, avatar {(at != null ? $"`{at.name}`" : "MISSING")})");
                    continue;
                }

                // Primary direction: to the next bone of the chain present on both rigs, else
                // from the previous one (head, hands, and feet without toes).
                Vector3 gDir = Vector3.zero, aDir = Vector3.zero;
                string how = null;
                var gChild = -1;
                Transform aChild = null;
                foreach (var next in m.Next)
                {
                    if (!Both(next)) continue;
                    gChild = G(next); aChild = A(next);
                    gDir = GP(gChild) - GP(gi);
                    aDir = aChild.position - at.position;
                    how = $"toward {next}";
                    break;
                }
                if (how == null && m.Humanoid.EndsWith("Foot", StringComparison.Ordinal))
                {
                    var toe = table.FarthestChild(gi);
                    var aToe = A(m.Humanoid.Replace("Foot", "Toes"));
                    if (toe >= 0 && aToe != null)
                    {
                        gChild = toe; aChild = aToe;
                        gDir = GP(toe) - GP(gi);
                        aDir = aToe.position - at.position;
                        how = $"toward the toes (game {table.Names[toe]}, avatar `{aToe.name}`)";
                    }
                }
                if (how == null)
                {
                    foreach (var prev in m.Previous)
                    {
                        if (!Both(prev)) continue;
                        gDir = GP(gi) - GP(G(prev));
                        aDir = at.position - A(prev).position;
                        how = $"along {prev} to it";
                        break;
                    }
                }

                Quaternion align;
                string secondHow;
                if (how == null || gDir.sqrMagnitude < 1e-10f || aDir.sqrMagnitude < 1e-10f)
                {
                    align = Quaternion.identity;
                    how = "no direction on both rigs";
                    secondHow = "rest pose kept";
                }
                else
                {
                    var aDirF = f * aDir;
                    // A second line where the data gives one.
                    Vector3 gSecond = Vector3.zero, aSecond = Vector3.zero;
                    string secondName = null;
                    switch (m.Humanoid)
                    {
                        case "Hips": case "LeftUpperLeg": case "RightUpperLeg": case "LeftLowerLeg": case "RightLowerLeg":
                            if (hipLine) { gSecond = gHipLine; aSecond = aHipLine; secondName = "hip line"; }
                            else if (shoulderLine) { gSecond = gShoulderLine; aSecond = aShoulderLine; secondName = "shoulder line"; }
                            break;
                        case "Spine": case "Chest": case "UpperChest": case "Neck": case "Head":
                            if (shoulderLine) { gSecond = gShoulderLine; aSecond = aShoulderLine; secondName = "shoulder line"; }
                            else if (hipLine) { gSecond = gHipLine; aSecond = aHipLine; secondName = "hip line"; }
                            break;
                        case "LeftFoot": case "RightFoot":
                        {
                            var shin = m.Humanoid.Replace("Foot", "LowerLeg");
                            if (Both(shin) && aChild != null)
                            {
                                gSecond = GP(G(shin)) - GP(gi);
                                aSecond = A(shin).position - at.position;
                                secondName = "shin";
                            }
                            break;
                        }
                    }
                    var aSecondF = f * aSecond;
                    if (secondName != null && Usable(gDir, gSecond) && Usable(aDirF, aSecondF))
                    {
                        align = Quaternion.LookRotation(gDir, gSecond) * Quaternion.Inverse(Quaternion.LookRotation(aDirF, aSecondF));
                        secondHow = $"and the {secondName}";
                    }
                    else
                    {
                        align = Quaternion.FromToRotation(aDirF, gDir);
                        secondHow = secondName != null ? $"(the {secondName} is too close to that direction, direction only)" : "(direction only)";
                    }
                }

                if (Mathf.Abs(roll) > 0.01f && m.Humanoid.EndsWith("Hand", StringComparison.Ordinal) && gDir.sqrMagnitude > 1e-10f)
                {
                    var side = m.Humanoid.StartsWith("Left", StringComparison.Ordinal) ? -1f : 1f;
                    align = Quaternion.AngleAxis(side * roll, gDir.normalized) * align;
                    secondHow += $", hand_roll {side * roll:0.#} degrees";
                }

                var gameRest = table.RestWorldRotation[gi];
                var bone = new Bone
                {
                    Humanoid = m.Humanoid,
                    Game = gi,
                    Avatar = at,
                    Depth = Depth(at, root),
                    GameRestInverse = Quaternion.Inverse(gameRest),
                    K = Quaternion.Inverse(gameRest) * align * f * at.rotation,
                    GameRestDir = gDir,
                    GameChild = gChild,
                    AvatarChild = aChild,
                };
                bone.Alignment = $"{how} {secondHow}; turned {Quaternion.Angle(Quaternion.identity, align):0.#} degrees onto the game's rest pose";
                rt._bones.Add(bone);
                if (m.Humanoid == "Hips") rt._hips = bone;
                rt.BoneLines.Add($"{m.Humanoid}: game {m.Game} = bone {gi} {table.Names[gi]}, avatar `{at.name}`; {bone.Alignment}");
            }

            // The forearm's roll comes from the game's hand: a share of the hand's roll about the
            // forearm goes to the forearm, so the avatar's skin does not twist only at the wrist.
            foreach (var side in new[] { "Left", "Right" })
            {
                var lower = rt.Find(side + "LowerArm");
                var hand = rt.Find(side + "Hand");
                if (lower == null || hand == null) continue;
                var axis = Quaternion.Inverse(lower.Avatar.rotation) * (hand.Avatar.position - lower.Avatar.position);
                if (axis.sqrMagnitude < 1e-10f) continue;
                lower.TwistFrom = hand;
                lower.TwistAxis = axis.normalized;
                log.Add($"{side}LowerArm takes forearm_twist ({ModSettings.F(Settings.Current.ForearmTwist)}) of the {side}Hand's roll about the forearm");
            }

            // Parents before children, so each world rotation is set after its parent's.
            rt._bones.Sort((x, y) => x.Depth.CompareTo(y.Depth));
            foreach (var l in rt.BoneLines) log.Add(l);
            if (rt._hips == null) { log.Add("no retargeting: the hips are not driven"); return null; }
            return rt;
        }

        private static bool Usable(Vector3 a, Vector3 b)
        {
            if (a.sqrMagnitude < 1e-10f || b.sqrMagnitude < 1e-10f) return false;
            var angle = Vector3.Angle(a, b);
            return angle > 15f && angle < 165f;
        }

        private static int Depth(Transform t, Transform root)
        {
            var d = 0;
            for (var c = t; c != null && Interop.Alive(c) && c.Pointer != root.Pointer && d < 256; c = c.parent) d++;
            return d;
        }

        /// <summary>Per frame, from OnLateUpdate.</summary>
        public void Drive()
        {
            var bodyPos = _bodyTr.position;
            var bodyRot = _bodyTr.rotation;
            var bodyScale = _bodyTr.lossyScale.y;
            if (Mathf.Abs(bodyScale - _appliedBodyScale) > 1e-4f) ApplyScale(bodyScale);

            _root.SetPositionAndRotation(bodyPos, bodyRot * _f);

            for (var i = 0; i < _bones.Count; i++)
            {
                var b = _bones[i];
                _body.GetBonePosition(b.Game, out b.P, out b.R);
            }
            _hips.Avatar.position = bodyPos + (_hips.P - bodyPos) * _hipsFactor;
            var share = Settings.Current.ForearmTwist;
            for (var i = 0; i < _bones.Count; i++)
            {
                var b = _bones[i];
                var rot = b.R * b.K;
                if (b.TwistFrom != null && share > 0f)
                {
                    var hand = b.TwistFrom.R * b.TwistFrom.K;
                    var twist = TwistAbout(Quaternion.Inverse(rot) * hand, b.TwistAxis);
                    rot *= Quaternion.Slerp(Quaternion.identity, twist, share);
                }
                b.Avatar.rotation = rot;
            }
        }

        /// <summary>The part of <paramref name="q"/> that turns about <paramref name="axis"/> (unit length).</summary>
        private static Quaternion TwistAbout(Quaternion q, Vector3 axis)
        {
            var d = q.x * axis.x + q.y * axis.y + q.z * axis.z;
            var t = new Quaternion(axis.x * d, axis.y * d, axis.z * d, q.w);
            var n = Mathf.Sqrt(t.x * t.x + t.y * t.y + t.z * t.z + t.w * t.w);
            if (n < 1e-6f) return Quaternion.identity;
            return new Quaternion(t.x / n, t.y / n, t.z / n, t.w / n);
        }

        private void ApplyScale(float bodyScale)
        {
            var previous = _appliedBodyScale;
            _appliedBodyScale = bodyScale;
            var target = _gameHead * bodyScale;
            _multiplier = _avatarHead > 1e-4f ? target / _avatarHead * Settings.Current.Scale : Settings.Current.Scale;
            _root.localScale = _storedRootScale * _multiplier;
            _hipsFactor = _gameHips > 1e-4f ? _avatarHips * _multiplier / (_gameHips * bodyScale) : 1f;
            ScaleLine = $"avatar root scale {_root.localScale.y:0.####} = stored root scale {_storedRootScale.y:0.####} x {_multiplier:0.####}; " +
                        $"{_multiplier:0.####} = game head height {_gameHead:0.###} m x body scale {bodyScale:0.###} / avatar head height {_avatarHead:0.###} x setting scale {ModSettings.F(Settings.Current.Scale)}; " +
                        $"hips offset factor {_hipsFactor:0.###} = avatar hips {_avatarHips * _multiplier:0.###} m / game hips {_gameHips * bodyScale:0.###} m";
            if (_scaleLines++ < (Settings.Current.LogVerbose ? 20 : 4))
                ModLog.Line($"- {ModLog.Stamp} {(previous < 0f ? "scale applied" : $"body scale changed from {previous:0.###}")}: {ScaleLine}");
        }

        private static readonly (string Upper, string Lower, string End)[] Limbs =
        {
            ("LeftUpperArm", "LeftLowerArm", "LeftHand"),
            ("RightUpperArm", "RightLowerArm", "RightHand"),
            ("LeftUpperLeg", "LeftLowerLeg", "LeftFoot"),
            ("RightUpperLeg", "RightLowerLeg", "RightFoot"),
        };
        private readonly float[] _before = new float[4], _after = new float[4];
        private int _corrections;

        /// <summary>
        /// The two-bone correction on the arms and legs, after <see cref="Drive"/>: each wrist and
        /// ankle is moved onto the game's bone position, bending in the plane of the game's own
        /// elbow or knee. The hand and the foot keep the rotation the retarget gave them. A target
        /// out of reach is pointed at and the miss stays in the numbers.
        /// </summary>
        public void Correct()
        {
            _corrections++;
            for (var k = 0; k < Limbs.Length; k++)
            {
                var u = Find(Limbs[k].Upper);
                var l = Find(Limbs[k].Lower);
                var e = Find(Limbs[k].End);
                if (u == null || l == null || e == null) { _before[k] = _after[k] = float.NaN; continue; }
                _before[k] = (e.Avatar.position - e.P).magnitude;
                var endRotation = e.Avatar.rotation;
                TwoBone.Solve(u.Avatar, l.Avatar, e.Avatar, e.P, l.P - u.P);
                e.Avatar.rotation = endRotation;
                _after[k] = (e.Avatar.position - e.P).magnitude;
                if (_before[k] > WorstCorrectionBefore) WorstCorrectionBefore = _before[k];
                if (_after[k] > WorstCorrectionAfter) WorstCorrectionAfter = _after[k];
            }
            if (_corrections % 30 == 1)
                CorrectionLine = "mirror correction, wrist and ankle miss to the game's bones before -> after: " +
                                 $"LeftHand {M(_before[0])} -> {M(_after[0])}, RightHand {M(_before[1])} -> {M(_after[1])}, " +
                                 $"LeftFoot {M(_before[2])} -> {M(_after[2])}, RightFoot {M(_before[3])} -> {M(_after[3])}";
        }

        private static string M(float v) => float.IsNaN(v) ? "-" : $"{v:0.000} m";

        /// <summary>
        /// Once a second while shown. Uses the poses sampled in the last Drive, so the game pose
        /// and the avatar pose belong to the same frame.
        /// </summary>
        public string Sample()
        {
            var sb = new StringBuilder();
            float worstMiss = 0f, worstDir = 0f, worstCheck = 0f;
            string worstDirBone = "-", worstCheckBone = "-";
            foreach (var name in new[] { "LeftHand", "RightHand", "LeftFoot", "RightFoot", "Head" })
            {
                var b = Find(name);
                if (b == null) { sb.Append($"{name} -; "); continue; }
                var miss = (b.Avatar.position - b.P).magnitude;
                if (name != "Head" && miss > worstMiss) worstMiss = miss;
                sb.Append($"{name} {miss:0.000} m; ");
            }
            for (var i = 0; i < _bones.Count; i++)
            {
                var b = _bones[i];
                if (b.GameChild < 0 || b.AvatarChild == null) continue;
                Vector3 childPos;
                var child = FindByGame(b.GameChild);
                if (child != null) childPos = child.P;
                else _body.GetBonePosition(b.GameChild, out childPos, out _);
                var gameDir = childPos - b.P;
                var avatarDir = b.AvatarChild.position - b.Avatar.position;
                if (gameDir.sqrMagnitude < 1e-10f || avatarDir.sqrMagnitude < 1e-10f) continue;
                var d = Vector3.Angle(gameDir, avatarDir);
                if (d > worstDir) { worstDir = d; worstDirBone = b.Humanoid; }
                // The game's own consistency: its bone rotation, applied to its rest direction,
                // should point where its positions say the bone points.
                var predicted = b.R * (b.GameRestInverse * b.GameRestDir);
                var c = Vector3.Angle(predicted, gameDir);
                if (c > worstCheck) { worstCheck = c; worstCheckBone = b.Humanoid; }
            }
            WorstMiss = Math.Max(WorstMiss, worstMiss);
            WorstDirection = Math.Max(WorstDirection, worstDir);
            WorstGameCheck = Math.Max(WorstGameCheck, worstCheck);
            LastPoseLine = $"miss to the game's bones: {sb}largest direction difference to the game pose {worstDir:0.0} degrees at {worstDirBone}; " +
                           $"game rotation check largest {worstCheck:0.0} degrees at {worstCheckBone}; body scale {_appliedBodyScale:0.###}, avatar multiplier {_multiplier:0.###}";
            return LastPoseLine;
        }

        private Bone Find(string humanoid)
        {
            for (var i = 0; i < _bones.Count; i++) if (_bones[i].Humanoid == humanoid) return _bones[i];
            return null;
        }

        private Bone FindByGame(int game)
        {
            for (var i = 0; i < _bones.Count; i++) if (_bones[i].Game == game) return _bones[i];
            return null;
        }
    }
}
