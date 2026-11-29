using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AtfAvatarProbe;
using CustomAvatars.Avatars;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using NeutralAvatar;
using UnityEngine;
using UnityEngine.Rendering;

namespace CustomAvatars
{
    /// <summary>
    /// The Unity objects one avatar file needs, shared by every body that wears it: a texture
    /// per stored texture, a mesh per stored mesh, a material per stored material. Built on the
    /// main thread in small steps (<see cref="Step"/>) so no frame spends more than the budget.
    /// Everything is marked DontUnloadUnusedAsset so a scene change does not unload it.
    /// </summary>
    public sealed class AvatarAssets
    {
        public readonly AvatarFile File;
        public readonly AvatarManifest Manifest;
        public readonly string Name;

        public readonly Texture2D[] Textures;
        public readonly Mesh[] Meshes;
        public Material[] Materials;
        /// <summary>Goes up each time the materials are rebuilt, so avatars know to reassign them.</summary>
        public int MaterialGeneration { get; private set; }

        public readonly List<string> TextureLines = new List<string>();
        public readonly List<string> MeshLines = new List<string>();
        public readonly List<string> StageLines = new List<string>();

        private readonly IEnumerator<bool> _steps;
        private readonly Stopwatch _total = new Stopwatch();
        private int _frames;
        private double _longestFrameMs;

        /// <summary>
        /// False for a file loaded only for other bodies (<see cref="AvatarLibrary"/>): its
        /// materials do not replace the worn avatar's lines in status.md.
        /// </summary>
        public bool Primary = true;
        /// <summary>Texture bytes and vertex count, taken before the managed copies are released, for the memory line.</summary>
        public readonly long TextureBytes;
        public readonly long Vertices;
        public double MainThreadMs => _total.Elapsed.TotalMilliseconds;
        public double LongestFrameMs => _longestFrameMs;

        public AvatarAssets(AvatarFile file, AvatarManifest manifest, string name)
        {
            foreach (var t in file.Textures) TextureBytes += t.Data?.Length ?? 0;
            foreach (var m in file.Meshes) Vertices += m.VertexCount;
            File = file;
            Manifest = manifest;
            Name = name;
            Textures = new Texture2D[file.Textures.Count];
            Meshes = new Mesh[file.Meshes.Count];
            Materials = new Material[file.Materials.Count];
            _steps = Build().GetEnumerator();
        }

        // The step being run, for naming the longest one.
        private string _stepName = "start";
        private double _lastStepMs, _longestStepMs;
        private string _longestStepName = "-";
        private int _framesOverTarget;
        /// <summary>The handoff's target for mod time per frame while building.</summary>
        public const double FrameTargetMs = 11.0;

        /// <summary>
        /// Runs build steps until the budget is used up. A step is not started when the last
        /// step's time would carry the frame past the budget, so one long step does not land on
        /// top of several short ones. At least one step runs per frame. Returns true when
        /// everything is built.
        /// </summary>
        public bool Step(float budgetMs)
        {
            _frames++;
            _total.Start();
            var sw = Stopwatch.StartNew();
            try
            {
                var steps = 0;
                while (true)
                {
                    var elapsed = sw.Elapsed.TotalMilliseconds;
                    if (steps > 0 && (elapsed >= budgetMs || elapsed + _lastStepMs > budgetMs)) return false;
                    var before = elapsed;
                    var name = _stepName;
                    var more = _steps.MoveNext();
                    _lastStepMs = sw.Elapsed.TotalMilliseconds - before;
                    // A step that starts one stage's work and ends in the next carries both names.
                    if (_lastStepMs > _longestStepMs) { _longestStepMs = _lastStepMs; _longestStepName = name == _stepName ? name : $"{name}, then {_stepName}"; }
                    steps++;
                    if (!more) return true;
                }
            }
            finally
            {
                _total.Stop();
                var ms = sw.Elapsed.TotalMilliseconds;
                if (ms > _longestFrameMs) _longestFrameMs = ms;
                if (ms > FrameTargetMs) _framesOverTarget++;
            }
        }

        public void LogFinished()
        {
            var line = $"built in {_total.Elapsed.TotalMilliseconds:F0} ms of main-thread time over {_frames} frames, longest frame {_longestFrameMs:F1} ms, " +
                       $"{_framesOverTarget} frames over {FrameTargetMs:0} ms; longest single step {_longestStepMs:F1} ms ({_longestStepName}); budget {Settings.Current.BuildBudgetMs:0.#} ms per frame";
            StageLines.Add(line);
            ModLog.Headline($"{ModLog.Stamp} avatar `{Name}` {line}");
        }

