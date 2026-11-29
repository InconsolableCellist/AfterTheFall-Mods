using System;
using System.Collections.Generic;
using System.Text;

namespace AtfGloveMath
{
    /// <summary>A plain 3-vector, so this file runs without Unity (see src/GloveTest).</summary>
    public struct V3
    {
        public float X, Y, Z;
        public V3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V3 operator -(V3 a) => new V3(-a.X, -a.Y, -a.Z);
        public static V3 operator *(V3 a, float s) => new V3(a.X * s, a.Y * s, a.Z * s);
        public static V3 operator /(V3 a, float s) => new V3(a.X / s, a.Y / s, a.Z / s);
        public static float Dot(V3 a, V3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static V3 Cross(V3 a, V3 b) => new V3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public float Length => (float)Math.Sqrt(X * X + Y * Y + Z * Z);
        public V3 Normalized { get { var l = Length; return l < 1e-12f ? new V3(0, 0, 0) : this / l; } }
        public float this[int i] { get => i == 0 ? X : i == 1 ? Y : Z; set { if (i == 0) X = value; else if (i == 1) Y = value; else Z = value; } }
        public static float Angle(V3 a, V3 b)
        {
            var d = a.Length * b.Length;
            if (d < 1e-12f) return 0f;
            var c = Math.Max(-1f, Math.Min(1f, Dot(a, b) / d));
            return (float)(Math.Acos(c) * 180.0 / Math.PI);
        }
        public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
    }

    /// <summary>
    /// A 4x4 matrix with the same field names as UnityEngine.Matrix4x4 (mRC: row R, column C),
    /// acting on column vectors, so it converts field by field.
    /// </summary>
    public struct M4
    {
        public float m00, m01, m02, m03, m10, m11, m12, m13, m20, m21, m22, m23, m30, m31, m32, m33;

        public static M4 Identity => new M4 { m00 = 1, m11 = 1, m22 = 1, m33 = 1 };

        public float this[int r, int c]
        {
            get
            {
                switch (r * 4 + c)
                {
                    case 0: return m00; case 1: return m01; case 2: return m02; case 3: return m03;
                    case 4: return m10; case 5: return m11; case 6: return m12; case 7: return m13;
                    case 8: return m20; case 9: return m21; case 10: return m22; case 11: return m23;
                    case 12: return m30; case 13: return m31; case 14: return m32; default: return m33;
                }
            }
            set
            {
                switch (r * 4 + c)
                {
                    case 0: m00 = value; break; case 1: m01 = value; break; case 2: m02 = value; break; case 3: m03 = value; break;
                    case 4: m10 = value; break; case 5: m11 = value; break; case 6: m12 = value; break; case 7: m13 = value; break;
                    case 8: m20 = value; break; case 9: m21 = value; break; case 10: m22 = value; break; case 11: m23 = value; break;
                    case 12: m30 = value; break; case 13: m31 = value; break; case 14: m32 = value; break; default: m33 = value; break;
                }
            }
        }

        public V3 Translation => new V3(m03, m13, m23);
        public V3 Column(int c) => new V3(this[0, c], this[1, c], this[2, c]);

        public static M4 operator *(M4 a, M4 b)
        {
            var r = new M4();
            for (var i = 0; i < 4; i++)
                for (var j = 0; j < 4; j++)
                {
                    var s = 0f;
                    for (var k = 0; k < 4; k++) s += a[i, k] * b[k, j];
                    r[i, j] = s;
                }
            return r;
        }

        public V3 MultiplyPoint(V3 p) => new V3(m00 * p.X + m01 * p.Y + m02 * p.Z + m03, m10 * p.X + m11 * p.Y + m12 * p.Z + m13, m20 * p.X + m21 * p.Y + m22 * p.Z + m23);
        public V3 MultiplyVector(V3 p) => new V3(m00 * p.X + m01 * p.Y + m02 * p.Z, m10 * p.X + m11 * p.Y + m12 * p.Z, m20 * p.X + m21 * p.Y + m22 * p.Z);

