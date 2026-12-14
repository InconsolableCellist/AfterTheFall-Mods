using System;
using System.Runtime.CompilerServices;
using CustomAvatars;

namespace AtfMathTest
{
    /// <summary>
    /// Checks UnityMath.cs against Unity's conventions with values worked out by hand or from
    /// Unity's documented behaviour (left-handed axes: +X right, +Y up, +Z forward; a positive
    /// angle about +Y turns +Z toward +X).
    /// </summary>
    public static class Program
    {
        private static int _failed, _passed;

        private static void Check(bool ok, string what)
        {
            if (ok) _passed++; else _failed++;
            Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {what}");
        }

        private static bool Near(Vector3 a, Vector3 b, float tol = 1e-5f) => (a - b).magnitude <= tol;
        private static bool Near(float a, float b, float tol = 1e-4f) => MathF.Abs(a - b) <= tol;
        private static float RotDiff(Quaternion a, Quaternion b) => 2f * MathF.Acos(MathF.Min(1f, MathF.Abs(Quaternion.Dot(a.normalized, b.normalized)))) * Mathf.Rad2Deg;
        private static bool Same(Quaternion a, Quaternion b, float deg = 1e-3f) => RotDiff(a, b) <= deg;
        private static string S(Vector3 v) => $"({v.x:0.0000}, {v.y:0.0000}, {v.z:0.0000})";

