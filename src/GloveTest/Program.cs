using System;
using System.Collections.Generic;
using AtfGloveMath;

namespace AtfGloveTest
{
    /// <summary>
    /// Builds a synthetic right glove on the hierarchy the game logged on 2026-11-22
    /// (fingerHierarchy [-1, 0, 0, 2, 3, 0, 5, 6, 0, 8, 9, 0, 11, 12, 0, 14, 15]), with the
    /// fingers put on the chains in a shuffled order, and checks the layout, the naming, the
    /// handedness, the four readings of the matrices and the two mirror-axis tests.
    /// </summary>
    public static class Program
    {
        private static int _failed, _passed;

        private static void Check(bool ok, string what)
        {
            if (ok) _passed++; else _failed++;
            Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {what}");
        }

        private static readonly int[] Parents = { -1, 0, 0, 2, 3, 0, 5, 6, 0, 8, 9, 0, 11, 12, 0, 14, 15 };
        // Which finger sits on the chain starting at bone 2, 5, 8, 11, 14.
        private static readonly int[] FingerOnChain = { 4, 0, 2, 1, 3 };   // little, thumb, middle, index, ring

        /// <summary>A right hand, palm down (-y), fingers along +z, thumb on the -x side. Metres, hand space.</summary>
        private static V3[] RightRest()
        {
            var bases = new[]
            {
                new V3(-0.030f, -0.015f, 0.030f),   // thumb
                new V3(-0.025f, 0f, 0.090f),        // index
                new V3(-0.005f, 0f, 0.095f),        // middle
                new V3(0.014f, 0f, 0.090f),         // ring
                new V3(0.030f, 0f, 0.080f),         // little
            };
            var dirs = new[]
            {
                new V3(-0.5f, -0.3f, 0.8f).Normalized,
                new V3(0f, -0.15f, 1f).Normalized,
                new V3(0f, -0.15f, 1f).Normalized,
                new V3(0f, -0.15f, 1f).Normalized,
                new V3(0f, -0.15f, 1f).Normalized,
            };
            var p = new V3[17];
            p[0] = new V3(0, 0, 0);
            p[1] = new V3(0, 0, 0.01f);
            for (var c = 0; c < 5; c++)
            {
                var start = 2 + c * 3;
                var f = FingerOnChain[c];
                var curl = new V3(0, -0.006f, 0);
                p[start] = bases[f];
                p[start + 1] = bases[f] + dirs[f] * 0.040f + curl;
                p[start + 2] = p[start + 1] + dirs[f] * 0.025f + curl * 2f;
            }
            return p;
        }

        private static V3 Mirror(V3 v, int axis) { var m = v; m[axis] = -m[axis]; return m; }

        /// <summary>The spring bone step: length kept, gravity droops, the cone holds, a big dt and a jump do not explode.</summary>
        private static void Springs()
        {
            var t = SpringMath.Tuning.Default;
            var origin = new V3(0, 1, 0);
            var rest = new V3(0, 0, 1);   // the bone points forward when posed
            var cur = origin + rest * 0.2f;
            var prev = cur;
            // No limit, gravity only: it droops below the horizontal.
            for (var i = 0; i < 300; i++) { var next = SpringMath.Step(origin, rest, 0.2f, cur, prev, 1f / 90f, 0.1f, 0.2f, 1f, 0f, 1f, -1f, t); prev = cur; cur = next; }
            Check(Math.Abs((cur - origin).Length - 0.2f) < 1e-4f, $"bone length kept ({(cur - origin).Length:0.0000} m of 0.2)");
            Check(cur.Y < origin.Y - 0.01f, $"gravity droops the tip ({cur.Y - origin.Y:0.000} m below the origin)");
            // A 30 degree cone holds under full gravity.
            cur = prev = origin + rest * 0.2f;
            var worst = 0f;
            for (var i = 0; i < 300; i++) { var next = SpringMath.Step(origin, rest, 0.2f, cur, prev, 1f / 90f, 0f, 0f, 1f, 0f, 1f, 30f, t); prev = cur; cur = next; worst = Math.Max(worst, V3.Angle(rest, cur - origin)); }
            Check(worst <= 30.01f, $"a 30 degree cone holds (largest angle {worst:0.00})");
            // Stiffness alone brings it back to the posed direction.
            cur = prev = origin + new V3(0, -1, 0) * 0.2f;
            for (var i = 0; i < 600; i++) { var next = SpringMath.Step(origin, rest, 0.2f, cur, prev, 1f / 90f, 1f, 0f, 0f, 0f, 1f, -1f, t); prev = cur; cur = next; }
            Check(V3.Angle(rest, cur - origin) < 5f, $"stiffness returns the bone to its posed direction ({V3.Angle(rest, cur - origin):0.0} degrees off)");
            // A huge time step and a 5 m jump of the origin: still finite and one bone length away.
            cur = prev = origin + rest * 0.2f;
            var finite = true;
            for (var i = 0; i < 200; i++)
            {
                var o = i == 100 ? origin + new V3(5, 0, 0) : origin;
                var next = SpringMath.Step(o, rest, 0.2f, cur, prev, i % 7 == 0 ? 2f : 1f / 90f, 0.3f, 0.5f, 1f, 0f, 1f, 75f, t);
                prev = cur; cur = next;
                finite &= !float.IsNaN(cur.X + cur.Y + cur.Z) && Math.Abs((cur - o).Length - 0.2f) < 1e-3f;
            }
            Check(finite, "big time steps and a 5 m jump stay finite with the bone length kept");
        }