        /// <summary>The matrix that negates one axis (0 x, 1 y, 2 z); the identity for -1.</summary>
        public static M4 Mirror(int axis)
        {
            var m = Identity;
            if (axis >= 0 && axis < 3) m[axis, axis] = -1f;
            return m;
        }

        public static M4 TR(V3 t, M4 rotation)
        {
            var m = rotation;
            m.m03 = t.X; m.m13 = t.Y; m.m23 = t.Z;
            m.m30 = 0; m.m31 = 0; m.m32 = 0; m.m33 = 1;
            return m;
        }

        /// <summary>A rotation of <paramref name="degrees"/> about a unit axis.</summary>
        public static M4 Rotation(V3 axis, float degrees)
        {
            var a = axis.Normalized;
            var r = degrees * Math.PI / 180.0;
            var c = (float)Math.Cos(r); var s = (float)Math.Sin(r); var t = 1f - c;
            return new M4
            {
                m00 = t * a.X * a.X + c, m01 = t * a.X * a.Y - s * a.Z, m02 = t * a.X * a.Z + s * a.Y,
                m10 = t * a.X * a.Y + s * a.Z, m11 = t * a.Y * a.Y + c, m12 = t * a.Y * a.Z - s * a.X,
                m20 = t * a.X * a.Z - s * a.Y, m21 = t * a.Y * a.Z + s * a.X, m22 = t * a.Z * a.Z + c,
                m33 = 1,
            };
        }

        public static M4 Scale(float s) => new M4 { m00 = s, m11 = s, m22 = s, m33 = 1 };

        /// <summary>The general inverse, by cofactors. A singular matrix gives the identity.</summary>
        public M4 Inverse()
        {
            var a = new float[16];
            for (var i = 0; i < 16; i++) a[i] = this[i / 4, i % 4];
            var inv = new float[16];
            inv[0] = a[5] * a[10] * a[15] - a[5] * a[11] * a[14] - a[9] * a[6] * a[15] + a[9] * a[7] * a[14] + a[13] * a[6] * a[11] - a[13] * a[7] * a[10];
            inv[4] = -a[4] * a[10] * a[15] + a[4] * a[11] * a[14] + a[8] * a[6] * a[15] - a[8] * a[7] * a[14] - a[12] * a[6] * a[11] + a[12] * a[7] * a[10];
            inv[8] = a[4] * a[9] * a[15] - a[4] * a[11] * a[13] - a[8] * a[5] * a[15] + a[8] * a[7] * a[13] + a[12] * a[5] * a[11] - a[12] * a[7] * a[9];
            inv[12] = -a[4] * a[9] * a[14] + a[4] * a[10] * a[13] + a[8] * a[5] * a[14] - a[8] * a[6] * a[13] - a[12] * a[5] * a[10] + a[12] * a[6] * a[9];
            inv[1] = -a[1] * a[10] * a[15] + a[1] * a[11] * a[14] + a[9] * a[2] * a[15] - a[9] * a[3] * a[14] - a[13] * a[2] * a[11] + a[13] * a[3] * a[10];
            inv[5] = a[0] * a[10] * a[15] - a[0] * a[11] * a[14] - a[8] * a[2] * a[15] + a[8] * a[3] * a[14] + a[12] * a[2] * a[11] - a[12] * a[3] * a[10];
            inv[9] = -a[0] * a[9] * a[15] + a[0] * a[11] * a[13] + a[8] * a[1] * a[15] - a[8] * a[3] * a[13] - a[12] * a[1] * a[11] + a[12] * a[3] * a[9];
            inv[13] = a[0] * a[9] * a[14] - a[0] * a[10] * a[13] - a[8] * a[1] * a[14] + a[8] * a[2] * a[13] + a[12] * a[1] * a[10] - a[12] * a[2] * a[9];
            inv[2] = a[1] * a[6] * a[15] - a[1] * a[7] * a[14] - a[5] * a[2] * a[15] + a[5] * a[3] * a[14] + a[13] * a[2] * a[7] - a[13] * a[3] * a[6];
            inv[6] = -a[0] * a[6] * a[15] + a[0] * a[7] * a[14] + a[4] * a[2] * a[15] - a[4] * a[3] * a[14] - a[12] * a[2] * a[7] + a[12] * a[3] * a[6];
            inv[10] = a[0] * a[5] * a[15] - a[0] * a[7] * a[13] - a[4] * a[1] * a[15] + a[4] * a[3] * a[13] + a[12] * a[1] * a[7] - a[12] * a[3] * a[5];
            inv[14] = -a[0] * a[5] * a[14] + a[0] * a[6] * a[13] + a[4] * a[1] * a[14] - a[4] * a[2] * a[13] - a[12] * a[1] * a[6] + a[12] * a[2] * a[5];
            inv[3] = -a[1] * a[6] * a[11] + a[1] * a[7] * a[10] + a[5] * a[2] * a[11] - a[5] * a[3] * a[10] - a[9] * a[2] * a[7] + a[9] * a[3] * a[6];
            inv[7] = a[0] * a[6] * a[11] - a[0] * a[7] * a[10] - a[4] * a[2] * a[11] + a[4] * a[3] * a[10] + a[8] * a[2] * a[7] - a[8] * a[3] * a[6];
            inv[11] = -a[0] * a[5] * a[11] + a[0] * a[7] * a[9] + a[4] * a[1] * a[11] - a[4] * a[3] * a[9] - a[8] * a[1] * a[7] + a[8] * a[3] * a[5];
            inv[15] = a[0] * a[5] * a[10] - a[0] * a[6] * a[9] - a[4] * a[1] * a[10] + a[4] * a[2] * a[9] + a[8] * a[1] * a[6] - a[8] * a[2] * a[5];
            var det = a[0] * inv[0] + a[1] * inv[4] + a[2] * inv[8] + a[3] * inv[12];
            if (Math.Abs(det) < 1e-12) return Identity;
            var r = new M4();
            for (var i = 0; i < 16; i++) r[i / 4, i % 4] = inv[i] / det;
            return r;
        }

