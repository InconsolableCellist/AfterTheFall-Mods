using System;
using System.Collections.Generic;
using System.Diagnostics;
using AtfAvatarProbe;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace CustomAvatars
{
    /// <summary>
    /// The first-person instance's meshes with the parts <c>first_person_body</c> leaves out
    /// really removed.
    ///
    /// 0.3.0 shrank the left-out bones to nothing, which left collapsed triangles where kept and
    /// removed skin met, and could not touch a mesh that is not skinned (the `Spiked Collar` is a
    /// plain MeshRenderer on a neck bone). Now, once per body mode, each skinned mesh gets a
    /// first-person copy whose index buffers keep only the triangles whose three corners each
    /// have at least <c>fp_keep_weight</c> of their skin weight on kept bones (the upper arms and
    /// everything under them; and the upper legs with <c>limbs</c>). The copy has the vertex data
    /// of the original (read back from the mesh this mod built, which stays readable) and no blend
    /// shapes: nothing that has a blend shape (the face) is kept in these modes, and the face
    /// driver writes no weight while the head is hidden. Renderers that are not skinned are
    /// switched off unless they hang under a kept bone. The copy is built a few milliseconds per
    /// frame; until it is ready the bones are shrunk as in 0.3.0. The mirror instance keeps the
    /// full meshes, and <c>full</c> puts the originals back.
    /// </summary>
    public sealed class FirstPersonMeshes
    {
        private readonly AvatarModel _model;
        private readonly int[] _parent;
        private FirstPersonBody _mode = FirstPersonBody.Full;
        private float _threshold = -1f;
        private IEnumerator<bool> _build;
        private readonly Dictionary<IntPtr, Mesh> _variants = new Dictionary<IntPtr, Mesh>();
        private readonly Dictionary<IntPtr, Mesh> _originals = new Dictionary<IntPtr, Mesh>();
        private readonly List<(Renderer r, bool enabled)> _switchedOff = new List<(Renderer, bool)>();
        private string _step = "";

        public bool Applied { get; private set; }
        public FirstPersonBody AppliedMode { get; private set; } = FirstPersonBody.Full;
        public string Line { get; private set; } = "full meshes";

        public FirstPersonMeshes(AvatarModel model)
        {
            _model = model;
            _parent = new int[model.Nodes.Length];
            for (var i = 0; i < _parent.Length; i++) _parent[i] = model.Assets.File.Nodes[i].Parent;
        }

        /// <summary>Whether the triangles of the left-out parts are removed for this mode now.</summary>
        public bool ReadyFor(FirstPersonBody mode) => mode != FirstPersonBody.Full && Applied && AppliedMode == mode;

        /// <summary>Per frame: starts, continues or undoes the variant for the wanted mode.</summary>
        public void Update(FirstPersonBody mode, float threshold, float budgetMs)
        {
            if (mode == FirstPersonBody.Full)
            {
                if (Applied || _build != null) Revert("first_person_body = full");
                _mode = mode;
                return;
            }
            if (mode != _mode || Math.Abs(threshold - _threshold) > 1e-4f)
            {
                Revert(mode != _mode ? $"first_person_body changed to {mode.ToString().ToLowerInvariant()}" : "fp_keep_weight changed");
                _mode = mode;
                _threshold = threshold;
                _build = Build(mode, threshold).GetEnumerator();
                Line = $"building the {mode.ToString().ToLowerInvariant()} meshes (bones shrunk meanwhile)";
            }
            if (_build == null) return;
            var sw = Stopwatch.StartNew();
            try
            {
                while (sw.Elapsed.TotalMilliseconds < budgetMs)
                {
                    if (_build.MoveNext()) continue;
                    _build = null;
                    break;
                }
            }
            catch (Exception e)
            {
                _build = null;
                ModLog.Fail("building the first-person meshes", e);
                Line = $"FAILED while {_step}: {e.GetType().Name}: {e.Message}; the bones are shrunk instead";
                DestroyVariants();
            }
        }

        private IEnumerable<bool> Build(FirstPersonBody mode, float threshold)
        {
            var total = Stopwatch.StartNew();
            var nodes = _model.Nodes;
            // Kept bones: the roots of the kept limbs and everything under them.
            var roots = new List<Transform>();
            foreach (var n in mode == FirstPersonBody.Limbs ? new[] { "LeftUpperArm", "RightUpperArm", "LeftUpperLeg", "RightUpperLeg" } : new[] { "LeftUpperArm", "RightUpperArm" })
            {
                var t = _model.Bone(n);
                if (t != null) roots.Add(t);
            }
            var kept = new bool[nodes.Length];
            for (var i = 0; i < nodes.Length; i++)
            {
                foreach (var r in roots) if (nodes[i].Pointer == r.Pointer) kept[i] = true;
                if (!kept[i] && _parent[i] >= 0 && kept[_parent[i]]) kept[i] = true;
            }
            var keptPtr = new HashSet<IntPtr>();
            for (var i = 0; i < nodes.Length; i++) if (kept[i]) keptPtr.Add(nodes[i].Pointer);
            var report = new List<string>();
            yield return true;

            foreach (var r in _model.Renderers)
            {
                if (!(r is SkinnedMeshRenderer smr) || !Interop.Alive(smr)) continue;
                var mesh = smr.sharedMesh;
                if (!Interop.Alive(mesh)) continue;
                if (_originals.TryGetValue(smr.Pointer, out var orig) && Interop.Alive(orig)) mesh = orig;
                _step = $"reading `{mesh.name}`";
                if (!mesh.isReadable) { report.Add($"`{mesh.name}`: not readable, left whole"); continue; }
                var bones = smr.bones;
                var boneKept = new bool[bones?.Length ?? 0];
                for (var b = 0; b < boneKept.Length; b++) boneKept[b] = bones[b] != null && keptPtr.Contains(bones[b].Pointer);
                var weights = mesh.boneWeights;
                var vcount = mesh.vertexCount;
                var keep = new bool[vcount];
                yield return true;
                if (weights == null || weights.Length != vcount) { report.Add($"`{mesh.name}`: no bone weights, left whole"); continue; }
                for (var start = 0; start < vcount; start += 8000)
                {
                    _step = $"weighing the vertices of `{mesh.name}`";
                    var end = Math.Min(vcount, start + 8000);
                    for (var v = start; v < end; v++)
                    {
                        var w = weights[v];
                        float K(int i, float wt) => i >= 0 && i < boneKept.Length && boneKept[i] ? wt : 0f;
                        keep[v] = K(w.boneIndex0, w.weight0) + K(w.boneIndex1, w.weight1) + K(w.boneIndex2, w.weight2) + K(w.boneIndex3, w.weight3) >= threshold;
                    }
                    yield return true;
                }

                var subs = mesh.subMeshCount;
                var newIndices = new List<int[]>();
                var keptTris = 0; var allTris = 0;
                for (var sIdx = 0; sIdx < subs; sIdx++)
                {
                    _step = $"filtering submesh {sIdx} of `{mesh.name}`";
                    var topology = mesh.GetTopology(sIdx);
                    var idx = mesh.GetIndices(sIdx);
                    var n = idx?.Length ?? 0;
                    var list = new List<int>(n);
                    var corners = topology == MeshTopology.Triangles ? 3 : topology == MeshTopology.Quads ? 4 : 1;
                    for (var i = 0; i + corners <= n; i += corners)
                    {
                        allTris++;
                        var ok = true;
                        for (var c = 0; c < corners && ok; c++) ok = keep[idx[i + c]];
                        if (!ok) continue;
                        keptTris++;
                        for (var c = 0; c < corners; c++) list.Add(idx[i + c]);
                    }
                    newIndices.Add(list.ToArray());
                    yield return true;
                }

                // The copy: the same vertex data, the kept faces, no blend shapes.
                _step = $"copying `{mesh.name}`";
                var copy = new Mesh { name = mesh.name + " (first person)" };
                copy.hideFlags = HideFlags.DontUnloadUnusedAsset;
                copy.indexFormat = mesh.indexFormat;
                copy.vertices = mesh.vertices;
                yield return true;
                copy.normals = mesh.normals;
                copy.tangents = mesh.tangents;
                yield return true;
                for (var ch = 0; ch < 4; ch++)
                {
                    var uv = new Il2CppSystem.Collections.Generic.List<UnityEngine.Vector4>();
                    mesh.GetUVs(ch, uv);
                    if (uv.Count == vcount) copy.SetUVs(ch, uv);
                    yield return true;
                }
                var colors = mesh.colors32;
                if (colors != null && colors.Length == vcount) copy.colors32 = colors;
                copy.boneWeights = weights;
                copy.bindposes = mesh.bindposes;
                yield return true;
                copy.subMeshCount = subs;
                for (var sIdx = 0; sIdx < subs; sIdx++) copy.SetIndices(new Il2CppStructArray<int>(newIndices[sIdx]), mesh.GetTopology(sIdx), sIdx, false, 0);
                copy.bounds = mesh.bounds;
                _variants[smr.Pointer] = copy;
                if (!_originals.ContainsKey(smr.Pointer)) _originals[smr.Pointer] = mesh;
                report.Add($"`{mesh.name}`: {keptTris} of {allTris} faces kept");
                yield return true;
            }

            // Switch the variants in, and the renderers that are not skinned off unless kept.
            foreach (var r in _model.Renderers)
            {
                if (!Interop.Alive(r)) continue;
                if (r is SkinnedMeshRenderer smr)
                {
                    if (_variants.TryGetValue(smr.Pointer, out var v)) smr.sharedMesh = v;
                    continue;
                }
                if (keptPtr.Contains(r.transform.Pointer)) continue;
                _switchedOff.Add((r, r.enabled));
                r.enabled = false;
                report.Add($"`{r.name}` (not skinned, not under a kept bone): switched off");
            }
            Applied = true;
            AppliedMode = mode;
            Line = $"{mode.ToString().ToLowerInvariant()} meshes in use, built in {total.Elapsed.TotalMilliseconds:F0} ms wall time over several frames: {string.Join("; ", report)}";
            ModLog.Line($"- {ModLog.Stamp} first-person meshes: {Line}");
        }

        private void Revert(string why)
        {
            _build = null;
            if (Applied)
            {
                foreach (var r in _model.Renderers)
                {
                    if (!(r is SkinnedMeshRenderer smr) || !Interop.Alive(smr)) continue;
                    if (!_originals.TryGetValue(smr.Pointer, out var orig) || !Interop.Alive(orig)) continue;
                    smr.sharedMesh = orig;
                    ReapplyWeights(smr);
                }
                foreach (var (r, enabled) in _switchedOff) if (Interop.Alive(r)) r.enabled = enabled;
                ModLog.Line($"- {ModLog.Stamp} first-person meshes: full meshes back ({why})");
            }
            _switchedOff.Clear();
            Applied = false;
            AppliedMode = FirstPersonBody.Full;
            DestroyVariants();
            Line = "full meshes";
        }

        /// <summary>The blend shape weights the export set, which a mesh swap resets.</summary>
        private void ReapplyWeights(SkinnedMeshRenderer smr)
        {
            foreach (var rd in _model.Assets.File.Renderers)
            {
                if (rd.Node < 0 || rd.Node >= _model.Nodes.Length || _model.Nodes[rd.Node].Pointer != smr.transform.Pointer) continue;
                var count = Math.Min(rd.BlendWeights.Length, smr.sharedMesh.blendShapeCount);
                for (var s = 0; s < count; s++) if (rd.BlendWeights[s] != 0f) smr.SetBlendShapeWeight(s, rd.BlendWeights[s]);
            }
        }

        private void DestroyVariants()
        {
            foreach (var kv in _variants) if (Interop.Alive(kv.Value)) { try { UnityEngine.Object.Destroy(kv.Value); } catch { } }
            _variants.Clear();
        }

        public void Dispose()
        {
            try { Revert("the first-person avatar is removed"); } catch { }
        }
    }
}