        // Each yield ends one step; Step decides from the clock whether the next one fits this frame.
        private IEnumerable<bool> Build()
        {
            ModLog.Section($"{ModLog.Stamp} building avatar `{Name}`");

            // Textures.
            var stage = Stopwatch.StartNew();
            ModLog.Line("### Textures");
            ModLog.Line("");
            for (var i = 0; i < File.Textures.Count; i++)
            {
                _stepName = $"texture {i} `{File.Textures[i].Name}`";
                Textures[i] = MakeTexture(i);
                yield return true;
            }
            StageLines.Add($"textures: {File.Textures.Count} in {stage.Elapsed.TotalMilliseconds:F0} ms wall time");

            // Meshes, then their blend shapes one shape per step.
            stage.Restart();
            ModLog.Line("");
            ModLog.Line("### Meshes");
            ModLog.Line("");
            for (var i = 0; i < File.Meshes.Count; i++)
            {
                var data = File.Meshes[i];
                var sw = Stopwatch.StartNew();
                Mesh mesh = null;
                string problem = null;
                double baseMs = 0;
                // The vertex data goes in several steps (positions, normals, tangents, each UV set,
                // colours, weights, bind poses, each submesh), so a large mesh does not take one
                // long frame. The mesh stays out of every renderer until all of it is in.
                var parts = MakeMeshParts(data);
                while (true)
                {
                    _stepName = $"mesh `{data.Name}` {parts.Current.Part}";
                    sw.Restart();
                    bool more;
                    try { more = parts.MoveNext(); }
                    catch (Exception e)
                    {
                        problem = $"{e.GetType().Name}: {e.Message} (in {parts.Current.Part})";
                        ModLog.Fail($"building mesh `{data.Name}`", e);
                        if (Interop.Alive(parts.Current.Building)) { try { UnityEngine.Object.Destroy(parts.Current.Building); } catch { } }
                        mesh = null;
                        break;
                    }
                    baseMs += sw.Elapsed.TotalMilliseconds;
                    if (!more) { mesh = parts.Current.Mesh; break; }
                    yield return true;
                }
                yield return true;

                var shapes = 0;
                double shapeMs = 0;
                if (mesh != null && data.BlendShapes.Count > 0)
                {
                    var v = data.VertexCount;
                    var dv = new Il2CppStructArray<UnityEngine.Vector3>(v);
                    var dn = new Il2CppStructArray<UnityEngine.Vector3>(v);
                    var dt = new Il2CppStructArray<UnityEngine.Vector3>(v);
                    for (var s = 0; s < data.BlendShapes.Count; s++)
                    {
                        _stepName = $"mesh `{data.Name}` blend shape {s} `{data.BlendShapes[s].Name}` ({data.BlendShapes[s].Frames.Count} frames)";
                        sw.Restart();
                        try { AddShape(mesh, data.BlendShapes[s], dv, dn, dt); shapes++; }
                        catch (Exception e)
                        {
                            problem = $"blend shape {s} `{data.BlendShapes[s].Name}`: {e.GetType().Name}: {e.Message}; later shapes are left out";
                            ModLog.Fail($"adding blend shapes to mesh `{data.Name}`", e);
                            break;
                        }
                        shapeMs += sw.Elapsed.TotalMilliseconds;
                        yield return true;
                    }
                }

                Meshes[i] = mesh;
                var line = mesh == null
                    ? $"mesh `{data.Name}`: NOT BUILT ({problem})"
                    : $"mesh `{data.Name}`: {data.VertexCount:N0} vertices, {data.SubMeshes.Count} submeshes, {data.BindPoseCount} bind poses, " +
                      $"{shapes} of {data.BlendShapes.Count} blend shapes, index format {mesh.indexFormat}; vertex data {baseMs:F1} ms, blend shapes {shapeMs:F0} ms" +
                      $"{(problem != null ? $"; PROBLEM: {problem}" : "")}";
                MeshLines.Add(line);
                ModLog.Line("- " + line);
                // The managed copy is not needed once Unity has the data.
                if (mesh != null) ReleaseMeshData(data);
            }
            StageLines.Add($"meshes: {File.Meshes.Count} in {stage.Elapsed.TotalMilliseconds:F0} ms wall time");

            // Materials, in steps of their own.
            _stepName = "the meshes' log lines";
            yield return true;
            stage.Restart();
            ModLog.Line("");
            ModLog.Line("### Materials");
            ModLog.Line("");
            if (Primary) MaterialBinder.ClearStatus();
            for (var i = 0; i < File.Materials.Count; i++)
            {
                _stepName = $"material {i} `{File.Materials[i].Name}`";
                var before = MaterialBinder.StatusLines.Count;
                Materials[i] = MaterialBinder.Bind(File.Materials[i], this);
                if (!Primary && MaterialBinder.StatusLines.Count > before) MaterialBinder.StatusLines.RemoveRange(before, MaterialBinder.StatusLines.Count - before);
                yield return true;
            }
            MaterialGeneration++;
            StageLines.Add($"materials: {File.Materials.Count} in {stage.Elapsed.TotalMilliseconds:F0} ms wall time");
            foreach (var l in StageLines) ModLog.Line("- " + l);
        }