        /// <summary>The rotation part with each column normalised (scale removed).</summary>
        public M4 RotationOnly()
        {
            var r = Identity;
            for (var c = 0; c < 3; c++)
            {
                var col = Column(c).Normalized;
                r[0, c] = col.X; r[1, c] = col.Y; r[2, c] = col.Z;
            }
            return r;
        }

        public M4 Transposed3()
        {
            var r = Identity;
            for (var i = 0; i < 3; i++) for (var j = 0; j < 3; j++) r[i, j] = this[j, i];
            return r;
        }
    }

    /// <summary>
    /// The parts of reading the game's gloves that are pure geometry: the finger layout from the
    /// hierarchy, the test of how the finger matrices are to be read, the skeleton's handedness,
    /// and how the two hands are mirrored. No Unity type is used, so src/GloveTest runs it on
    /// synthetic hands outside the game.
    /// </summary>
    public static class GloveMath
    {
        public static readonly string[] FingerNames = { "Thumb", "Index", "Middle", "Ring", "Little" };

        public sealed class Layout
        {
            public int Root = -1;
            public int Wrist = -1;
            public readonly int[][] Chains = new int[5][];
            public bool Ok;
            public string Why = "";
            public readonly List<string> Lines = new List<string>();
            /// <summary>Index, middle and (little or ring) bases exist: a knuckle frame can be built.</summary>
            public bool HasFrame => Ok && Chains[1] != null && Chains[2] != null && (Chains[4] != null || Chains[3] != null);
            public int Outer => Chains[4] != null ? Chains[4][0] : Chains[3] != null ? Chains[3][0] : -1;
        }

