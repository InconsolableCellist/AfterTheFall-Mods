using System;
using System.Collections.Generic;
using AtfAvatarProbe;
using UnityEngine;

namespace CustomAvatars.Face
{
    /// <summary>
    /// Drives one avatar copy's face from Unified Expressions values: blend shapes from the
    /// manifest's <c>faceTracking.shapes</c> map and the eye bones from
    /// <c>faceTracking.eyeBoneLeft</c> and <c>eyeBoneRight</c>.
    ///
    /// Ported from the Dungeons of Eternity mod (src/CustomAvatars/Face/FaceDriver.cs). Kept: the
    /// grouping of several UE names on one blend shape, combined with max(); the per-source
    /// overrides; the smoothing formula; the face scale; the eye pitch and yaw from EyeY,
    /// EyeLeftX and EyeRightX with the pitch sign of the copy; relaxing when tracking is stale.
    /// Changed:
    ///   - the read path is <see cref="FaceParams"/> (pure, tested in src/FaceTest);
    ///   - renderers come from the <see cref="AvatarModel"/>'s own list, matched by the manifest
    ///     path under the avatar's root; the peer, voice and load-screen paths are gone;
    ///   - a shape eases back to its starting weight from the avatar file, not to 0, and when
    ///     tracking stops and every shape and eye is back at rest the driver stops writing;
    ///   - a weight is written only when it moved by more than 0.01;
    ///   - the eye axes are the avatar's own up (hips to head) and right (left to right upper leg)
    ///     in its rest pose, carried into each eye's parent frame. The copy used the model root's
    ///     axes in world space, which is the same thing while the head is upright. Each eye keeps
    ///     its own smoothed offset from its rest rotation, so a solver that resets bones to rest
    ///     every frame does not break the smoothing.
    /// </summary>
    public sealed class FaceDriver
    {
        private sealed class Target
        {
            public SkinnedMeshRenderer Renderer;
            public int Index;
            public string ShapeName;
            public readonly List<string> Sources = new List<string>();
            public float Rest, Written, LastSet = float.NaN;
        }

        private sealed class Eye
        {
            public Transform T;
            public string Path;
            public bool Left;
            public Quaternion Rest;
            public Vector3 Up, Right;
            public Quaternion Offset = Quaternion.identity;
        }

        private static bool _tableLogged;

        public readonly AvatarModel Model;
        public readonly string Label;
        public readonly List<string> Lines = new List<string>();
        private readonly List<Target> _targets = new List<Target>();
        private readonly List<Eye> _eyes = new List<Eye>();
        private FaceOverrides _overrides;
        private Transform _head;
        private float _headRestScale = 1f;
        private bool _settled = true;

        /// <summary>Unified Expressions names in the manifest, and how many of them landed on a blend shape.</summary>
        public int ManifestShapes { get; private set; }
        public int MappedShapes { get; private set; }
        public int TargetCount => _targets.Count;
        public HashSet<string> Read { get; private set; } = new HashSet<string>(StringComparer.Ordinal);
        public string EyeLine { get; private set; } = "no eye bones";
        public string Summary { get; private set; } = "";
        /// <summary>The UE names this avatar maps, for the status page's "with data" count.</summary>
        public readonly List<string> MappedNames = new List<string>();

        private FaceDriver(AvatarModel model, string label) { Model = model; Label = label; }

        public static FaceDriver Build(AvatarModel model, string label)
        {
            var d = new FaceDriver(model, label);
            d.BuildMap();
            return d;
        }

