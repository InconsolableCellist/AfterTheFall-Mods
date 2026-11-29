using System;
using AtfAvatarProbe;
using UnityEngine;
using U3 = UnityEngine.Vector3;
using UQ = UnityEngine.Quaternion;
using UM = UnityEngine.Matrix4x4;

namespace CustomAvatars
{
    /// <summary>
    /// Proof in the game that the mod's own math (UnityMath.cs) gives Unity's answers. For the
    /// first 30 frames after an avatar is built, a handful of its bones' live poses go through
    /// both: Unity's interop math (which allocates, so only here) and the mod's. The result is
    /// logged once per avatar:
    /// `math check (…): max position diff … mm in `…` at bone `…`, rotation … deg in `…` at bone `…``
    /// with both values and the bone's lossy scale for each largest difference.
    ///
    /// Then the check runs again for 10 frames every 60 s (at most 10 times), and logs again only
    /// when a largest difference grew (at most 4 more lines), so a pose that only some animations
    /// reach still shows. Differences in a bone's local space (an inverse) are taken back to world
    /// units through the bone's matrix, so a centimetre rig's local units do not read as 100 times
    /// the error.
    /// </summary>
    public sealed class MathCheck
    {
        private const int FirstFrames = 30, LaterFrames = 10, MaxRuns = 10, MaxLaterLines = 4;
        private const float Every = 60f;
        private int _frames, _runs, _laterLines;
        private int _samples;
        private float _nextRun = -1f;
        private Worst _pos, _rot;
        private float _loggedPos, _loggedRot;
        private readonly string _label;
        private bool _failed;
        private Transform[] _nodes;

        private struct Worst
        {
            public float Diff;
            public string What;
            public int Bone;
            public string Ours, Unity;
            public Vector3 Lossy;
        }

        public MathCheck(string label) { _label = label; }

        private static string S(Vector3 v) => $"({v.x:0.#####}, {v.y:0.#####}, {v.z:0.#####})";
        private static string S(Quaternion q) => $"({q.x:0.#####}, {q.y:0.#####}, {q.z:0.#####}, {q.w:0.#####})";

        private void Pos(string what, int bone, Vector3 ours, U3 unity, Transform t, UM? toWorld = null)
        {
            var diff = ours - (Vector3)unity;
            if (toWorld.HasValue) diff = ((Matrix4x4)toWorld.Value).MultiplyVector(diff);
            var d = diff.magnitude * 1000f;
            _samples++;
            if (d > _pos.Diff) _pos = new Worst { Diff = d, What = what, Bone = bone, Ours = S(ours), Unity = S((Vector3)unity), Lossy = t.Lossy() };
        }

        private void Rot(string what, int bone, Quaternion ours, UQ unity, Transform t)
        {
            var u = (Quaternion)unity;
            var dot = MathF.Min(1f, MathF.Abs(Quaternion.Dot(ours.normalized, u.normalized)));
            var d = 2f * MathF.Acos(dot) * Mathf.Rad2Deg;
            _samples++;
            if (d > _rot.Diff) _rot = new Worst { Diff = d, What = what, Bone = bone, Ours = S(ours), Unity = S(u), Lossy = t.Lossy() };
        }