        /// <summary>
        /// The finger chains from the hierarchy, whatever the parent indices are: the root is the
        /// bone with no parent; every child of the root that has children starts a chain, followed
        /// while each bone has one child; a chain that splits again is followed to its single-child
        /// branches. A child of the root with no children is not a finger. The wrist is
        /// <paramref name="wristBone"/> (the game's constant) when it exists, else the root.
        ///
        /// Naming: the thumb is the chain whose direction is farthest from the mean of the other
        /// chains; the others are index, middle, ring and little by the distance of their base
        /// from the thumb's base, nearest first.
        /// </summary>
        public static Layout FindLayout(int[] parent, V3[] rest, int wristBone)
        {
            var l = new Layout();
            var n = parent?.Length ?? 0;
            if (n == 0 || rest == null || rest.Length < n) { l.Why = "no hierarchy or rest pose"; return l; }
            var children = new List<int>[n];
            for (var i = 0; i < n; i++) children[i] = new List<int>();
            var roots = new List<int>();
            for (var i = 0; i < n; i++)
            {
                var p = parent[i];
                if (p < 0 || p >= n || p == i) roots.Add(i);
                else children[p].Add(i);
            }
            if (roots.Count != 1) { l.Why = $"{roots.Count} bones have no parent, one expected"; return l; }
            l.Root = roots[0];
            l.Wrist = wristBone >= 0 && wristBone < n ? wristBone : l.Root;

            var chains = new List<List<int>>();
            var leaves = new List<int>();
            void Walk(int start, List<int> into)
            {
                var cur = start;
                into.Add(cur);
                var guard = 0;
                while (children[cur].Count == 1 && guard++ < 16) { cur = children[cur][0]; into.Add(cur); }
            }
            foreach (var c in children[l.Root])
            {
                if (children[c].Count == 0) { leaves.Add(c); continue; }
                if (children[c].Count == 1) { var chain = new List<int>(); Walk(c, chain); chains.Add(chain); continue; }
                // A palm bone the fingers branch from: each branch is a chain.
                foreach (var b in children[c]) { var chain = new List<int>(); Walk(b, chain); chains.Add(chain); }
            }
            l.Lines.Add($"root bone {l.Root}, wrist bone {l.Wrist} ({(l.Wrist == l.Root ? "the root" : children[l.Wrist].Count == 0 ? $"a leaf, parent {parent[l.Wrist]}" : $"{children[l.Wrist].Count} children")}); " +
                        $"{chains.Count} chains from the root's children: {string.Join("; ", chains.ConvertAll(c => "[" + string.Join(", ", c) + "]"))}; " +
                        $"childless children of the root: [{string.Join(", ", leaves)}]");
            if (chains.Count < 4) { l.Why = $"{chains.Count} finger chains found, at least 4 needed"; return l; }
            if (chains.Count > 5) { l.Why = $"{chains.Count} finger chains found, at most 5 expected"; return l; }

            var dir = new V3[chains.Count];
            for (var k = 0; k < chains.Count; k++)
            {
                var c = chains[k];
                dir[k] = rest[c[c.Count - 1]] - rest[c[0]];
                if (dir[k].Length < 1e-6f) dir[k] = rest[c[0]] - rest[l.Wrist];
            }
            var thumb = -1;
            var bestAngle = -1f;
            var angles = new float[chains.Count];
            for (var k = 0; k < chains.Count; k++)
            {
                var mean = new V3();
                for (var j = 0; j < chains.Count; j++) if (j != k) mean = mean + dir[j].Normalized;
                angles[k] = V3.Angle(dir[k], mean);
                if (angles[k] > bestAngle) { bestAngle = angles[k]; thumb = k; }
            }
            var others = new List<int>();
            for (var k = 0; k < chains.Count; k++) if (k != thumb) others.Add(k);
            var thumbBase = rest[chains[thumb][0]];
            others.Sort((x, y) => (rest[chains[x][0]] - thumbBase).Length.CompareTo((rest[chains[y][0]] - thumbBase).Length));
            l.Chains[0] = chains[thumb].ToArray();
            for (var j = 0; j < others.Count && j < 4; j++) l.Chains[1 + j] = chains[others[j]].ToArray();

            var sb = new StringBuilder();
            for (var f = 0; f < 5; f++)
            {
                var c = l.Chains[f];
                if (c == null) { sb.Append($"{FingerNames[f]} missing; "); continue; }
                var lengths = new List<string>();
                for (var j = 0; j < c.Length; j++)
                {
                    var from = j == 0 ? rest[l.Wrist] : rest[c[j - 1]];
                    lengths.Add($"{(rest[c[j]] - from).Length * 1000f:0}");
                }
                var k = chains.FindIndex(x => x[0] == c[0]);
                sb.Append($"{FingerNames[f]} bones [{string.Join(", ", c)}], rest lengths from the wrist {string.Join(" / ", lengths)} mm, " +
                          $"{angles[k]:0} degrees from the others' mean direction, base {(rest[c[0]] - thumbBase).Length * 1000f:0} mm from the thumb's base; ");
            }
            l.Lines.Add(sb.ToString());
            l.Ok = true;
            return l;
        }