        public static int Main()
        {
            var rest = RightRest();

            // 1. Layout and naming.
            var l = GloveMath.FindLayout(Parents, rest, 1);
            foreach (var line in l.Lines) Console.WriteLine("      " + line);
            Check(l.Ok, "layout found from the game's hierarchy (chains under the root, wrist bone 1 a leaf)");
            Check(l.Root == 0 && l.Wrist == 1, "root 0, wrist 1");
            var expect = new Dictionary<int, int> { [0] = 5, [1] = 11, [2] = 8, [3] = 14, [4] = 2 };
            foreach (var kv in expect)
                Check(l.Chains[kv.Key] != null && l.Chains[kv.Key][0] == kv.Value && l.Chains[kv.Key].Length == 3,
                      $"{GloveMath.FingerNames[kv.Key]} is the chain starting at bone {kv.Value}");

            // 2. Handedness, and the same for the mirrored (left) skeleton.
            var right = GloveMath.Chirality(rest, l, out var ev);
            Check(right > 0.15f, $"right hand reads as right ({right:0.00}; {ev})");
            for (var axis = 0; axis < 3; axis++)
            {
                var mirrored = Array.ConvertAll(rest, v => Mirror(v, axis));
                var lm = GloveMath.FindLayout(Parents, mirrored, 1);
                var left = GloveMath.Chirality(mirrored, lm, out var ev2);
                var sameNames = true;
                foreach (var kv in expect) sameNames &= lm.Chains[kv.Key] != null && lm.Chains[kv.Key][0] == kv.Value;
                Check(sameNames, $"mirrored along {"xyz"[axis]}: the same fingers are named");
                Check(left < -0.15f, $"mirrored along {"xyz"[axis]}: reads as a left hand ({left:0.00}; {ev2})");
            }

            // 3. The four readings. Bind pose: each bone rotated somehow, at its rest position.
            var bindInverse = new M4[17];
            for (var i = 0; i < 17; i++) bindInverse[i] = M4.TR(rest[i], M4.Rotation(new V3(0.3f, 1f, 0.2f), 17f * i));
            var bind = Array.ConvertAll(bindInverse, m => m.Inverse());
            // A pose: every finger joint bent by 35 degrees about the hand's x axis, composed down the hierarchy.
            var local = new M4[17];
            for (var i = 0; i < 17; i++) local[i] = Parents[i] < 0 ? bindInverse[i] : bindInverse[Parents[i]].Inverse() * bindInverse[i];
            var posed = new M4[17];
            for (var i = 0; i < 17; i++)
            {
                var p = Parents[i];
                var bend = p > 0 ? M4.Rotation(new V3(1, 0, 0), 35f) : M4.Identity;
                var bendLocal = bindInverse[i].RotationOnly().Transposed3() * bend * bindInverse[i].RotationOnly();
                posed[i] = (p < 0 ? M4.Identity : posed[p]) * local[i] * (p > 0 ? bendLocal : M4.Identity);
            }
            var hand = M4.TR(new V3(10f, 1.2f, -5f), M4.Rotation(new V3(0.2f, 1f, -0.4f), 40f)) * M4.Scale(0.97f);
            foreach (var truth in GloveMath.Readings)
            {
                var raw = new M4[17];
                for (var i = 0; i < 17; i++)
                {
                    var m = posed[i];
                    if (GloveMath.IsSkin(truth)) m = m * bind[i];
                    if (GloveMath.IsWorld(truth)) m = hand * m;
                    raw[i] = m;
                }
                var passing = GloveMath.Passing(raw, bindInverse, Parents, 0, 1, rest, hand, 0.97f, out var text);
                Check(passing.Count == 1 && passing[0] == truth, $"matrices built as {truth} are read as {(passing.Count == 1 ? passing[0].ToString() : $"{passing.Count} readings")}");
                if (passing.Count != 1 || passing[0] != truth) Console.WriteLine("      " + text);
            }

            // 3b. 0.9.3: the friend's hub (Valve Index, open idle hand). One bone 1.12 of its rest
            // length, all others exact; and the open hand at the bind pose itself.
            M4[] Raw(M4[] pose, GloveMath.SpaceKind truth)
            {
                var raw = new M4[17];
                for (var i = 0; i < 17; i++)
                {
                    var m = pose[i];
                    if (GloveMath.IsSkin(truth)) m = m * bind[i];
                    if (GloveMath.IsWorld(truth)) m = hand * m;
                    raw[i] = m;
                }
                return raw;
            }
            M4[] Stretch(M4[] pose, int bone, float by)
            {
                var o = (M4[])pose.Clone();
                var t = pose[Parents[bone]].Translation + (pose[bone].Translation - pose[Parents[bone]].Translation) * by;
                var m = o[bone]; m.m03 = t.X; m.m13 = t.Y; m.m23 = t.Z; o[bone] = m;
                return o;
            }
            var stretched = Stretch(posed, 16, 1.12f);
            var sp = GloveMath.Passing(Raw(stretched, GloveMath.SpaceKind.BoneToHand), bindInverse, Parents, 0, 1, rest, hand, 0.97f, out var stext);
            Check(sp.Count == 1 && sp[0] == GloveMath.SpaceKind.BoneToHand, $"one bone at 1.12 of its rest length (the Index hub): still read as BoneToHand ({(sp.Count == 1 ? sp[0].ToString() : $"{sp.Count} readings")})");
            if (sp.Count != 1) Console.WriteLine("      " + stext);
            var two = Stretch(Stretch(posed, 16, 1.15f), 13, 0.84f);
            var tp = GloveMath.Passing(Raw(two, GloveMath.SpaceKind.BoneToHand), bindInverse, Parents, 0, 1, rest, hand, 0.97f, out _);
            Check(tp.Count == 0, $"two bones 15 % off: no reading passes ({tp.Count})");
            var open = (M4[])bindInverse.Clone();
            foreach (var truth in GloveMath.Readings)
            {
                var op = GloveMath.Passing(Raw(open, truth), bindInverse, Parents, 0, 1, rest, hand, 0.97f, out var otext);
                Check(op.Count == 1 && op[0] == truth, $"an open hand at the bind pose built as {truth} is read as {(op.Count == 1 ? op[0].ToString() : $"{op.Count} readings")}");
                if (op.Count != 1 || op[0] != truth) Console.WriteLine("      " + otext);
            }

            // 4. Mirroring in the data: the left hand's finger bases mirrored along y.
            var bases = new[] { 1, 2, 5, 8, 11, 14 };
            var leftData = Array.ConvertAll(rest, v => Mirror(v, 1));
            Check(GloveMath.DataMirrorAxis(leftData, rest, bases, out var e1) == 1, $"data mirrored along y is found ({e1})");
            Check(GloveMath.DataMirrorAxis(rest, rest, bases, out var e2) == -1, $"the same data in both hands is found ({e2})");

            // 5. Mirroring at render: offsets mirrored in controller x, mesh mirrored along hand z.
            var aRight = M4.TR(new V3(0.02f, -0.03f, -0.10f), M4.Rotation(new V3(1f, 0.2f, 0.1f), 50f));
            for (var k = 0; k < 3; k++)
            {
                var aLeft = M4.Mirror(0) * aRight * M4.Mirror(k);
                var cR = M4.TR(new V3(0.3f, 1.1f, 0.4f), M4.Rotation(new V3(0.1f, 1f, 0.3f), 70f));
                var cL = M4.TR(new V3(-0.3f, 1.0f, 0.4f), M4.Rotation(new V3(-0.4f, 1f, 0.1f), -20f));
                var axis = GloveMath.ControllerMirrorAxis(cL, cL * aLeft, cR, cR * aRight, out var e3);
                Check(axis == k, $"render mirror along hand {"xyz"[k]} is found from the controller offsets (got {axis}; {e3})");
            }
            var same = GloveMath.ControllerMirrorAxis(M4.Identity, aRight, M4.Identity, aRight, out var e4);
            Check(same == -1, $"identical offsets give no axis ({e4})");

            Springs();
            Console.WriteLine($"{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }
    }
}
