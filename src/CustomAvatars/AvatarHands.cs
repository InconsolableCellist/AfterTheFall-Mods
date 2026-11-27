using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// The avatar's two hands, lined up with the game's gloves.
    ///
    /// Both hands get a frame built the same way on both rigs: z from the wrist to the middle
    /// finger's base, y = z x (little finger's base to index finger's base). Built the same way on
    /// the avatar's bones at rest and on the glove's bones each frame, the two frames mean the
    /// same thing on any rig whatever its bone axes are, so the avatar's hand bone is given the
    /// glove's frame times its own rest rotation in its frame.
    ///
    /// Position: with <c>hand_anchor = palm</c> the avatar's grip (the mean of its four finger
    /// bases) goes on the glove's grip; with <c>wrist</c> its wrist joint goes on the glove's.
    ///
    /// Fingers: each glove finger bone's rotation relative to its rest rotation, measured in the
    /// glove's frame, is put on the matching avatar finger bone in the avatar's frame, after the
    /// avatar bone's rest direction is turned onto the glove bone's rest direction. So a finger
    /// points where the glove's finger points whatever either rig's rest curl or bone axes are,
    /// which is the job the Dungeons of Eternity mod's HandPoser does with per-finger bend axes.
    /// A finger or a segment the avatar lacks is skipped.
    /// </summary>
    public sealed class AvatarHands
    {
        private static readonly string[] Segments = { "Proximal", "Intermediate", "Distal" };

        public sealed class Side
        {
            public bool IsLeft;
            public string Name;
            public Transform Hand;
            public readonly Transform[][] Fingers = new Transform[5][];
            public Quaternion HandInFrame;
            public Vector3 GripInFrame;           // rest units: model units at the stored root scale over that scale
            public float RestWristToMiddle;       // rest units
            public readonly Quaternion[][] RestInFrame = new Quaternion[5][];
            public readonly Vector3[][] RestDir = new Vector3[5][];
            public bool Ok;
            public string Line = "";

            // The mapping onto one glove, made when that glove is first used.
            public int MappedGlove;
            public readonly Quaternion[][] K = new Quaternion[5][];
            public readonly int[][] GloveBone = new int[5][];
            public string MapLine = "";
            public int MappedBones;

            public float Fit = 1f;
            public float GloveLength;
            public Vector3 HandRestScale = Vector3.one;
        }

        public Side Left { get; private set; }
        public Side Right { get; private set; }
        private readonly string _label;
        private readonly Transform _root;
        private readonly float _restRootScale;
        public string FingerLine { get; private set; } = "not applied yet";
        public readonly List<string> Lines = new List<string>();

        private AvatarHands(string label, Transform root)
        {
            _label = label;
            _root = root;
            _restRootScale = Math.Max(1e-6f, root.Lossy().y);
        }

        /// <summary>Must be called while the avatar stands at rest at the origin.</summary>
        public static AvatarHands Build(AvatarModel model, string label, bool log)
        {
            var h = new AvatarHands(label, model.Nodes[0]);
            h.Left = h.BuildSide(model, true);
            h.Right = h.BuildSide(model, false);
            foreach (var s in new[] { h.Left, h.Right }) h.Lines.Add($"{label} {s.Name} hand: {s.Line}");
            if (log) foreach (var l in h.Lines) ModLog.Line("- " + l);
            return h;
        }

        private Side BuildSide(AvatarModel model, bool isLeft)
        {
            var side = isLeft ? "Left" : "Right";
            var s = new Side { IsLeft = isLeft, Name = side, Hand = model.Bone(side + "Hand") };
            if (s.Hand == null) { s.Line = "no hand bone"; return s; }
            s.HandRestScale = s.Hand.LScale();
            var found = new List<string>();
            for (var f = 0; f < 5; f++)
            {
                var chain = new List<Transform>();
                foreach (var seg in Segments)
                {
                    var t = model.Bone(side + Glove.FingerNames[f] + seg);
                    if (t != null) chain.Add(t);
                }
                if (chain.Count == 0) continue;
                s.Fingers[f] = chain.ToArray();
                found.Add($"{Glove.FingerNames[f]} {chain.Count}");
            }
            if (!Frame(s.Hand.Pos(), s.Fingers, out var frame, out var grip))
            {
                s.Line = $"no hand frame (needs the index and middle finger bases and the little or ring base); fingers found: {(found.Count == 0 ? "none" : string.Join(", ", found))}";
                return s;
            }
            var inv = Quaternion.Inverse(frame);
            s.HandInFrame = inv * s.Hand.Rot();
            s.GripInFrame = inv * (grip - s.Hand.Pos()) / _restRootScale;
            s.RestWristToMiddle = (s.Fingers[2][0].Pos() - s.Hand.Pos()).magnitude / _restRootScale;
            for (var f = 0; f < 5; f++)
            {
                var c = s.Fingers[f];
                if (c == null) continue;
                s.RestInFrame[f] = new Quaternion[c.Length];
                s.RestDir[f] = new Vector3[c.Length];
                for (var j = 0; j < c.Length; j++)
                {
                    s.RestInFrame[f][j] = inv * c[j].Rot();
                    var d = j + 1 < c.Length ? c[j + 1].Pos() - c[j].Pos() : c[j].Pos() - (j > 0 ? c[j - 1].Pos() : s.Hand.Pos());
                    s.RestDir[f][j] = inv * d;
                }
            }
            s.Ok = true;
            s.Line = $"fingers {string.Join(", ", found)}; wrist to middle base {s.RestWristToMiddle:0.000} m at rest (root scale 1); " +
                     $"grip {s.GripInFrame.magnitude:0.000} m from the wrist; hand bone's own axes in the hand frame: fingers along its {Closest(s.HandInFrame, Vector3.forward)}, " +
                     $"f x a along its {Closest(s.HandInFrame, Vector3.up)}";
            return s;
        }

        private static string Closest(Quaternion boneInFrame, Vector3 frameDirection)
        {
            // Which of the bone's axes lies nearest the frame direction.
            var best = ""; var bestDot = 0f;
            foreach (var (axis, name) in new[] { (Vector3.right, "X"), (Vector3.up, "Y"), (Vector3.forward, "Z") })
            {
                var d = Vector3.Dot(boneInFrame * axis, frameDirection);
                if (Mathf.Abs(d) <= Mathf.Abs(bestDot)) continue;
                bestDot = d;
                best = (d < 0f ? "-" : "+") + name;
            }
            return best;
        }

        private static bool Frame(Vector3 wrist, Transform[][] fingers, out Quaternion frame, out Vector3 grip)
        {
            frame = Quaternion.identity;
            grip = Vector3.zero;
            var index = fingers[1]?[0];
            var middle = fingers[2]?[0];
            var outer = fingers[4]?[0] ?? fingers[3]?[0];
            if (index == null || middle == null || outer == null) return false;
            var f = middle.Pos() - wrist;
            var a = index.Pos() - outer.Pos();
            var n = Vector3.Cross(f, a);
            if (f.sqrMagnitude < 1e-10f || n.sqrMagnitude < 1e-12f) return false;
            frame = Quaternion.LookRotation(f, n);
            var count = 0;
            for (var k = 1; k < 5; k++) if (fingers[k] != null) { grip += fingers[k][0].Pos(); count++; }
            grip /= Math.Max(1, count);
            return true;
        }

        public Side For(bool left) => left ? Left : Right;

        /// <summary>hand_fit as a blend: 0 keeps the avatar's own size, 1 is the glove's, between moves the factor that far.</summary>
        public static float Blend(float toGlove) => Mathf.Lerp(1f, Mathf.Clamp(toGlove, 0.5f, 2f), Mathf.Clamp01(Settings.Current.HandFitAmount));

        /// <summary>Whether the glove's finger pose can go onto this side: the avatar has a knuckle frame and the glove's live pose is read.</summary>
        public bool Usable(Side s, Glove g) => s != null && s.Ok && g != null && g.PoseValid;

        /// <summary>
        /// Where the avatar's hand bone has to go for its hand to sit on the glove: its rotation,
        /// the position of its wrist joint, and the finger direction for the elbow pole. Works
        /// from whatever the glove can give (<see cref="Glove.Target"/>); returns the source, or
        /// None when the glove gives nothing. The hand_fit factor goes into <see cref="Side.Fit"/>.
        /// </summary>
        public Glove.TargetSource WristTarget(Side s, Glove g, out Vector3 position, out Quaternion rotation, out Vector3 fingers)
        {
            position = Vector3.zero; rotation = Quaternion.identity; fingers = Vector3.forward;
            if (s == null || s.Hand == null || g == null) return Glove.TargetSource.None;
            var source = g.Target(out var wrist, out var frame, out var grip, out var gloveLength);
            if (source == Glove.TargetSource.None) return source;
            var rootScale = _root.Lossy().y;
            s.Fit = 1f;
            if (Settings.Current.HandFit && s.Ok && gloveLength > 1e-4f && s.RestWristToMiddle > 1e-5f && rootScale > 1e-5f)
                s.Fit = Blend(gloveLength / (s.RestWristToMiddle * rootScale));
            s.GloveLength = gloveLength;
            rotation = frame * (s.Ok ? s.HandInFrame : Quaternion.identity);
            fingers = frame * Vector3.forward;
            var palm = Settings.Current.HandAnchor == HandAnchor.Palm && s.Ok && source != Glove.TargetSource.HandObjectOnly;
            position = palm ? grip - frame * (s.GripInFrame * rootScale * s.Fit) : wrist;
            return source;
        }

        /// <summary>The finger pose of the glove on this side, in the avatar's hand frame <paramref name="frame"/>.</summary>
        public void ApplyFingers(Side s, Glove g, Quaternion frame)
        {
            if (!Settings.Current.FingerPose || !Usable(s, g)) return;
            if (s.MappedGlove != g.Id) Map(s, g);
            for (var f = 0; f < 5; f++)
            {
                var c = s.Fingers[f];
                var k = s.K[f];
                var gb = s.GloveBone[f];
                if (c == null || k == null || gb == null) continue;
                for (var j = 0; j < c.Length && j < gb.Length; j++)
                {
                    if (gb[j] < 0) continue;
                    c[j].SetRot(frame * g.DeltaInFrame(gb[j]) * k[j]);
                }
            }
        }

        private int _lineFrames;
        private string _lineLeft = "", _lineRight = "";

        /// <summary>
        /// For the mirror instance and other players' avatars: the fingers only, in the frame its
        /// hand bone already has. Per frame and without garbage; the text for the log
        /// (<see cref="FingerLine"/>) is built every 60th frame only.
        /// </summary>
        public void ApplyFingersOnly(Glove left, Glove right)
        {
            var text = _lineFrames++ % 60 == 0;
            One(Left, left, text, ref _lineLeft);
            One(Right, right, text, ref _lineRight);
            if (text) FingerLine = _lineLeft + _lineRight;
        }

        private void One(Side s, Glove g, bool text, ref string line)
        {
            if (s?.Hand != null && g != null)
            {
                // hand_fit on the mirror instance too: the glove's live length when it has one.
                s.Fit = 1f;
                if (Settings.Current.HandFit && s.Ok && g.PoseValid && s.RestWristToMiddle > 1e-5f)
                {
                    var rootScale = _root.Lossy().y;
                    if (rootScale > 1e-5f) s.Fit = Blend(g.WristToMiddle / (s.RestWristToMiddle * rootScale));
                }
                s.Hand.SetLScale(s.HandRestScale * s.Fit);
            }
            if (!Usable(s, g)) { if (text) line = $"{s?.Name} not applied ({Why(s, g)}); "; return; }
            var frame = s.Hand.Rot() * Quaternion.Inverse(s.HandInFrame);
            ApplyFingers(s, g, frame);
            if (text) line = $"{s.Name} {s.MappedBones} bones; ";
        }

        /// <summary>
        /// Per finger: the glove's curl now (angle between the chain's first and last bone) and at
        /// rest, and the avatar finger's curl now and at rest, in degrees. Shows whether the glove's
        /// rotations arrive and whether they end up on the avatar.
        /// </summary>
        public string CurlLine(Side s, Glove g)
        {
            if (s == null || !s.Ok) return "no avatar hand frame";
            var sb = new StringBuilder();
            for (var f = 0; f < 5; f++)
            {
                var c = s.Fingers[f];
                var gc = g?.Chains[f];
                sb.Append(Glove.FingerNames[f][0]).Append(' ');
                if (gc != null && gc.Length >= 3 && g.PoseValid && g.RestDirInFrame != null)
                {
                    var live = Vector3.Angle(g.WorldPos[gc[1]] - g.WorldPos[gc[0]], g.WorldPos[gc[gc.Length - 1]] - g.WorldPos[gc[gc.Length - 2]]);
                    var rest = Vector3.Angle(g.RestDirInFrame[gc[0]], g.RestDirInFrame[gc[gc.Length - 1]]);
                    sb.Append($"glove {live:0} (rest {rest:0})");
                }
                else sb.Append("glove -");
                if (c != null && c.Length >= 3)
                {
                    var now = Vector3.Angle(c[1].Pos() - c[0].Pos(), c[c.Length - 1].Pos() - c[c.Length - 2].Pos());
                    var rest = Vector3.Angle(s.RestDir[f][0], s.RestDir[f][c.Length - 1]);
                    sb.Append($" paw {now:0} (rest {rest:0})");
                }
                else sb.Append(" paw -");
                sb.Append(f < 4 ? ", " : "");
            }
            return sb.ToString();
        }

        /// <summary>How many of the avatar's finger bones some skinned mesh is weighted to (a finger no mesh uses cannot be seen to move).</summary>
        public string SkinCheck(AvatarModel model)
        {
            var used = new HashSet<IntPtr>();
            foreach (var r in model.Renderers)
            {
                if (!(r is SkinnedMeshRenderer smr)) continue;
                try { var bones = smr.bones; for (var i = 0; bones != null && i < bones.Length; i++) if (bones[i] != null) used.Add(bones[i].Pointer); } catch { }
            }
            int total = 0, inMesh = 0;
            foreach (var s in new[] { Left, Right })
                for (var f = 0; s != null && f < 5; f++)
                    if (s.Fingers[f] != null) foreach (var t in s.Fingers[f]) { total++; if (used.Contains(t.Pointer)) inMesh++; }
            return $"{inMesh} of {total} finger bones are in a skinned mesh's bone list";
        }

        public static string Why(Side s, Glove g)
        {
            if (s == null || !s.Ok) return s == null ? "no hand" : s.Line;
            if (g == null) return "no local glove";
            if (g.FingersWhy.Length > 0) return $"glove fingers not usable: {g.FingersWhy}";
            if (!g.SpaceDecided) return $"the matrices' space is {g.Space}";
            if (!g.MirrorDecided) return "mirroring not decided yet";
            if (!g.RotationKnown) return "the glove's rotation is not known (mirror axis not found)";
            if (!g.PoseValid) return "glove pose not read this frame";
            return "ok";
        }

        private void Map(Side s, Glove g)
        {
            s.MappedGlove = g.Id;
            s.MappedBones = 0;
            var sb = new StringBuilder();
            for (var f = 0; f < 5; f++)
            {
                var c = s.Fingers[f];
                var gc = g.Chains[f];
                s.K[f] = null;
                s.GloveBone[f] = null;
                if (c == null || gc == null) { sb.Append($"{Glove.FingerNames[f]} skipped ({(c == null ? "the avatar has no such finger" : "the glove has no such chain")}); "); continue; }
                s.K[f] = new Quaternion[c.Length];
                s.GloveBone[f] = new int[c.Length];
                var pairs = new List<string>();
                for (var j = 0; j < c.Length; j++)
                {
                    if (j >= gc.Length) { s.GloveBone[f][j] = -1; pairs.Add($"`{c[j].name}` -> none"); continue; }
                    var gb = gc[j];
                    s.GloveBone[f][j] = gb;
                    var align = Quaternion.FromToRotation(s.RestDir[f][j], g.RestDirInFrame[gb]);
                    s.K[f][j] = align * s.RestInFrame[f][j];
                    s.MappedBones++;
                    pairs.Add($"`{c[j].name}` -> glove bone {gb} (rest directions {Vector3.Angle(s.RestDir[f][j], g.RestDirInFrame[gb]):0} degrees apart)");
                }
                sb.Append($"{Glove.FingerNames[f]}: {string.Join(", ", pairs)}; ");
            }
            s.MapLine = $"{_label} {s.Name} fingers matched to the {g.Label}: {sb}";
            ModLog.Line($"- {ModLog.Stamp} {s.MapLine}");
            Lines.Add(s.MapLine);
        }
    }
}