        public enum SpaceKind { Unknown, BoneToHand, SkinToHand, BoneToWorld, SkinToWorld, Failed }

        public static readonly SpaceKind[] Readings = { SpaceKind.BoneToHand, SpaceKind.SkinToHand, SpaceKind.BoneToWorld, SpaceKind.SkinToWorld };

        public static bool IsWorld(SpaceKind k) => k == SpaceKind.BoneToWorld || k == SpaceKind.SkinToWorld;
        public static bool IsSkin(SpaceKind k) => k == SpaceKind.SkinToHand || k == SpaceKind.SkinToWorld;

        /// <summary>The bone-to-mesh (or bone-to-world) matrix of bone i under one reading.</summary>
        public static M4 Candidate(SpaceKind kind, M4 raw, M4[] bindInverse, int i) => IsSkin(kind) ? raw * bindInverse[i] : raw;

        public struct Score
        {
            public bool Pass;
            public float Median, Spread, Near;
            /// <summary>The one bone farthest from the common fraction, left out of <see cref="Spread"/>.</summary>
            public float Outlier;
            public int OutlierBone;
            public int Bones;
            public string Text;
        }

        /// <summary>
        /// One reading tested against one frame: every bone (except those hanging from the root)
        /// must keep one common fraction of its rest length within 10 %, and the wrist must sit
        /// within 0.35 m of the hand object. One bone may be off by up to 30 %: in the hub, with
        /// Valve Index controllers and an open hand, one bone (16) read 1.12 to 1.13 of its rest
        /// length in every frame while all the others read 1.00, and 0.9.2 failed the decision
        /// on that alone. A wrong reading misses by far more (twice the length, or metres away). <paramref name="handToWorld"/> is the hand object's
        /// local-to-world matrix, <paramref name="handScale"/> its world scale.
        /// </summary>
        public static Score ScoreReading(SpaceKind kind, M4[] raw, M4[] bindInverse, int[] parent, int root, int wrist, V3[] rest,
                                         M4 handToWorld, float handScale)
        {
            var s = new Score();
            if (IsSkin(kind) && bindInverse == null) { s.Text = $"{kind}: no bind poses"; return s; }
            var n = parent.Length;
            var pos = new V3[n];
            for (var i = 0; i < n; i++)
            {
                var t = Candidate(kind, raw[i], bindInverse, i).Translation;
                pos[i] = IsWorld(kind) ? t : handToWorld.MultiplyPoint(t);
            }
            var ratios = new List<float>();
            var byBone = new List<(int bone, float ratio)>();
            for (var i = 0; i < n; i++)
            {
                var p = parent[i];
                if (p < 0 || p >= n || p == root) continue;
                var r = (rest[i] - rest[p]).Length * handScale;
                if (r < 0.002f) continue;
                ratios.Add((pos[i] - pos[p]).Length / r);
                byBone.Add((i, ratios[ratios.Count - 1]));
            }
            s.Bones = ratios.Count;
            if (ratios.Count < 4) { s.Text = $"{kind}: too few bones ({ratios.Count})"; return s; }
            ratios.Sort();
            s.Median = ratios[ratios.Count / 2];
            // The largest deviation is the outlier; the spread is the largest of the rest.
            s.OutlierBone = -1;
            foreach (var (bone, r) in byBone)
            {
                var d = Math.Abs(r / Math.Max(1e-6f, s.Median) - 1f);
                if (d > s.Outlier) { s.Spread = Math.Max(s.Spread, s.Outlier); s.Outlier = d; s.OutlierBone = bone; }
                else s.Spread = Math.Max(s.Spread, d);
            }
            s.Near = (pos[wrist] - handToWorld.Translation).Length;
            s.Pass = s.Median > 0.01f && s.Median < 100f && s.Spread < 0.1f && s.Outlier < 0.3f && s.Near < 0.35f;
            var worst = "";
            if (s.Outlier >= 0.1f && s.Spread < 0.1f && s.Outlier < 0.3f) worst = $"; one bone allowed off: bone {s.OutlierBone} {s.Outlier * 100f:0}%";
            else if (s.Spread >= 0.1f || s.Outlier >= 0.3f)
            {
                byBone.Sort((x, y) => Math.Abs(y.ratio / s.Median - 1f).CompareTo(Math.Abs(x.ratio / s.Median - 1f)));
                var parts = new List<string>();
                for (var k = 0; k < byBone.Count && k < 3; k++) parts.Add($"bone {byBone[k].bone} {byBone[k].ratio:0.00}");
                worst = $"; farthest from the rest length: {string.Join(", ", parts)}";
            }
            s.Text = $"{kind}: bone lengths {s.Median:0.00} of rest (spread {s.Spread * 100f:0}%{worst}), wrist {s.Near:0.00} m from the hand object{(s.Pass ? " PASS" : "")}";
            return s;
        }