        /// <summary>Rebuilds every material, after materials.txt or the onnr setting changed. Avatars pick them up next frame.</summary>
        public void RebuildMaterials(string why)
        {
            ModLog.Section($"{ModLog.Stamp} rebuilding the materials of `{Name}`: {why}");
            MaterialBinder.ClearStatus();
            var old = Materials;
            var next = new Material[File.Materials.Count];
            for (var i = 0; i < next.Length; i++) next[i] = MaterialBinder.Bind(File.Materials[i], this);
            Materials = next;
            MaterialGeneration++;
            foreach (var m in old) if (Interop.Alive(m)) { try { UnityEngine.Object.Destroy(m); } catch { } }
        }

        private Texture2D MakeTexture(int index)
        {
            var t = File.Textures[index];
            var label = $"texture {index} `{t.Name}`: {t.Format} {t.Width}x{t.Height}, {t.MipCount} mips, {(t.Linear ? "linear" : "sRGB")}" +
                        $"{(t.NormalPacking != "none" ? $", normal packing {t.NormalPacking}" : "")}, {t.Data.Length / 1048576.0:F2} MB";
            string outcome;
            Texture2D tex = null;
            var sw = Stopwatch.StartNew();
            if (!Enum.TryParse<TextureFormat>(t.Format, out var format))
                outcome = "NOT LOADED: this game's Unity has no texture format of that name";
            else
            {
                bool supported;
                try { supported = SystemInfo.SupportsTextureFormat(format); }
                catch { supported = false; }
                if (!supported) outcome = "NOT LOADED: SystemInfo.SupportsTextureFormat says this GPU does not support it";
                else
                {
                    try
                    {
                        tex = new Texture2D(t.Width, t.Height, format, t.MipCount, t.Linear) { name = $"CustomAvatars {t.Name}" };
                        tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        var handle = GCHandle.Alloc(t.Data, GCHandleType.Pinned);
                        try { tex.LoadRawTextureData(handle.AddrOfPinnedObject(), t.Data.Length); }
                        finally { handle.Free(); }
                        tex.wrapMode = (TextureWrapMode)t.WrapMode;
                        tex.filterMode = (FilterMode)t.FilterMode;
                        tex.anisoLevel = t.AnisoLevel;
                        tex.Apply(false, true);
                        outcome = $"loaded, supported, {sw.Elapsed.TotalMilliseconds:F1} ms";
                        t.Data = null;   // Unity has it now
                    }
                    catch (Exception e)
                    {
                        outcome = $"NOT LOADED: {e.GetType().Name}: {e.Message}";
                        if (Interop.Alive(tex)) { try { UnityEngine.Object.Destroy(tex); } catch { } }
                        tex = null;
                    }
                }
            }
            var line = $"{label}; {outcome}; exporter: {t.Note}";
            TextureLines.Add(line);
            ModLog.Line("- " + line);
            return tex;
        }

        /// <summary>The state of a mesh being built in parts: the part just done and the mesh.</summary>
        private sealed class MeshProgress
        {
            public string Part = "start";
            public Mesh Mesh;
            /// <summary>The mesh while it is being built, so a failure can destroy it.</summary>
            public Mesh Building;
        }

        private sealed class MeshParts
        {
            private readonly IEnumerator<string> _e;
            public readonly MeshProgress Current;
            public MeshParts(IEnumerator<string> e, MeshProgress progress) { _e = e; Current = progress; }
            public bool MoveNext()
            {
                if (!_e.MoveNext()) return false;
                Current.Part = _e.Current;
                return true;
            }
        }

