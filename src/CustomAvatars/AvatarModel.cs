using System;
using System.Collections.Generic;
using System.Diagnostics;
using AtfAvatarProbe;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace CustomAvatars
{
    /// <summary>
    /// The objects of one avatar copy: its transform hierarchy, its renderers and its humanoid
    /// bone map, using the shared meshes, textures and materials of <see cref="AvatarAssets"/>.
    /// Both the mirror instance (<see cref="AvatarInstance"/>) and the first-person instance
    /// (<see cref="FirstPerson"/>) are built from this. The hierarchy has Transforms and
    /// renderers only: no collider and no rigidbody, so nothing of the game's physics or
    /// raycasts can hit it.
    /// </summary>
    public sealed class AvatarModel
    {
        public readonly AvatarAssets Assets;
        public GameObject Root { get; private set; }
        public Transform[] Nodes { get; private set; }
        public readonly List<GameObject> Objects = new List<GameObject>();
        public readonly List<Renderer> Renderers = new List<Renderer>();
        private readonly List<(Renderer renderer, int[] materials)> _slots = new List<(Renderer, int[])>();
        private int _materialGeneration;

        /// <summary>Humanoid bone name (Unity HumanBodyBones names) to the avatar's Transform.</summary>
        public readonly Dictionary<string, Transform> Bones = new Dictionary<string, Transform>(StringComparer.Ordinal);
        public Vector3 StoredRootScale { get; private set; } = Vector3.one;
        public int Layer { get; private set; } = -1;
        public double BuildMs { get; private set; }

        public AvatarModel(AvatarAssets assets) { Assets = assets; }

        public bool Alive => Interop.Alive(Root);

        public Transform Bone(string humanoid) => Bones.TryGetValue(humanoid, out var t) && Interop.Alive(t) ? t : null;

        /// <summary>
        /// Builds the hierarchy at the origin with the stored root scale, inactive, in
        /// <paramref name="scene"/>. Returns false (and logs why) when no renderer has a mesh.
        /// </summary>
        public bool Build(string rootName, Scene scene, List<string> log)
        {
            var sw = Stopwatch.StartNew();
            var f = Assets.File;
            Nodes = new Transform[f.Nodes.Count];
            for (var i = 0; i < f.Nodes.Count; i++)
            {
                var n = f.Nodes[i];
                var go = new GameObject(i == 0 ? $"{rootName} {n.Name}" : n.Name);
                if (i == 0)
                {
                    go.SetActive(false);
                    Root = go;
                    try { if (scene.IsValid()) SceneManager.MoveGameObjectToScene(go, scene); }
                    catch (Exception e) { ModLog.Fail("moving an avatar into a scene", e); }
                }
                var t = go.transform;
                if (i > 0) t.SetParent(Nodes[n.Parent], false);
                t.localPosition = new Vector3(n.Position[0], n.Position[1], n.Position[2]);
                t.localRotation = new Quaternion(n.Rotation[0], n.Rotation[1], n.Rotation[2], n.Rotation[3]);
                t.localScale = new Vector3(n.Scale[0], n.Scale[1], n.Scale[2]);
                if (i > 0 && !n.Active) go.SetActive(false);
                Nodes[i] = t;
                Objects.Add(go);
            }
            StoredRootScale = new Vector3(f.Nodes[0].Scale[0], f.Nodes[0].Scale[1], f.Nodes[0].Scale[2]);

            for (var i = 0; i < f.Renderers.Count; i++)
            {
                var rd = f.Renderers[i];
                var mesh = Assets.Meshes[rd.Mesh];
                if (!Interop.Alive(mesh)) { log.Add($"renderer `{rd.Name}`: skipped, its mesh was not built"); continue; }
                var go = Nodes[rd.Node].gameObject;
                Renderer r;
                if (rd.Skinned)
                {
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    // As many bones as the mesh has bind poses: Unity logs an error when the two differ.
                    var bindPoses = f.Meshes[rd.Mesh].BindPoseCount;
                    var count = bindPoses > 0 ? bindPoses : rd.Bones.Length;
                    if (rd.Bones.Length != count) log.Add($"renderer `{rd.Name}`: {rd.Bones.Length} bones for {bindPoses} bind poses; using {count}");
                    var bones = new Il2CppReferenceArray<Transform>(count);
                    var fallback = rd.RootBone >= 0 ? Nodes[rd.RootBone] : Nodes[0];
                    for (var b = 0; b < count; b++) bones[b] = b < rd.Bones.Length && rd.Bones[b] >= 0 ? Nodes[rd.Bones[b]] : fallback;
                    smr.bones = bones;
                    if (rd.RootBone >= 0) smr.rootBone = Nodes[rd.RootBone];
                    smr.sharedMesh = mesh;
                    smr.localBounds = new Bounds(new Vector3(rd.BoundsCenter[0], rd.BoundsCenter[1], rd.BoundsCenter[2]),
                                                 new Vector3(rd.BoundsExtents[0] * 2f, rd.BoundsExtents[1] * 2f, rd.BoundsExtents[2] * 2f));
                    smr.updateWhenOffscreen = Settings.Current.UpdateWhenOffscreen;
                    var shapes = Math.Min(rd.BlendWeights.Length, mesh.blendShapeCount);
                    for (var s = 0; s < shapes; s++) if (rd.BlendWeights[s] != 0f) smr.SetBlendShapeWeight(s, rd.BlendWeights[s]);
                    r = smr;
                }
                else
                {
                    var mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = mesh;
                    r = go.AddComponent<MeshRenderer>();
                }
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.lightProbeUsage = LightProbeUsage.BlendProbes;
                r.reflectionProbeUsage = ReflectionProbeUsage.Off;
                r.enabled = rd.Enabled;
                Renderers.Add(r);
                _slots.Add((r, rd.Materials));
            }
            AssignMaterials();

            // Humanoid bones: the manifest's paths first, the file's own map for any it lacks.
            var manifestMap = Assets.Manifest?.rig?.humanoidBones;
            var disagreements = 0;
            if (manifestMap != null)
                foreach (var kv in manifestMap)
                {
                    var t = FindPath(kv.Value);
                    if (t != null) Bones[kv.Key] = t;
                    else log.Add($"manifest humanoid bone {kv.Key}: path `{kv.Value}` not found in the avatar");
                }
            foreach (var h in f.Humanoid)
            {
                if (Bones.TryGetValue(h.Bone, out var existing))
                {
                    if (existing.Pointer != Nodes[h.Node].Pointer) disagreements++;
                    continue;
                }
                Bones[h.Bone] = Nodes[h.Node];
            }
            log.Add($"humanoid bones: {Bones.Count} found ({(manifestMap == null ? "the manifest has none; all from the file" : $"{manifestMap.Count} in the manifest")}, " +
                    $"{f.Humanoid.Count} in the file{(disagreements > 0 ? $", {disagreements} disagree with the manifest; the manifest's are used" : "")})");
            BuildMs = sw.Elapsed.TotalMilliseconds;
            return Renderers.Count > 0;
        }

        private Transform FindPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return Nodes[0];
            var cur = Nodes[0];
            foreach (var part in path.Split('/'))
            {
                Transform next = null;
                for (var i = 0; i < cur.childCount; i++)
                {
                    var c = cur.GetChild(i);
                    if (c.name == part) { next = c; break; }
                }
                if (next == null) return null;
                cur = next;
            }
            return cur;
        }

        private void AssignMaterials()
        {
            _materialGeneration = Assets.MaterialGeneration;
            var mats = Assets.Materials;
            foreach (var (r, slots) in _slots)
            {
                if (!Interop.Alive(r)) continue;
                var arr = new Il2CppReferenceArray<Material>(slots.Length);
                for (var i = 0; i < slots.Length; i++) arr[i] = slots[i] >= 0 ? mats[slots[i]] : null;
                r.sharedMaterials = arr;
            }
        }

        /// <summary>Picks up rebuilt materials (materials.txt or onnr changed).</summary>
        public void RefreshMaterials()
        {
            if (_materialGeneration != Assets.MaterialGeneration) AssignMaterials();
        }

        /// <summary>Puts every object of the avatar on <paramref name="layer"/>. Returns true when it changed.</summary>
        public bool SetLayer(int layer)
        {
            if (layer == Layer || layer < 0 || layer > 31) return false;
            Layer = layer;
            for (var i = 0; i < Objects.Count; i++) if (Interop.Alive(Objects[i])) Objects[i].layer = layer;
            return true;
        }

        public bool AnyVisible()
        {
            for (var i = 0; i < Renderers.Count; i++) if (Interop.Alive(Renderers[i]) && Renderers[i].isVisible) return true;
            return false;
        }

        public void Destroy()
        {
            if (Interop.Alive(Root)) { try { UnityEngine.Object.Destroy(Root); } catch { } }
        }
    }
}