        /// <summary>
        /// The readings that pass this frame. Of several, only those that keep bone lengths in
        /// metres (0.8 to 1.25 of rest) are kept.
        /// </summary>
        public static List<SpaceKind> Passing(M4[] raw, M4[] bindInverse, int[] parent, int root, int wrist, V3[] rest, M4 handToWorld, float handScale, out string text)
        {
            var passing = new List<SpaceKind>();
            var medians = new Dictionary<SpaceKind, float>();
            var sb = new StringBuilder();
            foreach (var k in Readings)
            {
                var s = ScoreReading(k, raw, bindInverse, parent, root, wrist, rest, handToWorld, handScale);
                sb.Append(s.Text).Append("; ");
                if (s.Pass) { passing.Add(k); medians[k] = s.Median; }
            }
            if (passing.Count > 1) passing.RemoveAll(k => medians[k] < 0.8f || medians[k] > 1.25f);
            text = sb.ToString();
            return passing;
        }

        /// <summary>
        /// Positive for a right hand, negative for a left one, near 0 when the pose says nothing.
        /// With f from the wrist to the middle base and a from the little (or ring) base to the
        /// index base, f x a points out of the palm of a right hand. The palm side is where the
        /// four fingers curl to and where the thumb's tip sits. Measured in wrist-to-middle
        /// lengths, so it does not depend on the hand's size.
        /// </summary>
        public static float Chirality(V3[] pos, Layout l, out string evidence)
        {
            evidence = "no knuckle frame";
            if (!l.HasFrame) return 0f;
            var w = pos[l.Wrist];
            var index = l.Chains[1][0];
            var middle = l.Chains[2][0];
            var outer = l.Outer;
            var f = pos[middle] - w;
            var a = pos[index] - pos[outer];
            var n = V3.Cross(f, a);
            if (n.Length < 1e-9f || f.Length < 1e-6f) { evidence = "knuckles in a line"; return 0f; }
            n = n.Normalized;
            var size = f.Length;
            var curl = 0f;
            for (var k = 1; k < 5; k++)
            {
                var c = l.Chains[k];
                if (c == null || c.Length < 2) continue;
                curl += V3.Dot(pos[c[c.Length - 1]] - pos[c[0]], n) / size;
            }
            var thumb = 0f;
            if (l.Chains[0] != null)
            {
                var c = l.Chains[0];
                thumb = V3.Dot(pos[c[c.Length - 1]] - pos[index], n) / size;
            }
            evidence = $"finger curl {curl:+0.00;-0.00}, thumb tip {thumb:+0.00;-0.00} along f x a";
            return curl + thumb;
        }