        private static MeshParts MakeMeshParts(MeshData d)
        {
            var progress = new MeshProgress();
            return new MeshParts(MakeMesh(d, progress).GetEnumerator(), progress);
        }

        /// <summary>Builds the mesh, one part per step; each yield names the next part.</summary>
        private static IEnumerable<string> MakeMesh(MeshData d, MeshProgress progress)
        {
            var v = d.VertexCount;
            var mesh = new Mesh { name = $"CustomAvatars {d.Name}" };
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (v > 65535) mesh.indexFormat = IndexFormat.UInt32;
            progress.Mesh = null;
            progress.Building = mesh;

            yield return "positions";
            mesh.vertices = V3(d.Positions, v);
            if (d.Normals != null)
            {
                yield return "normals";
                mesh.normals = V3(d.Normals, v);
            }
            if (d.Tangents != null)
            {
                yield return "tangents";
                var t = new Il2CppStructArray<UnityEngine.Vector4>(v);
                var a = d.Tangents;
                for (var i = 0; i < v; i++) t[i] = new UnityEngine.Vector4(a[i * 4], a[i * 4 + 1], a[i * 4 + 2], a[i * 4 + 3]);
                mesh.tangents = t;
            }
            for (var ch = 0; ch < 4; ch++)
            {
                var uv = d.Uvs[ch];
                if (uv == null) continue;
                yield return $"uv {ch}";
                var a = uv.Data;
                switch (uv.Dimension)
                {
                    case 2:
                    {
                        var u = new Il2CppStructArray<UnityEngine.Vector2>(v);
                        for (var i = 0; i < v; i++) u[i] = new UnityEngine.Vector2(a[i * 2], a[i * 2 + 1]);
                        mesh.SetUVs(ch, u);
                        break;
                    }
                    case 3:
                    {
                        var u = new Il2CppStructArray<UnityEngine.Vector3>(v);
                        for (var i = 0; i < v; i++) u[i] = new UnityEngine.Vector3(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);
                        mesh.SetUVs(ch, u);
                        break;
                    }
                    default:
                    {
                        var u = new Il2CppStructArray<UnityEngine.Vector4>(v);
                        for (var i = 0; i < v; i++) u[i] = new UnityEngine.Vector4(a[i * 4], a[i * 4 + 1], a[i * 4 + 2], a[i * 4 + 3]);
                        mesh.SetUVs(ch, u);
                        break;
                    }
                }
            }
            if (d.Colors != null)
            {
                yield return "colours";
                var c = new Il2CppStructArray<Color32>(v);
                var a = d.Colors;
                for (var i = 0; i < v; i++) c[i] = new Color32(a[i * 4], a[i * 4 + 1], a[i * 4 + 2], a[i * 4 + 3]);
                mesh.colors32 = c;
            }
            if (d.BoneIndices != null)
            {
                yield return "bone weights";
                var w = new Il2CppStructArray<BoneWeight>(v);
                var bi = d.BoneIndices;
                var bw = d.BoneWeights;
                // A zero weight may name a bone past the bind poses; point it at bone 0 instead.
                var bones = d.BindPoseCount;
                for (var k = 0; k < bi.Length; k++) if (bi[k] >= bones) bi[k] = 0;
                for (var i = 0; i < v; i++)
                {
                    var k = i * 4;
                    w[i] = new BoneWeight
                    {
                        boneIndex0 = bi[k], weight0 = bw[k],
                        boneIndex1 = bi[k + 1], weight1 = bw[k + 1],
                        boneIndex2 = bi[k + 2], weight2 = bw[k + 2],
                        boneIndex3 = bi[k + 3], weight3 = bw[k + 3],
                    };
                }
                mesh.boneWeights = w;
            }
            if (d.BindPoses != null)
            {
                yield return "bind poses";
                var n = d.BindPoseCount;
                var b = new Il2CppStructArray<UnityEngine.Matrix4x4>(n);
                var a = d.BindPoses;
                for (var i = 0; i < n; i++)
                {
                    var o = i * 16;
                    var m = new UnityEngine.Matrix4x4();
                    m.m00 = a[o]; m.m01 = a[o + 1]; m.m02 = a[o + 2]; m.m03 = a[o + 3];
                    m.m10 = a[o + 4]; m.m11 = a[o + 5]; m.m12 = a[o + 6]; m.m13 = a[o + 7];
                    m.m20 = a[o + 8]; m.m21 = a[o + 9]; m.m22 = a[o + 10]; m.m23 = a[o + 11];
                    m.m30 = a[o + 12]; m.m31 = a[o + 13]; m.m32 = a[o + 14]; m.m33 = a[o + 15];
                    b[i] = m;
                }
                mesh.bindposes = b;
            }
            mesh.subMeshCount = d.SubMeshes.Count;
            for (var s = 0; s < d.SubMeshes.Count; s++)
            {
                yield return $"submesh {s}";
                var sm = d.SubMeshes[s];
                mesh.SetIndices(new Il2CppStructArray<int>(sm.Indices), (MeshTopology)sm.Topology, s, false, 0);
            }
            mesh.bounds = new Bounds(new UnityEngine.Vector3(d.BoundsCenter[0], d.BoundsCenter[1], d.BoundsCenter[2]),
                                     new UnityEngine.Vector3(d.BoundsExtents[0] * 2f, d.BoundsExtents[1] * 2f, d.BoundsExtents[2] * 2f));
            progress.Mesh = mesh;
        }