        public static int Main()
        {
            Console.WriteLine("== layout (must match UnityEngine's for the icalls and the conversions)");
            Check(Unsafe.SizeOf<Vector3>() == 12 && Unsafe.SizeOf<Quaternion>() == 16 && Unsafe.SizeOf<Matrix4x4>() == 64 && Unsafe.SizeOf<Vector4>() == 16 && Unsafe.SizeOf<Vector2>() == 8, "sizes 12, 16, 64, 16, 8 bytes");
            unsafe
            {
                var m = new Matrix4x4();
                var p = (float*)&m;
                p[1] = 7f; p[4] = 9f; p[12] = 3f;
                Check(m.m10 == 7f && m.m01 == 9f && m.m03 == 3f, "Matrix4x4 is stored column by column (m00, m10, m20, m30, m01, ...)");
                var q = new Quaternion(1f, 2f, 3f, 4f);
                var qp = (float*)&q;
                Check(qp[0] == 1f && qp[3] == 4f, "Quaternion is stored x, y, z, w");
            }
            var uv = (UnityEngine.Vector3)new Vector3(1f, 2f, 3f);
            Check(uv.x == 1f && uv.y == 2f && uv.z == 3f && ((Vector3)uv) == new Vector3(1f, 2f, 3f), "Vector3 converts to and from Unity's unchanged");

            Console.WriteLine("\n== rotating vectors");
            Check(Near(Quaternion.Euler(0f, 90f, 0f) * Vector3.forward, Vector3.right), "a 90 degree yaw turns forward to right");
            Check(Near(Quaternion.Euler(90f, 0f, 0f) * Vector3.forward, Vector3.down), "a 90 degree pitch turns forward down");
            Check(Near(Quaternion.Euler(0f, 0f, 90f) * Vector3.right, Vector3.up), "a 90 degree roll turns right up");
            Check(Near(Quaternion.AngleAxis(90f, Vector3.up) * Vector3.forward, Vector3.right), "AngleAxis(90, up) turns forward to right");
            Check(Near(Quaternion.AngleAxis(180f, Vector3.forward) * Vector3.up, Vector3.down), "AngleAxis(180, forward) flips up");

            Console.WriteLine("\n== multiplication order (q1 * q2 applies q2 first)");
            var yaw = Quaternion.Euler(0f, 90f, 0f); var pitch = Quaternion.Euler(90f, 0f, 0f);
            Check(Near(yaw * pitch * Vector3.forward, Vector3.down), $"yaw * pitch: pitch first, forward goes down, yaw keeps it down: {S(yaw * pitch * Vector3.forward)}");
            Check(Near(pitch * yaw * Vector3.forward, Vector3.right), $"pitch * yaw: yaw first, forward goes right, pitch about X keeps it: {S(pitch * yaw * Vector3.forward)}");
            Check(Near((yaw * pitch) * Vector3.forward, yaw * (pitch * Vector3.forward)), "(a * b) * v == a * (b * v)");
            Check(Same(Quaternion.Inverse(yaw * pitch) * (yaw * pitch), Quaternion.identity), "Inverse(q) * q is identity");
            Check(Same(Quaternion.Inverse(yaw * pitch), Quaternion.Inverse(pitch) * Quaternion.Inverse(yaw)), "Inverse(a * b) == Inverse(b) * Inverse(a)");

            Console.WriteLine("\n== Euler angles (Unity: degrees, Z first, then X, then Y)");
            var e = Quaternion.Euler(30f, 45f, 60f);
            var built = Quaternion.AngleAxis(45f, Vector3.up) * Quaternion.AngleAxis(30f, Vector3.right) * Quaternion.AngleAxis(60f, Vector3.forward);
            Check(Same(e, built), "Euler(30, 45, 60) == AngleAxis(45, up) * AngleAxis(30, right) * AngleAxis(60, forward)");
            var worst = 0f;
            var cases = new[] { new Vector3(10f, 20f, 30f), new Vector3(-10f, 200f, 5f), new Vector3(80f, -45f, 170f), new Vector3(0f, 0f, 0f), new Vector3(359f, 1f, 181f), new Vector3(89.9f, 30f, 0f), new Vector3(-89.9f, 10f, 20f) };
            foreach (var c in cases)
            {
                var q = Quaternion.Euler(c);
                worst = MathF.Max(worst, RotDiff(q, Quaternion.Euler(q.eulerAngles)));
            }
            Check(worst < 0.01f, $"eulerAngles gives back the same rotation for {cases.Length} cases, worst {worst:0.0000} degrees");
            var ea = Quaternion.Euler(10f, 20f, 30f).eulerAngles;
            Check(Near(ea, new Vector3(10f, 20f, 30f), 1e-3f), $"Euler(10, 20, 30).eulerAngles == (10, 20, 30): {S(ea)}");
            var neg = Quaternion.Euler(-10f, -20f, -30f).eulerAngles;
            Check(Near(neg, new Vector3(350f, 340f, 330f), 1e-3f), $"negative angles come back in 0..360 as Unity's do: {S(neg)}");
            var gimbal = Quaternion.Euler(90f, 30f, 0f).eulerAngles;
            Check(Near(gimbal.x, 90f, 0.05f) && Same(Quaternion.Euler(gimbal), Quaternion.Euler(90f, 30f, 0f), 0.05f), $"gimbal lock at 90 degrees pitch: {S(gimbal)}");

            Console.WriteLine("\n== look and from-to rotations");
            Check(Same(Quaternion.LookRotation(Vector3.forward, Vector3.up), Quaternion.identity), "LookRotation(forward, up) is identity");
            Check(Same(Quaternion.LookRotation(Vector3.right), Quaternion.Euler(0f, 90f, 0f)), "LookRotation(right) == Euler(0, 90, 0)");
            var look = Quaternion.LookRotation(new Vector3(1f, 1f, 1f), Vector3.up);
            Check(Near(look * Vector3.forward, new Vector3(1f, 1f, 1f).normalized) && Vector3.Dot(look * Vector3.up, Vector3.up) > 0f && Near(Vector3.Dot(look * Vector3.right, Vector3.up), 0f), "LookRotation keeps forward on the view and right level");
            var lu = Quaternion.LookRotation(Vector3.up, Vector3.back);
            Check(Near(lu * Vector3.forward, Vector3.up) && Near(lu * Vector3.up, Vector3.back), "LookRotation(up, back): forward to up, up to back");
            var ft = Quaternion.FromToRotation(Vector3.forward, Vector3.right);
            Check(Same(ft, Quaternion.Euler(0f, 90f, 0f)), "FromToRotation(forward, right) is the 90 degree yaw");
            var a = new Vector3(0.3f, -0.5f, 0.8f); var b = new Vector3(-0.7f, 0.2f, 0.1f);
            Check(Near(Quaternion.FromToRotation(a, b) * a.normalized, b.normalized), "FromToRotation(a, b) * a points along b");
            Check(Near(Quaternion.FromToRotation(Vector3.up, Vector3.down) * Vector3.up, Vector3.down), "FromToRotation of opposite vectors turns 180 degrees");

            Console.WriteLine("\n== interpolation");
            Check(Same(Quaternion.Slerp(Quaternion.identity, Quaternion.Euler(0f, 90f, 0f), 0.5f), Quaternion.Euler(0f, 45f, 0f)), "Slerp halfway is the half angle");
            var far = Quaternion.Euler(0f, 350f, 0f);
            Check(Same(Quaternion.Slerp(Quaternion.Euler(0f, 10f, 0f), far, 0.5f), Quaternion.identity), "Slerp takes the short way round (10 to 350 meets at 0)");
            Check(Same(Quaternion.Slerp(yaw, pitch, 2f), pitch) && Same(Quaternion.Slerp(yaw, pitch, -1f), yaw), "Slerp clamps t to 0..1");
            Check(Same(Quaternion.Lerp(Quaternion.identity, Quaternion.Euler(0f, 60f, 0f), 0.5f), Quaternion.Euler(0f, 30f, 0f), 0.01f), "Lerp halfway (normalised) is close to the half angle");
            Check(Near(Quaternion.Angle(Quaternion.identity, Quaternion.Euler(0f, 0f, 70f)), 70f), "Angle between identity and a 70 degree roll");
            Check(Same(Quaternion.RotateTowards(Quaternion.identity, Quaternion.Euler(0f, 90f, 0f), 30f), Quaternion.Euler(0f, 30f, 0f)), "RotateTowards moves at most the given degrees");
            Quaternion.AngleAxis(73f, new Vector3(1f, 2f, -0.5f)).ToAngleAxis(out var ang, out var axis);
            Check(Near(ang, 73f) && Near(axis, new Vector3(1f, 2f, -0.5f).normalized), $"ToAngleAxis gives back 73 degrees about the axis ({ang:0.000})");

            Console.WriteLine("\n== vectors");
            Check(Near(Vector3.Cross(Vector3.right, Vector3.up), Vector3.forward), "Cross(right, up) == forward");
            Check(Near(Vector3.Angle(Vector3.forward, Vector3.right), 90f) && Near(Vector3.SignedAngle(Vector3.forward, Vector3.right, Vector3.up), 90f) && Near(Vector3.SignedAngle(Vector3.forward, Vector3.left, Vector3.up), -90f), "Angle and SignedAngle (positive turning forward toward right about up)");
            Check(new Vector3(1e-6f, 0f, 0f).normalized == Vector3.zero && Near(new Vector3(3f, 0f, 4f).normalized, new Vector3(0.6f, 0f, 0.8f)), "normalized: zero below 1e-5, as Unity's");
            Check(Near(Vector3.Lerp(Vector3.zero, Vector3.one, 2f), Vector3.one) && Near(Vector3.LerpUnclamped(Vector3.zero, Vector3.one, 2f), new Vector3(2f, 2f, 2f)), "Lerp clamps, LerpUnclamped does not");
            Check(Near(Vector3.MoveTowards(Vector3.zero, new Vector3(10f, 0f, 0f), 3f), new Vector3(3f, 0f, 0f)) && Near(Vector3.ProjectOnPlane(new Vector3(1f, 2f, 3f), Vector3.up), new Vector3(1f, 0f, 3f)), "MoveTowards, ProjectOnPlane");
            Check(new Vector3(1f, 2f, 3f) == new Vector3(1f, 2f, 3.000001f) && new Vector3(1f, 2f, 3f) != new Vector3(1f, 2f, 3.01f), "== is approximate, as Unity's");

            Console.WriteLine("\n== matrices");
            var pos = new Vector3(1f, 2f, 3f); var rot = Quaternion.Euler(20f, 30f, 40f); var scl = new Vector3(2f, 0.5f, 1.5f);
            var trs = Matrix4x4.TRS(pos, rot, scl);
            var v = new Vector3(0.3f, -0.7f, 1.1f);
            Check(Near(trs.MultiplyPoint3x4(v), pos + rot * Vector3.Scale(scl, v)), "TRS(p, q, s).MultiplyPoint3x4(v) == p + q * (s v)");
            Check(trs.m03 == 1f && trs.m13 == 2f && trs.m23 == 3f && Near((Vector3)trs.GetColumn(3), pos), "the translation is column 3");
            Check(Near(trs.MultiplyVector(v), rot * Vector3.Scale(scl, v)), "MultiplyVector leaves out the translation");
            Check(Near(trs.inverse.MultiplyPoint3x4(trs.MultiplyPoint3x4(v)), v, 1e-4f), "inverse undoes the matrix");
            var id = trs * trs.inverse;
            var idErr = 0f;
            for (var i = 0; i < 16; i++) idErr = MathF.Max(idErr, MathF.Abs(id[i] - Matrix4x4.identity[i]));
            Check(idErr < 1e-5f, $"m * m.inverse is identity (worst entry {idErr:0.0e0})");
            var t2 = Matrix4x4.TRS(new Vector3(-2f, 0.5f, 4f), Quaternion.Euler(-60f, 10f, 5f), Vector3.one);
            Check(Near((trs * t2).MultiplyPoint3x4(v), trs.MultiplyPoint3x4(t2.MultiplyPoint3x4(v)), 1e-4f), "(a * b) applies b first, as Unity's");
            Check(Same(Matrix4x4.TRS(pos, rot, scl).rotation, rot), "rotation of a scaled TRS matrix is its quaternion");
            Check(Near(trs.lossyScale, scl, 1e-5f), "lossyScale of a TRS matrix is its scale");
            Check(Matrix4x4.Inverse(new Matrix4x4()) == Matrix4x4.zero, "a singular matrix inverts to zero, as Unity's");

            Console.WriteLine("\n== Mathf");
            Check(Mathf.MoveTowards(0f, 10f, 3f) == 3f && Mathf.MoveTowards(9f, 10f, 3f) == 10f, "MoveTowards");
            Check(Near(Mathf.DeltaAngle(350f, 10f), 20f) && Near(Mathf.DeltaAngle(10f, 350f), -20f) && Near(Mathf.Repeat(370f, 360f), 10f), "DeltaAngle and Repeat");
            Check(Mathf.Sign(0f) == 1f && Mathf.Sign(-0.1f) == -1f && Mathf.Clamp01(1.5f) == 1f && Mathf.Approximately(1f, 1f + 1e-7f), "Sign (0 is positive), Clamp01, Approximately");
            var vel = 0f; var x = 0f;
            for (var i = 0; i < 200; i++) x = Mathf.SmoothDamp(x, 1f, ref vel, 0.2f, float.PositiveInfinity, 1f / 90f);
            Check(Near(x, 1f, 1e-3f), $"SmoothDamp settles on its target ({x:0.0000})");

            Matrices();
            Heights();
            Hips();
            Console.WriteLine($"\n{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }

        // ---- 0.9.3: scaled, sheared and negatively scaled matrices (defect on one avatar) ----

        /// <summary>The reference inverse: Gauss-Jordan in double with partial pivoting.</summary>
        private static double[,] RefInverse(Matrix4x4 m)
        {
            var a = new double[4, 8];
            for (var r = 0; r < 4; r++) { for (var c = 0; c < 4; c++) a[r, c] = m[r, c]; a[r, 4 + r] = 1; }
            for (var c = 0; c < 4; c++)
            {
                var p = c; for (var r = c + 1; r < 4; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
                for (var k = 0; k < 8; k++) { var t = a[c, k]; a[c, k] = a[p, k]; a[p, k] = t; }
                var d = a[c, c]; for (var k = 0; k < 8; k++) a[c, k] /= d;
                for (var r = 0; r < 4; r++) { if (r == c) continue; var f = a[r, c]; for (var k = 0; k < 8; k++) a[r, k] -= f * a[c, k]; }
            }
            var o = new double[4, 4]; for (var r = 0; r < 4; r++) for (var c = 0; c < 4; c++) o[r, c] = a[r, 4 + c]; return o;
        }

        private static double InvError(Matrix4x4 m, Vector3 p)
        {
            // How far, in world metres, our inverse maps a world point from the double reference,
            // taken back to world units through the matrix itself.
            var r = RefInverse(m);
            double lx = r[0, 0] * p.x + r[0, 1] * p.y + r[0, 2] * p.z + r[0, 3];
            double ly = r[1, 0] * p.x + r[1, 1] * p.y + r[1, 2] * p.z + r[1, 3];
            double lz = r[2, 0] * p.x + r[2, 1] * p.y + r[2, 2] * p.z + r[2, 3];
            var ours = m.inverse.MultiplyPoint3x4(p);
            var d = new Vector3((float)(ours.x - lx), (float)(ours.y - ly), (float)(ours.z - lz));
            return m.MultiplyVector(d).magnitude;
        }

        private static Quaternion ColumnsNormalised(Matrix4x4 m) =>
            Quaternion.FromBasis(new Vector3(m.m00, m.m10, m.m20).normalized, new Vector3(m.m01, m.m11, m.m21).normalized, new Vector3(m.m02, m.m12, m.m22).normalized);

        private static void Matrices()
        {
            Console.WriteLine("\n== matrices with scale (0.9.3: one avatar showed 3 deg in `matrix rotation`, 6 mm in `matrix inverse`)");
            var q = Quaternion.Euler(20f, 130f, -35f);
            var p = new Vector3(41.3f, 1.2f, -87.6f);

            var uni = Matrix4x4.TRS(p, q, new Vector3(0.01f, 0.01f, 0.01f));
            Check(Same(uni.rotation, q, 0.01f), $"uniform scale 0.01: rotation is the TRS rotation ({RotDiff(uni.rotation, q):0.0000} deg)");
            Check(Near(uni.lossyScale, new Vector3(0.01f, 0.01f, 0.01f), 1e-6f), $"uniform scale 0.01: lossyScale {S(uni.lossyScale)}");
            var e1 = InvError(uni, p + new Vector3(0.3f, 1.1f, -0.2f));
            Check(e1 < 1e-5, $"uniform scale 0.01 far from the origin: inverse within 0.01 mm of the double reference ({e1 * 1000:0.0000} mm)");

            var non = Matrix4x4.TRS(p, q, new Vector3(1.5f, 0.4f, 2.2f));
            Check(Same(non.rotation, q, 0.01f), $"non-uniform scale: rotation is the TRS rotation ({RotDiff(non.rotation, q):0.0000} deg)");
            Check(Near(non.lossyScale, new Vector3(1.5f, 0.4f, 2.2f), 1e-5f), $"non-uniform scale: lossyScale {S(non.lossyScale)}");

            // A parent scaled (1, 3, 1) and a child turned 40 degrees under it: the child's world
            // basis is sheared (columns not square to each other).
            var parent = Matrix4x4.TRS(p, q, new Vector3(1f, 3f, 1f));
            var child = Matrix4x4.TRS(new Vector3(0f, 0.2f, 0f), Quaternion.Euler(0f, 0f, 40f), Vector3.one);
            var sheared = parent * child;
            var c0 = new Vector3(sheared.m00, sheared.m10, sheared.m20);
            var c1 = new Vector3(sheared.m01, sheared.m11, sheared.m21);
            var sr = sheared.rotation;
            Check(Near(sr * Vector3.right, c0.normalized, 1e-5f), "sheared: the rotation keeps the X column's direction (Gram-Schmidt in Unity's order)");
            Check(MathF.Abs(Vector3.Dot(sr * Vector3.right, sr * Vector3.up)) < 1e-5f && Vector3.Dot(sr * Vector3.up, c1) > 0f, "sheared: its Y is square to X and on the side of the Y column");
            var old = RotDiff(ColumnsNormalised(sheared), sr);
            Check(old > 1f, $"sheared: 0.9.2's column-by-column normalising differs by {old:0.00} deg here (this shear is strong; a mild one gives the 3 deg seen in game)");
            var ls = sheared.lossyScale;
            Check(ls.x > 0f && ls.y > 0f && ls.z > 0f && ls.x <= c0.magnitude + 1e-5f && ls.y <= c1.magnitude + 1e-5f, $"sheared: lossyScale {S(ls)} is the diagonal after the rotation, not the column lengths ({c0.magnitude:0.000}, {c1.magnitude:0.000})");
            var e2 = InvError(sheared, p + new Vector3(0.5f, -0.2f, 0.1f));
            Check(e2 < 1e-5, $"sheared: inverse within 0.01 mm of the double reference ({e2 * 1000:0.0000} mm)");

            var deep = Matrix4x4.TRS(new Vector3(120f, 3f, -240f), Quaternion.Euler(-90f, 0f, 0f), new Vector3(100f, 100f, 100f))
                       * Matrix4x4.TRS(new Vector3(0.001f, 0.012f, 0.003f), Quaternion.Euler(10f, 80f, 5f), new Vector3(0.0001f, 0.0001f, 0.0001f));
            var e3 = InvError(deep, new Vector3(120.3f, 4.1f, -240.2f));
            Check(e3 < 1e-4, $"a scale-100 armature over a 0.0001 bone 270 m out: inverse within 0.1 mm of the double reference ({e3 * 1000:0.0000} mm)");

            var neg = Matrix4x4.TRS(p, q, new Vector3(-1f, 1f, 1f));
            var nl = neg.lossyScale;
            Check(Near(new Vector3(MathF.Abs(nl.x), MathF.Abs(nl.y), MathF.Abs(nl.z)), Vector3.one, 1e-5f), $"negative scale: lossyScale magnitudes are 1 ({S(nl)})");
            Check(neg.determinant < 0f, $"negative scale: determinant {neg.determinant:0.000} is negative");
            var e4 = InvError(neg, p + Vector3.one);
            Check(e4 < 1e-5, $"negative scale: inverse within 0.01 mm of the double reference ({e4 * 1000:0.0000} mm)");
            // No single rotation exists for a negative determinant; the in-game check prints Unity's
            // answer beside ours for that bone, so no claim is made here.
        }

        // ---- 0.9.3: the standing-height estimate (defect 1) ----

        private static void Heights()
        {
            Console.WriteLine("\n== standing head height (0.9.2 latched 2.0 m from the first seconds after spawn; the player stands 1.64 m)");
            var h = new HeightEstimate();
            h.Reset(0f);
            var t = 0f;
            for (; t < 3f; t += 1f / 120f) h.Add(t, 2.0f, true);
            for (; t < 30f; t += 1f / 120f) h.Add(t, 1.64f + 0.01f * MathF.Sin(t * 3f), true);
            Check(Near(h.Value, 1.64f, 0.015f), $"2.0 m for 3 s, then 1.64 m: the estimate is {h.Value:0.000} m");

            var g = new HeightEstimate();
            g.Reset(0f);
            for (t = 0f; t < 6f; t += 1f / 90f) g.Add(t, 2.0f, true);   // 2.0 m past the settling time
            for (; t < 40f; t += 1f / 90f) g.Add(t, 1.64f, true);
            Check(Near(g.Value, 1.64f, 0.01f), $"2.0 m for 6 s (past the settling), then 1.64 m: it comes down to {g.Value:0.000} m (no peak-hold; the drop restarts it)");

            var c = new HeightEstimate();
            c.Reset(0f);
            for (t = 0f; t < 20f; t += 1f / 120f) c.Add(t, 1.64f, true);
            for (; t < 22f; t += 1f / 120f) c.Add(t, 1.20f + 0.2f * (t - 20f) * 0f, true);   // crouching, a 0.44 m drop
            for (; t < 40f; t += 1f / 120f) c.Add(t, 1.64f, true);
            Check(Near(c.Value, 1.64f, 0.01f), $"a 2 s crouch in the middle: {c.Value:0.000} m");

            var f = new HeightEstimate();
            f.Reset(0f);
            for (t = 0f; t < 30f; t += 1f / 120f) f.Add(t, t < 15f ? 2.3f : 1.64f, t >= 15f);
            Check(Near(f.Value, 1.64f, 0.01f), $"while the floor readings disagree nothing counts: {f.Value:0.000} m");

            var s = new HeightEstimate();
            s.Reset(0f);
            for (t = 0f; t < 2.5f; t += 1f / 120f) s.Add(t, 1.64f, true);
            Check(float.IsNaN(s.Value), "no estimate in the first 3 s after a reset");
            for (; t < 30f; t += 1f / 120f) s.Add(t, 1.64f + (t > 10f ? 0.03f * MathF.Sin(t) : 0f), true);
            Check(Near(s.Value, 1.66f, 0.02f), $"swaying by 3 cm: {s.Value:0.000} m (the 80th percentile)");
            s.Reset(30f);
            Check(float.IsNaN(s.Value) && s.Count == 0, "Reset clears it (scene, rebuild, F2, F3)");

            var slow = new HeightEstimate();
            slow.Reset(0f);
            for (t = 0f; t < 40f; t += 1f / 72f) slow.Add(t, t < 20f ? 1.80f : 1.64f - 0f, true);
            Check(Near(slow.Value, 1.64f, 0.01f), $"a smaller change (1.80 then 1.64 m, a jump of 0.16 m) is followed within the 20 s window: {slow.Value:0.000} m");
        }

        // ---- 0.9.4: the hips stayed in front of the head after walking backward ----

        private static void Hips()
        {
            Console.WriteLine("\n== hips after walking backward with the stick (a 0.55 m torso; + is in front of the head)");
            const float torso = 0.55f, dt = 1f / 90f;
            foreach (var sitting in new[] { 0f, 1f })
            {
                var zone = (0.15f + 0.45f * sitting) * torso;
                float Walk(bool carry, float speed)
                {
                    Vector3 hips = Vector3.zero, head = Vector3.zero;
                    for (var t = 0f; t < 5f; t += dt)
                    {
                        var step = new Vector3(0f, 0f, t < 2f ? speed * dt : 0f);   // 2 s of walking, then 3 s still
                        if (carry) hips = HipsFollow.Carry(hips, head, head + step, 0f);
                        head += step;
                        hips = HipsFollow.Step(hips, head, zone, carry && t < 2f, dt);
                    }
                    return hips.z - head.z;
                }
                var name = sitting > 0f ? "seated" : "standing";
                var old = Walk(false, -2f);
                Check(old > 0.9f * zone, $"{name}, without the play space (0.9.3): the hips stay {old:0.00} m in front, the reported fault");
                Check(Near(Walk(true, -2f), 0f, 1e-3f) && Near(Walk(true, 2f), 0f, 1e-3f), $"{name}, carried with it: under the head after walking backward and forward");
            }
            var lean = Vector3.zero;
            for (var t = 0f; t < 3f; t += dt) lean = HipsFollow.Step(lean, new Vector3(0f, 0f, 0.07f), 0.15f * torso, false, dt);
            Check(Near(lean, Vector3.zero), "a 7 cm lean, standing still: the hips stay");
            var back = new Vector3(0f, 0f, 0.3f);
            for (var t = 0f; t < 2f; t += dt) back = HipsFollow.Step(back, Vector3.zero, 0.6f * torso, true, dt);
            Check(back.magnitude < 0.01f, $"seated with the hips 0.3 m in front: 2 s of walking brings them back ({back.magnitude:0.000} m)");
            // A 90 degree snap turn about the head at (1, 0, 0): the origin swings from (0, 0, 0) to (1, 0, 1).
            var turned = HipsFollow.Carry(new Vector3(1f, 0f, 0.1f), Vector3.zero, new Vector3(1f, 0f, 1f), 90f);
            Check(Near(turned, new Vector3(1.1f, 0f, 0f), 1e-4f), $"a snap turn turns the hips about the head: {S(turned)}");
        }
    }
}