        /// <summary>
        /// Whether the game already mirrors one hand's skeleton in its data. The finger bases
        /// (each chain's first bone) and the wrist are rigid in hand space, so the two hands'
        /// copies are either the same (-1: not mirrored in the data), the same up to the sign of
        /// one axis (that axis), or neither (-2: inconclusive).
        /// </summary>
        public static int DataMirrorAxis(V3[] left, V3[] right, int[] bones, out string evidence)
        {
            float same = 0f, scale = 0f;
            var mirrored = new float[3];
            foreach (var b in bones)
            {
                same = Math.Max(same, (left[b] - right[b]).Length);
                scale = Math.Max(scale, right[b].Length);
                for (var k = 0; k < 3; k++)
                {
                    var m = right[b];
                    m[k] = -m[k];
                    mirrored[k] = Math.Max(mirrored[k], (left[b] - m).Length);
                }
            }
            var tol = Math.Max(0.002f, 0.05f * scale);
            evidence = $"largest difference between the hands' finger bases in hand space: as they are {same * 1000f:0.0} mm, " +
                       $"with one hand mirrored along x {mirrored[0] * 1000f:0.0} mm, y {mirrored[1] * 1000f:0.0} mm, z {mirrored[2] * 1000f:0.0} mm";
            if (same < tol) return -1;
            for (var k = 0; k < 3; k++) if (mirrored[k] < tol) return k;
            return -2;
        }

        /// <summary>
        /// The axis along which the game draws the left glove mirrored, when its data is the same
        /// skeleton as the right's. Each hand object sits on its controller with an offset; the
        /// game builds the two offsets as mirror images. So in controller space the two offsets'
        /// positions differ in the sign of one axis m, and the rotations satisfy
        /// R_left = M_m * R_right * S_k for the hand-space mirror S_k this looks for:
        /// S_k = R_right^-1 * M_m * R_left. Returns k, or -1 when the data does not fit that
        /// (the evidence says why). The matrices are local-to-world of controller and hand object.
        /// </summary>
        public static int ControllerMirrorAxis(M4 leftController, M4 leftHand, M4 rightController, M4 rightHand, out string evidence)
        {
            var aL = leftController.Inverse() * leftHand;
            var aR = rightController.Inverse() * rightHand;
            var tL = aL.Translation;
            var tR = aR.Translation;
            var m = -1;
            var scale = Math.Max(tL.Length, tR.Length);
            var tol = Math.Max(0.01f, 0.15f * scale);
            for (var k = 0; k < 3; k++)
            {
                if (Math.Abs(tL[k] + tR[k]) > tol || Math.Abs(tL[k]) < tol) continue;
                var ok = true;
                for (var j = 0; j < 3; j++) if (j != k && Math.Abs(tL[j] - tR[j]) > tol) ok = false;
                if (ok) { m = k; break; }
            }
            var rL = aL.RotationOnly();
            var rR = aR.RotationOnly();
            if (m < 0)
            {
                evidence = $"hand offsets on their controllers left {tL}, right {tR}: no single axis differs in sign";
                return -1;
            }
            var q = rR.Transposed3() * M4.Mirror(m) * rL;
            var k2 = -1;
            var worstOff = 0f;
            var negatives = 0;
            for (var i = 0; i < 3; i++)
            {
                for (var j = 0; j < 3; j++) if (i != j) worstOff = Math.Max(worstOff, Math.Abs(q[i, j]));
                if (q[i, i] < -0.8f) { negatives++; k2 = i; }
            }
            evidence = $"hand offsets on their controllers left {tL}, right {tR} differ in the sign of controller {"xyz"[m]}; " +
                       $"R_right^-1 M R_left diagonal ({q[0, 0]:0.00}, {q[1, 1]:0.00}, {q[2, 2]:0.00}), largest off-diagonal {worstOff:0.00}";
            return negatives == 1 && worstOff < 0.25f ? k2 : -1;
        }
    }
}