        /// <summary>
        /// Adds every frame of one blend shape. The three arrays are the mesh's size, zero
        /// everywhere except the vertices of the frame being added, and zero again afterwards.
        /// </summary>
        private static void AddShape(Mesh mesh, BlendShape shape, Il2CppStructArray<UnityEngine.Vector3> dv, Il2CppStructArray<UnityEngine.Vector3> dn, Il2CppStructArray<UnityEngine.Vector3> dt)
        {
            var zero = UnityEngine.Vector3.zero;
            foreach (var f in shape.Frames)
            {
                var idx = f.Vertices;
                for (var j = 0; j < idx.Length; j++)
                {
                    var i = idx[j];
                    dv[i] = new UnityEngine.Vector3(f.DeltaPositions[j * 3], f.DeltaPositions[j * 3 + 1], f.DeltaPositions[j * 3 + 2]);
                    if (f.DeltaNormals != null) dn[i] = new UnityEngine.Vector3(f.DeltaNormals[j * 3], f.DeltaNormals[j * 3 + 1], f.DeltaNormals[j * 3 + 2]);
                    if (f.DeltaTangents != null) dt[i] = new UnityEngine.Vector3(f.DeltaTangents[j * 3], f.DeltaTangents[j * 3 + 1], f.DeltaTangents[j * 3 + 2]);
                }
                try
                {
                    mesh.AddBlendShapeFrame(shape.Name, f.Weight, dv, f.DeltaNormals != null ? dn : null, f.DeltaTangents != null ? dt : null);
                }
                finally
                {
                    for (var j = 0; j < idx.Length; j++)
                    {
                        var i = idx[j];
                        dv[i] = zero;
                        if (f.DeltaNormals != null) dn[i] = zero;
                        if (f.DeltaTangents != null) dt[i] = zero;
                    }
                }
            }
        }

        private static Il2CppStructArray<UnityEngine.Vector3> V3(float[] a, int n)
        {
            var r = new Il2CppStructArray<UnityEngine.Vector3>(n);
            for (var i = 0; i < n; i++) r[i] = new UnityEngine.Vector3(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);
            return r;
        }

        /// <summary>Drops the managed vertex arrays; the counts, names and bounds stay for the logs and the renderers.</summary>
        private static void ReleaseMeshData(MeshData d)
        {
            d.Positions = null; d.Normals = null; d.Tangents = null; d.Colors = null;
            d.BoneIndices = null; d.BoneWeights = null;
            for (var i = 0; i < 4; i++) if (d.Uvs[i] != null) d.Uvs[i].Data = null;
            foreach (var s in d.SubMeshes) s.Indices = null;
            foreach (var b in d.BlendShapes)
                foreach (var f in b.Frames) { f.Vertices = new int[0]; f.DeltaPositions = null; f.DeltaNormals = null; f.DeltaTangents = null; }
        }

        public void Destroy()
        {
            foreach (var m in Materials) if (Interop.Alive(m)) { try { UnityEngine.Object.Destroy(m); } catch { } }
            foreach (var m in Meshes) if (Interop.Alive(m)) { try { UnityEngine.Object.Destroy(m); } catch { } }
            foreach (var t in Textures) if (Interop.Alive(t)) { try { UnityEngine.Object.Destroy(t); } catch { } }
        }
    }
}