        private void BuildMap()
        {
            var assets = Model.Assets;
            var manifest = assets.Manifest;
            var ft = manifest?.faceTracking;
            var root = Model.Nodes[0];

            _overrides = FaceOverrides.Load(AvatarSource.AvatarsDir, assets.Name, out var overrideSummary);
            if (_overrides == null && manifest?.name != null && manifest.name != assets.Name)
            {
                var other = FaceOverrides.Load(AvatarSource.AvatarsDir, manifest.name, out var otherSummary);
                if (other != null) { _overrides = other; overrideSummary = otherSummary; }
            }

            // The rest pose in the root's space, from the file: each eye's parent frame, the
            // avatar's up and right, and the head's scale.
            var nodes = assets.File.Nodes;
            var count = Math.Min(nodes.Count, Model.Nodes.Length);
            var restRot = new Quaternion[count];
            var restPos = new Vector3[count];
            var restScale = new Vector3[count];
            var index = new Dictionary<IntPtr, int>();
            for (var i = 0; i < count; i++)
            {
                if (Interop.Alive(Model.Nodes[i])) index[Model.Nodes[i].Pointer] = i;
                if (i == 0) { restRot[0] = Quaternion.identity; restPos[0] = Vector3.zero; restScale[0] = Vector3.one; continue; }
                var n = nodes[i];
                var p = n.Parent >= 0 && n.Parent < i ? n.Parent : 0;
                var local = new Vector3(n.Position[0], n.Position[1], n.Position[2]);
                restPos[i] = restPos[p] + restRot[p] * Vector3.Scale(restScale[p], local);
                restRot[i] = restRot[p] * new Quaternion(n.Rotation[0], n.Rotation[1], n.Rotation[2], n.Rotation[3]);
                restScale[i] = Vector3.Scale(restScale[p], new Vector3(n.Scale[0], n.Scale[1], n.Scale[2]));
            }
            int IndexOf(Transform t) => Interop.Alive(t) && index.TryGetValue(t.Pointer, out var k) ? k : -1;

            _head = Model.Bone("Head");
            var headIndex = IndexOf(_head);
            if (headIndex >= 0) _headRestScale = Math.Max(1e-6f, restScale[headIndex].magnitude);

            if (ft?.shapes == null || ft.shapes.Count == 0)
            {
                Summary = "the manifest has no face tracking shapes";
                Lines.Add($"face ({Label}): {Summary}");
            }
            else
            {
                ManifestShapes = ft.shapes.Count;
                var byKey = new Dictionary<string, Target>(StringComparer.Ordinal);
                var missing = new List<string>();
                foreach (var kv in ft.shapes)
                {
                    var reference = kv.Value;
                    if (reference == null) { missing.Add($"{kv.Key} (no reference)"); continue; }
                    var t = string.IsNullOrEmpty(reference.renderer) ? root : root.Find(reference.renderer);
                    if (!Interop.Alive(t)) { missing.Add($"{kv.Key} (renderer `{reference.renderer}` not found)"); continue; }
                    SkinnedMeshRenderer smr = null;
                    foreach (var r in Model.Renderers)
                        if (Interop.Alive(r) && r.transform.Pointer == t.Pointer && r is SkinnedMeshRenderer s) { smr = s; break; }
                    if (smr == null || !Interop.Alive(smr.sharedMesh)) { missing.Add($"{kv.Key} (`{reference.renderer}` has no skinned mesh)"); continue; }
                    var shapeCount = smr.sharedMesh.blendShapeCount;
                    if (reference.index < 0 || reference.index >= shapeCount) { missing.Add($"{kv.Key} (index {reference.index}, `{reference.renderer}` has {shapeCount} shapes)"); continue; }

                    var key = $"{reference.renderer}#{reference.index}";
                    if (!byKey.TryGetValue(key, out var target))
                    {
                        var rest = smr.GetBlendShapeWeight(reference.index);
                        string shapeName;
                        try { shapeName = smr.sharedMesh.GetBlendShapeName(reference.index); } catch { shapeName = "?"; }
                        target = new Target { Renderer = smr, Index = reference.index, ShapeName = shapeName, Rest = rest, Written = rest };
                        byKey[key] = target;
                        _targets.Add(target);
                    }
                    target.Sources.Add(kv.Key);
                    MappedNames.Add(kv.Key);
                }
                MappedShapes = MappedNames.Count;
                var shared = 0;
                foreach (var t in _targets) if (t.Sources.Count > 1) shared++;
                Summary = $"{MappedShapes} of {ManifestShapes} Unified Expressions shapes mapped onto {_targets.Count} blend shapes" +
                          (shared > 0 ? $" ({shared} fed by more than one)" : "") + $"; {overrideSummary}";
                Lines.Add($"face ({Label}): {Summary}");
                if (missing.Count > 0) Lines.Add($"face ({Label}): not mapped: {string.Join(", ", missing)}");
                if (!_tableLogged)
                {
                    _tableLogged = true;
                    foreach (var t in _targets)
                        Lines.Add($"  - {string.Join(" + ", t.Sources)} -> `{t.Renderer.name}` shape {t.Index} `{t.ShapeName}`, starting weight {t.Rest:0.#}");
                }
            }

            // Eyes.
            if (ft != null && ft.eyeUseBones)
            {
                Vector3 up = Vector3.up, right = Vector3.right;
                var axes = "the avatar root's axes";
                int hips = IndexOf(Model.Bone("Hips")), ll = IndexOf(Model.Bone("LeftUpperLeg")), rl = IndexOf(Model.Bone("RightUpperLeg"));
                if (hips >= 0 && headIndex >= 0 && (restPos[headIndex] - restPos[hips]).sqrMagnitude > 1e-8f)
                {
                    up = (restPos[headIndex] - restPos[hips]).normalized;
                    axes = "up from hips to head";
                    if (ll >= 0 && rl >= 0)
                    {
                        var r = Vector3.ProjectOnPlane(restPos[rl] - restPos[ll], up);
                        if (r.sqrMagnitude > 1e-8f) { right = r.normalized; axes += ", right from the left to the right upper leg"; }
                        else right = Vector3.ProjectOnPlane(Vector3.right, up).normalized;
                    }
                    else right = Vector3.ProjectOnPlane(Vector3.right, up).normalized;
                }
                var found = new List<string>();
                foreach (var (path, side) in new[] { (ft.eyeBoneLeft, "left"), (ft.eyeBoneRight, "right") })
                {
                    Transform t = null;
                    if (!string.IsNullOrEmpty(path)) { try { t = root.Find(path); } catch { t = null; } }
                    var i = IndexOf(t);
                    if (i <= 0) { found.Add($"{side} `{path}` NOT FOUND"); continue; }
                    var parent = nodes[i].Parent >= 0 && nodes[i].Parent < count ? nodes[i].Parent : 0;
                    var inv = Quaternion.Inverse(restRot[parent]);
                    var n = nodes[i];
                    _eyes.Add(new Eye
                    {
                        T = t, Path = path, Left = side == "left",
                        Rest = new Quaternion(n.Rotation[0], n.Rotation[1], n.Rotation[2], n.Rotation[3]),
                        Up = (inv * up).normalized, Right = (inv * right).normalized,
                    });
                    found.Add($"{side} `{path}`");
                }
                EyeLine = $"{_eyes.Count} eye bones driven: {string.Join(", ", found)}; axes: {axes}; manifest eyeMaxDegrees " +
                          (ft.eyeMaxDegrees != null && ft.eyeMaxDegrees.Count > 0 ? string.Join(", ", ft.eyeMaxDegrees) : "none") + " (not used; face_eye_pitch and face_eye_yaw are)";
            }
            else EyeLine = ft == null ? "no eye bones: the manifest has no faceTracking" : "no eye bones: the manifest's eyeUseBones is false";
            Lines.Add($"face ({Label}): {EyeLine}");

            Read = FaceParams.ParametersRead(MappedNames, _eyes.Count > 0);
        }