        /// <summary>From the avatar's Drive, after its pose is final.</summary>
        public void Step(Transform[] nodes)
        {
            if (_failed || nodes == null || nodes.Length < 3) return;
            var now = Clock.Now;
            var limit = _runs == 0 ? FirstFrames : LaterFrames;
            if (_frames >= limit)
            {
                if (_nextRun < 0f) { Report(); _nextRun = now + Every; }
                if (now < _nextRun || _runs >= MaxRuns) return;
                _runs++;
                _frames = 0;
                _nextRun = -1f;
            }
            _frames++;
            _nodes = nodes;
            try
            {
                var step = Math.Max(1, nodes.Length / 6);
                for (var i = step; i + step < nodes.Length; i += step)
                {
                    var a = nodes[i]; var b = nodes[i + step];
                    if (!Interop.Alive(a) || !Interop.Alive(b)) continue;
                    Quaternion qa = a.Rot(), qb = b.Rot();
                    Vector3 pa = a.Pos(), pb = b.Pos();
                    UQ uqa = qa, uqb = qb;
                    U3 upa = pa, upb = pb;
                    Rot("q * q", i, qa * qb, uqa * uqb, a);
                    Pos("q * v", i, qa * pb, uqa * upb, a);
                    Rot("Inverse", i, Quaternion.Inverse(qa), UQ.Inverse(uqa), a);
                    Rot("Slerp", i, Quaternion.Slerp(qa, qb, 0.3f), UQ.Slerp(uqa, uqb, 0.3f), a);
                    Rot("Lerp", i, Quaternion.Lerp(qa, qb, 0.6f), UQ.Lerp(uqa, uqb, 0.6f), a);
                    var fwd = qa * Vector3.forward; var up = qb * Vector3.up;
                    Rot("LookRotation", i, Quaternion.LookRotation(fwd, up), UQ.LookRotation(fwd, up), a);
                    Rot("FromToRotation", i, Quaternion.FromToRotation(pa - pb, fwd), UQ.FromToRotation(upa - upb, fwd), a);
                    Rot("AngleAxis", i, Quaternion.AngleAxis(37f, fwd), UQ.AngleAxis(37f, fwd), a);
                    Rot("Euler", i, Quaternion.Euler(qa.eulerAngles), UQ.Euler(uqa.eulerAngles), a);
                    Rot("eulerAngles", i, Quaternion.Euler(qa.eulerAngles), uqa, a);
                    Pos("Cross", i, Vector3.Cross(pa, pb), U3.Cross(upa, upb), a);
                    Pos("normalized", i, (pa - pb).normalized, (upa - upb).normalized, a);
                    var m = a.L2W();
                    var um = a.localToWorldMatrix;
                    Pos("MultiplyPoint3x4", i, m.MultiplyPoint3x4(pb), um.MultiplyPoint3x4(upb), a);
                    Pos("TransformPoint", i, a.TPoint(new Vector3(0.1f, 0.2f, 0.3f)), a.TransformPoint(new U3 { x = 0.1f, y = 0.2f, z = 0.3f }), a);
                    Pos("InverseTransformPoint", i, a.ITPoint(pb), a.InverseTransformPoint(upb), a, um);
                    Pos("matrix inverse", i, m.inverse.MultiplyPoint3x4(pb), um.inverse.MultiplyPoint3x4(upb), a, um);
                    Pos("matrix * matrix", i, (m * b.L2W()).MultiplyPoint3x4(pa), (um * b.localToWorldMatrix).MultiplyPoint3x4(upa), a);
                    Pos("matrix lossyScale", i, m.lossyScale, um.lossyScale, a);
                    Rot("matrix rotation", i, m.rotation, um.rotation, a);
                }
            }
            catch (Exception e) { ModLog.Fail("the math check", e); _failed = true; }
        }

        private string Name(int bone)
        {
            try { return _nodes != null && bone >= 0 && bone < _nodes.Length && Interop.Alive(_nodes[bone]) ? _nodes[bone].name : $"#{bone}"; }
            catch { return $"#{bone}"; }
        }

        private string Part(Worst w, string unit) =>
            w.What == null ? $"0 {unit}" :
            $"{w.Diff:0.###} {unit} in `{w.What}` at bone `{Name(w.Bone)}` (lossy scale {S(w.Lossy)}; ours {w.Ours}, Unity's {w.Unity})";

        private void Report()
        {
            var first = _runs == 0;
            var grew = _pos.Diff > _loggedPos * 1.25f + 0.001f || _rot.Diff > _loggedRot * 1.25f + 0.001f;
            if (!first && (!grew || _laterLines >= MaxLaterLines)) return;
            if (!first) _laterLines++;
            _loggedPos = _pos.Diff;
            _loggedRot = _rot.Diff;
            ModLog.Line($"- {ModLog.Stamp} math check ({_label}){(first ? "" : $", run {_runs + 1}, a largest difference grew")}: max position diff {Part(_pos, "mm")}; rotation {Part(_rot, "deg")}; over {_samples} samples of the avatar's live bones (the mod's own math against Unity's)");
        }
    }
}