        /// <summary>
        /// True when the head bone is shrunk to almost nothing (the first-person head chop, or a
        /// body mode that shrinks the spine). Measured from the head's scale against the root's,
        /// relative to the same ratio in the rest pose.
        /// </summary>
        public bool HeadHidden()
        {
            if (!Interop.Alive(_head) || !Model.Alive) return false;
            var root = Model.Nodes[0].lossyScale.magnitude;
            if (root < 1e-9f) return true;
            return _head.lossyScale.magnitude / root < 0.05f * _headRestScale;
        }

        /// <summary>
        /// Applies the latest values when <paramref name="tracking"/> is set, else eases back to
        /// rest. Call from OnLateUpdate after the body is posed.
        /// </summary>
        public void Apply(FaceState state, FaceSettings s, float deltaTime, bool tracking)
        {
            if (!tracking && _settled) return;
            if (tracking && state == null) tracking = false;
            var dt = Math.Max(0f, Math.Min(deltaTime, 0.1f));
            var k = tracking ? 1f - Mathf.Exp(-Math.Max(0.1f, s.Smoothing) * dt * 60f) : 1f - Mathf.Exp(-2f * dt);
            var scale = Mathf.Clamp(s.Scale, 0f, 2f) * 100f;
            var still = true;

            for (var i = 0; i < _targets.Count; i++)
            {
                var target = _targets[i];
                float goal;
                if (tracking)
                {
                    // max(): two UE names on one blend shape are two halves of one motion.
                    var wanted = 0f;
                    for (var j = 0; j < target.Sources.Count; j++)
                    {
                        var name = target.Sources[j];
                        FaceParams.TryRead(state, name, s.EyelidOpen, out var value);
                        if (_overrides != null) value = _overrides.Apply(name, value);
                        if (value > wanted) wanted = value;
                    }
                    goal = FaceParams.Clamp01(wanted) * scale;
                }
                else goal = target.Rest;

                target.Written += (goal - target.Written) * k;
                if (!tracking && Math.Abs(target.Written - target.Rest) < 0.01f) target.Written = target.Rest;
                else still = false;
                if (!float.IsNaN(target.LastSet) && Math.Abs(target.Written - target.LastSet) <= 0.01f) continue;
                if (!Interop.Alive(target.Renderer)) continue;
                try { target.Renderer.SetBlendShapeWeight(target.Index, target.Written); target.LastSet = target.Written; }
                catch { }
            }

            if (_eyes.Count > 0)
            {
                float leftYaw = 0f, rightYaw = 0f, pitch = 0f;
                if (tracking)
                {
                    FaceParams.TryRaw(state, "EyeLeftX", out leftYaw);
                    FaceParams.TryRaw(state, "EyeRightX", out rightYaw);
                    FaceParams.TryRaw(state, "EyeY", out pitch);
                }
                for (var i = 0; i < _eyes.Count; i++)
                {
                    var eye = _eyes[i];
                    if (!Interop.Alive(eye.T)) continue;
                    var yaw = eye.Left ? leftYaw : rightYaw;
                    if (float.IsNaN(yaw)) yaw = 0f;
                    var p = float.IsNaN(pitch) ? 0f : pitch;
                    yaw = Mathf.Clamp(yaw, -1f, 1f) * s.EyeYaw;
                    p = Mathf.Clamp(p, -1f, 1f) * s.EyePitch;
                    var wanted = Quaternion.AngleAxis(yaw, eye.Up) * Quaternion.AngleAxis(-p, eye.Right);
                    eye.Offset = Quaternion.Slerp(eye.Offset, wanted, k);
                    if (!tracking && Quaternion.Angle(eye.Offset, Quaternion.identity) < 0.05f) eye.Offset = Quaternion.identity;
                    else still = false;
                    try { eye.T.localRotation = eye.Offset * eye.Rest; } catch { }
                }
            }
            _settled = !tracking && still;
        }
    }
}
