using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace AtfAvatarProbe
{
    /// <summary>
    /// Two one-off tests that decide how real avatars can be delivered. Both run once, a few
    /// seconds after the first scene with a main camera, and each writes its own log section.
    ///
    /// "Foreign bundle": loads the first UserData/AtfAvatarProbe/*.avatar, which may have been
    /// built by another Unity version, describes what came out, and unloads it.
    ///
    /// "Runtime construction": builds a skinned mesh with a blend shape and four textures in
    /// code, logging each call on its own because any of them may be missing from the game's
    /// build. The skinned quad is shown for ten seconds (next to the figure, or in front of
    /// the camera when no figure exists yet), then everything the test made is destroyed.
    /// </summary>
    public static class SelfTests
    {
        private const float DelayAfterScene = 8f;
        private const float ShowSeconds = 10f;

        private static bool _done;
        private const float CameraSettleSeconds = 5f;
        private static float _runAt = -1f;
        private static float _cameraSince = -1f;
        public static string Summary { get; private set; } = "not run yet";
        private static readonly StringBuilder SummaryBuilder = new StringBuilder();

        // What the construction test leaves for the ten-second display.
        private static Mesh _mesh;
        private static Material _material;
        private static readonly List<Texture2D> Textures = new List<Texture2D>();
        private static GameObject _shown;
        private static float _hideAt = -1f;
        private static bool _shownNextToFigure;
        private static bool _waitingForFigure;

        // A 2x2 RGBA PNG: red, green / blue, white.
        private static readonly byte[] TinyPng =
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x02,
            0x00, 0x00, 0x00, 0x02, 0x08, 0x06, 0x00, 0x00, 0x00, 0x72, 0xB6, 0x0D, 0x24, 0x00, 0x00, 0x00, 0x12, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0xF8, 0xCF, 0xC0, 0xF0, 0x1F, 0x0C, 0x81, 0x34, 0x18, 0x00, 0x00, 0x49, 0xC8, 0x09, 0xF7, 0xF9,
            0xAB, 0xB6, 0x0D, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
        };

        /// <summary>Called on every scene load; the tests are scheduled once.</summary>
        public static void OnScene(float now)
        {
            if (_done || _runAt > 0f) return;
            _runAt = now + DelayAfterScene;
        }

        public static void Tick(float now)
        {
            if (!_done && _runAt > 0f && now >= _runAt)
            {
                // Wait for a main camera, then give its scene a few seconds to settle.
                if (!Interop.Alive(CameraWatch.Main)) { _cameraSince = -1f; _runAt = now + 1f; return; }
                if (_cameraSince < 0f) _cameraSince = now;
                if (now - _cameraSince < CameraSettleSeconds) return;
                // After the first shader audit, so the test material uses the shader it picked.
                if (!ShaderAudit.FirstRunDone && now - _cameraSince < 120f) return;
                _done = true;
                if (!Settings.Current.SelfTests)
                {
                    Summary = "skipped (self_tests = off)";
                    ProbeLog.Line($"- {ProbeLog.Stamp} self-tests skipped: self_tests = off");
                    return;
                }
                if (!Settings.Current.BundleTest)
                {
                    Note("foreign bundle: not run (bundle_test = off)");
                    ProbeLog.Line($"- {ProbeLog.Stamp} foreign-bundle test not run: bundle_test = off. A refused bundle makes Unity log an error, which the game may upload.");
                }
                else
                {
                    try { ForeignBundle(); }
                    catch (Exception e) { Note($"foreign bundle: stopped by {e.GetType().Name}: {e.Message}"); ProbeLog.Fail("foreign bundle test", e); }
                }
                try { RuntimeConstruction(now); }
                catch (Exception e) { Note($"runtime construction: stopped by {e.GetType().Name}: {e.Message}"); ProbeLog.Fail("runtime construction test", e); Cleanup(); }
                Summary = SummaryBuilder.ToString();
            }

            try { TickDisplay(now); }
            catch (Exception e) { ProbeLog.Fail("runtime construction display", e); Cleanup(); }
        }

        private static void Note(string line)
        {
            SummaryBuilder.AppendLine("- " + line);
            Summary = SummaryBuilder.ToString();
        }

        // ---------------------------------------------------------------- foreign bundle

        private static void ForeignBundle()
        {
            ProbeLog.Section("Self-test: foreign bundle");
            string[] files;
            try { files = Directory.GetFiles(ProbeLog.OutputDir, "*.avatar"); }
            catch (Exception e) { ProbeLog.Line($"- listing *.avatar failed: {e.GetType().Name}: {e.Message}"); Note("foreign bundle: could not list *.avatar"); return; }
            if (files.Length == 0)
            {
                ProbeLog.Line($"- no *.avatar file in `{ProbeLog.OutputDir}`, so nothing to load");
                Note("foreign bundle: no *.avatar file, not run");
                return;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            var path = files[0];
            ProbeLog.Line($"- file: `{Path.GetFileName(path)}`, {new FileInfo(path).Length} bytes ({files.Length} *.avatar files, the first by name is used)");
            ProbeLog.Line($"- header: {Header(path)}");
            ProbeLog.Line($"- this player: Unity {Application.unityVersion}");

            Il2CppAssetBundle bundle = null;
            try
            {
                ProbeLog.Line($"- {ProbeLog.Stamp} calling Il2CppAssetBundleManager.LoadFromFile. Unity may write its own error line to its log if it refuses the file.");
                ProbeLog.FlushNow();
                bundle = Il2CppAssetBundleManager.LoadFromFile(path);
            }
            catch (Exception e)
            {
                ProbeLog.Line($"- LoadFromFile threw {e.GetType().Name}: {e.Message}");
                Note($"foreign bundle: LoadFromFile threw {e.GetType().Name}");
                return;
            }
            if (bundle == null)
            {
                ProbeLog.Line("- LoadFromFile returned null: the player refused the bundle");
                Note("foreign bundle: REFUSED (LoadFromFile returned null)");
                return;
            }
            ProbeLog.Line("- LoadFromFile returned a bundle object");

            var outcome = "loaded";
            try
            {
                string[] names = null;
                try
                {
                    var raw = bundle.GetAllAssetNames();
                    if (raw != null) { names = new string[raw.Length]; for (var i = 0; i < raw.Length; i++) names[i] = raw[i]; }
                    ProbeLog.Line($"- GetAllAssetNames: {(names == null ? "null" : names.Length + " names")}");
                    if (names != null) for (var i = 0; i < names.Length && i < 60; i++) ProbeLog.Line($"  - `{names[i]}`");
                }
                catch (Exception e) { ProbeLog.Line($"- GetAllAssetNames threw {e.GetType().Name}: {e.Message}"); }

                GameObject prefab = null;
                string prefabName = null;
                if (names != null)
                {
                    // Prefabs first, then anything else that loads as a GameObject.
                    for (var pass = 0; pass < 2 && prefab == null; pass++)
                        for (var i = 0; i < names.Length && prefab == null; i++)
                        {
                            var isPrefab = names[i].EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
                            if (isPrefab != (pass == 0)) continue;
                            try
                            {
                                var go = bundle.LoadAsset<GameObject>(names[i]);
                                if (Interop.Alive(go)) { prefab = go; prefabName = names[i]; }
                            }
                            catch (Exception e) { ProbeLog.Line($"- LoadAsset<GameObject>(`{names[i]}`) threw {e.GetType().Name}: {e.Message}"); }
                        }
                }

                if (prefab == null)
                {
                    ProbeLog.Line("- no asset loaded as a GameObject");
                    outcome = "loaded, but no GameObject asset came back";
                }
                else
                {
                    ProbeLog.Line($"- first GameObject asset: `{prefabName}` loaded");
                    outcome = DescribeInstance(prefab);
                }
            }
            finally
            {
                try { bundle.Unload(true); ProbeLog.Line("- bundle unloaded with Unload(true)"); }
                catch (Exception e) { ProbeLog.Line($"- Unload(true) threw {e.GetType().Name}: {e.Message}"); }
            }
            Note($"foreign bundle: {outcome}");
        }

        private static string Header(string path)
        {
            try
            {
                var buf = new byte[96];
                int n;
                using (var fs = File.OpenRead(path)) n = fs.Read(buf, 0, buf.Length);
                var parts = new List<string>();
                var pos = 0;
                string signature = ReadCString(buf, n, ref pos);
                if (pos + 4 > n) return $"signature `{signature}`";
                var format = (buf[pos] << 24) | (buf[pos + 1] << 16) | (buf[pos + 2] << 8) | buf[pos + 3];
                pos += 4;
                var player = ReadCString(buf, n, ref pos);
                var engine = ReadCString(buf, n, ref pos);
                return $"signature `{signature}`, format version {format}, player version `{player}`, built by Unity `{engine}`";
            }
            catch (Exception e) { return $"unreadable ({e.GetType().Name})"; }
        }

        private static string ReadCString(byte[] buf, int n, ref int pos)
        {
            var start = pos;
            while (pos < n && buf[pos] != 0) pos++;
            var s = Encoding.ASCII.GetString(buf, start, pos - start);
            pos++;
            return s;
        }

        /// <summary>Instantiates under an inactive parent far below the floor, reads, destroys.</summary>
        private static string DescribeInstance(GameObject prefab)
        {
            GameObject holder = null;
            try
            {
                holder = new GameObject("AtfAvatarProbe bundle test holder");
                holder.SetActive(false);
                holder.transform.position = new Vector3(0f, -5000f, 0f);

                GameObject instance;
                try { instance = UnityEngine.Object.Instantiate(prefab, holder.transform); }
                catch (Exception e) { ProbeLog.Line($"- Instantiate threw {e.GetType().Name}: {e.Message}"); return "loaded, but Instantiate threw"; }
                if (!Interop.Alive(instance)) { ProbeLog.Line("- Instantiate returned null"); return "loaded, but Instantiate returned null"; }
                ProbeLog.Line("- instantiated (inactive, under a holder 5 km below the floor)");

                var transforms = instance.GetComponentsInChildren<Transform>(true);
                var smrs = instance.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var mrs = instance.GetComponentsInChildren<MeshRenderer>(true);
                ProbeLog.Line($"- Transforms {transforms.Length}, SkinnedMeshRenderers {smrs.Length}, MeshRenderers {mrs.Length}");

                var emptyMeshes = 0;
                var meshes = 0;
                var unsupported = 0;
                var materials = new HashSet<int>();
                for (var i = 0; i < smrs.Length; i++)
                {
                    var r = smrs[i];
                    if (!Interop.Alive(r)) continue;
                    ProbeLog.Line($"- SkinnedMeshRenderer `{Interop.Name(r)}`: bones {(r.bones == null ? 0 : r.bones.Length)}, rootBone `{Interop.Name(r.rootBone)}`");
                    meshes++;
                    if (!DescribeMesh(r.sharedMesh)) emptyMeshes++;
                    unsupported += DescribeMaterials(r.sharedMaterials, materials);
                }
                for (var i = 0; i < mrs.Length; i++)
                {
                    var r = mrs[i];
                    if (!Interop.Alive(r)) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    ProbeLog.Line($"- MeshRenderer `{Interop.Name(r)}`");
                    meshes++;
                    if (!DescribeMesh(Interop.Alive(mf) ? mf.sharedMesh : null)) emptyMeshes++;
                    unsupported += DescribeMaterials(r.sharedMaterials, materials);
                }

                var result = $"loaded and instantiated; {meshes} meshes ({emptyMeshes} empty or missing), {materials.Count} materials ({unsupported} with an unsupported shader)";
                ProbeLog.Line($"- result: {result}");
                return result;
            }
            finally
            {
                if (Interop.Alive(holder)) UnityEngine.Object.Destroy(holder);
            }
        }

        private static bool DescribeMesh(Mesh m)
        {
            if (!Interop.Alive(m)) { ProbeLog.Line("  - mesh: none"); return false; }
            try
            {
                var bindposes = m.bindposes;
                ProbeLog.Line($"  - mesh `{m.name}`: vertexCount {m.vertexCount}, subMeshCount {m.subMeshCount}, blendShapeCount {m.blendShapeCount}, " +
                              $"bindposes {(bindposes == null ? 0 : bindposes.Length)}, isReadable {m.isReadable}, bounds size {Interop.Vec(m.bounds.size)}");
                return m.vertexCount > 0;
            }
            catch (Exception e) { ProbeLog.Line($"  - mesh `{Interop.Name(m)}`: reading threw {e.GetType().Name}: {e.Message}"); return false; }
        }

        private static int DescribeMaterials(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Material> mats, HashSet<int> seen)
        {
            var unsupported = 0;
            if (mats == null) return 0;
            for (var i = 0; i < mats.Length; i++)
            {
                var mat = mats[i];
                if (!Interop.Alive(mat)) { ProbeLog.Line("  - material: none"); continue; }
                if (!seen.Add(mat.GetInstanceID())) continue;
                try
                {
                    var sh = mat.shader;
                    var supported = Interop.Alive(sh) && sh.isSupported;
                    if (!supported) unsupported++;
                    ProbeLog.Line($"  - material `{mat.name}`: shader `{(Interop.Alive(sh) ? sh.name : "none")}`, isSupported {supported}");
                    var props = mat.GetTexturePropertyNames();
                    for (var p = 0; props != null && p < props.Length; p++)
                    {
                        var tex = mat.GetTexture(props[p]);
                        if (!Interop.Alive(tex)) continue;
                        var t2 = tex.TryCast<Texture2D>();
                        ProbeLog.Line($"    - {props[p]}: `{tex.name}` {tex.width}x{tex.height}" +
                                      $"{(t2 != null ? $", format {t2.format}, mipmaps {t2.mipmapCount}" : $", {Il2CppTypeName(tex)}")}");
                    }
                }
                catch (Exception e) { ProbeLog.Line($"  - material `{Interop.Name(mat)}`: reading threw {e.GetType().Name}: {e.Message}"); }
            }
            return unsupported;
        }

        private static string Il2CppTypeName(UnityEngine.Object o)
        {
            try { return o.GetIl2CppType().FullName; } catch { return "unknown type"; }
        }

        // ---------------------------------------------------------------- runtime construction

        private static void RuntimeConstruction(float now)
        {
            ProbeLog.Section("Self-test: runtime construction");
            var failed = 0;
            var steps = 0;

            bool Step(string name, Func<string> action)
            {
                steps++;
                try
                {
                    var detail = action();
                    ProbeLog.Line($"- {name}: ok{(string.IsNullOrEmpty(detail) ? "" : " (" + detail + ")")}");
                    return true;
                }
                catch (Exception e)
                {
                    failed++;
                    ProbeLog.Line($"- {name}: FAILED, {e.GetType().Name}: {e.Message}");
                    return false;
                }
            }

            // Two quads stacked, both sides, the same layout as the figure's flag.
            const float w = 0.2f, h = 0.4f;
            var verts = new Vector3[12];
            var normals = new Vector3[12];
            var uvs = new Vector2[12];
            var deltas = new Vector3[12];
            var weights = new BoneWeight[12];
            for (var side = 0; side < 2; side++)
                for (var row = 0; row < 3; row++)
                    for (var col = 0; col < 2; col++)
                    {
                        var i = side * 6 + row * 2 + col;
                        verts[i] = new Vector3(col * w, row * h * 0.5f, 0f);
                        normals[i] = side == 0 ? Vector3.back : Vector3.forward;
                        uvs[i] = new Vector2(col, row * 0.5f);
                        deltas[i] = row == 2 ? new Vector3(0f, 0f, -0.2f) : Vector3.zero;   // the blend shape bends the top edge forward
                        var bw = new BoneWeight();
                        if (row == 0) { bw.boneIndex0 = 0; bw.weight0 = 1f; }
                        else if (row == 2) { bw.boneIndex0 = 1; bw.weight0 = 1f; }
                        else { bw.boneIndex0 = 0; bw.weight0 = 0.5f; bw.boneIndex1 = 1; bw.weight1 = 0.5f; }
                        weights[i] = bw;
                    }
            var tris = new List<int>();
            for (var row = 0; row < 2; row++)
            {
                int a = row * 2, b = a + 1, c = a + 2, d = a + 3;
                tris.AddRange(new[] { a, c, b, b, c, d });
                tris.AddRange(new[] { 6 + a, 6 + b, 6 + c, 6 + b, 6 + d, 6 + c });
            }

            var meshOk = Step("new Mesh()", () => { _mesh = new Mesh { name = "AtfAvatarProbe self-test mesh" }; return null; });
            if (meshOk)
            {
                Step("Mesh.SetVertices", () => { _mesh.SetVertices(verts); return null; });
                Step("Mesh.SetNormals", () => { _mesh.SetNormals(normals); return null; });
                Step("Mesh.SetUVs(0)", () => { _mesh.SetUVs(0, uvs); return null; });
                Step("Mesh.SetTriangles", () => { _mesh.SetTriangles(tris.ToArray(), 0); return null; });
                Step("Mesh.boneWeights", () => { _mesh.boneWeights = weights; return null; });
                Step("Mesh.bindposes", () => { _mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.Translate(new Vector3(0f, -h * 0.5f, 0f)) }; return null; });
                Step("Mesh.AddBlendShapeFrame", () => { _mesh.AddBlendShapeFrame("bend", 100f, deltas, null, null); return null; });
                Step("Mesh.RecalculateBounds", () => { _mesh.RecalculateBounds(); return $"bounds size {Interop.Vec(_mesh.bounds.size)}"; });
                Step("read back", () =>
                    $"vertexCount {_mesh.vertexCount} (expected 12), blendShapeCount {_mesh.blendShapeCount} (expected 1), " +
                    $"GetBlendShapeName(0) `{(_mesh.blendShapeCount > 0 ? _mesh.GetBlendShapeName(0) : "-")}`, bindposes {_mesh.bindposes.Length} (expected 2)");
            }

            // Textures.
            Step("SystemInfo.SupportsTextureFormat", () =>
                $"RGBA32 {SystemInfo.SupportsTextureFormat(TextureFormat.RGBA32)}, DXT5 {SystemInfo.SupportsTextureFormat(TextureFormat.DXT5)}, " +
                $"BC7 {SystemInfo.SupportsTextureFormat(TextureFormat.BC7)}");

            Texture2D checker = null;
            Step("Texture2D RGBA32 4x4 through LoadRawTextureData", () =>
            {
                var t = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "AtfAvatarProbe raw RGBA32", filterMode = FilterMode.Point });
                var data = new byte[4 * 4 * 4];
                for (var y = 0; y < 4; y++)
                    for (var x = 0; x < 4; x++)
                    {
                        var o = (y * 4 + x) * 4;
                        var on = ((x + y) & 1) == 0;
                        data[o] = on ? (byte)255 : (byte)20;
                        data[o + 1] = on ? (byte)255 : (byte)20;
                        data[o + 2] = on ? (byte)255 : (byte)200;
                        data[o + 3] = 255;
                    }
                t.LoadRawTextureData(data);
                t.Apply(false, false);
                checker = t;
                var px = t.GetPixel(0, 0);
                return $"{t.width}x{t.height} {t.format}, pixel (0,0) = ({px.r:0.##}, {px.g:0.##}, {px.b:0.##}) expected (1, 1, 1)";
            });
            Step("Texture2D through ImageConversion.LoadImage (2x2 PNG)", () =>
            {
                var t = Track(new Texture2D(1, 1) { name = "AtfAvatarProbe PNG" });
                var ok = ImageConversion.LoadImage(t, TinyPng);
                var px = t.GetPixel(0, 0);
                return $"returned {ok}, now {t.width}x{t.height} {t.format}, pixel (0,0) = ({px.r:0.##}, {px.g:0.##}, {px.b:0.##}) expected (0, 0, 1) or (1, 0, 0) by row order";
            });
            Step("Texture2D DXT5 8x8 through LoadRawTextureData (zeroed blocks)", () => Compressed(TextureFormat.DXT5));
            Step("Texture2D BC7 8x8 through LoadRawTextureData (zeroed blocks)", () => Compressed(TextureFormat.BC7));

            // Material for the display: a copy of the figure's centre material with the checker.
            var materialOk = Step("material for the display", () =>
            {
                if (!ProbeMaterials.Ensure()) throw new InvalidOperationException("no figure shader is usable");
                _material = new Material(ProbeMaterials.Center) { name = "AtfAvatarProbe self-test material" };
                foreach (var prop in new[] { "_BaseColor", "_Color" })
                    if (_material.HasProperty(prop)) _material.SetColor(prop, Color.white);
                var set = new List<string>();
                if (checker != null)
                    foreach (var prop in new[] { "_BaseMap", "_MainTex" })
                        if (_material.HasProperty(prop)) { _material.SetTexture(prop, checker); set.Add(prop); }
                return $"shader {ProbeMaterials.ShaderName}, checker texture set on {(set.Count == 0 ? "no property" : string.Join(", ", set))}";
            });

            var renderer = meshOk && materialOk && BuildSkinned(Step);
            Note($"runtime construction: {steps - failed} of {steps} steps ok{(failed > 0 ? $", {failed} FAILED (see the section)" : "")}");

            if (renderer)
            {
                // Kept (inactive) across scene loads until it has been shown beside a figure.
                try { UnityEngine.Object.DontDestroyOnLoad(_shown); } catch (Exception e) { ProbeLog.Line($"- DontDestroyOnLoad threw {e.GetType().Name}"); }
                _waitingForFigure = true;
                Show(now, false);
            }
            else Cleanup();
        }

        private static string Compressed(TextureFormat format)
        {
            var t = Track(new Texture2D(8, 8, format, false) { name = $"AtfAvatarProbe raw {format}" });
            // Both formats use 16 bytes per 4x4 block.
            t.LoadRawTextureData(new byte[(8 / 4) * (8 / 4) * 16]);
            t.Apply(false, false);
            return $"{t.width}x{t.height} {t.format}";
        }

        private static Texture2D Track(Texture2D t)
        {
            Textures.Add(t);
            return t;
        }

        private static bool BuildSkinned(Func<string, Func<string>, bool> step)
        {
            GameObject go = null;
            Transform bone0 = null, bone1 = null;
            SkinnedMeshRenderer smr = null;
            if (!step("new GameObject with two bone Transforms", () =>
            {
                go = new GameObject("AtfAvatarProbe self-test skinned quad");
                go.SetActive(false);
                bone0 = new GameObject("self-test bone 0").transform;
                bone0.SetParent(go.transform, false);
                bone1 = new GameObject("self-test bone 1").transform;
                bone1.SetParent(bone0, false);
                bone1.localPosition = new Vector3(0f, 0.2f, 0f);
                return null;
            })) { if (Interop.Alive(go)) UnityEngine.Object.Destroy(go); return false; }

            _shown = go;
            var ok = step("AddComponent<SkinnedMeshRenderer>", () => { smr = go.AddComponent<SkinnedMeshRenderer>(); ProbeMaterials.Prepare(smr); smr.updateWhenOffscreen = true; return null; });
            ok &= ok && step("SkinnedMeshRenderer.bones", () => { smr.bones = new[] { bone0, bone1 }; return $"read back {smr.bones.Length}"; });
            ok &= ok && step("SkinnedMeshRenderer.rootBone", () => { smr.rootBone = bone0; return null; });
            ok &= ok && step("SkinnedMeshRenderer.sharedMesh", () => { smr.sharedMesh = _mesh; smr.sharedMaterial = _material; return null; });
            ok &= ok && step("SetBlendShapeWeight(0, 50) / GetBlendShapeWeight(0)", () => { smr.SetBlendShapeWeight(0, 50f); return $"read back {smr.GetBlendShapeWeight(0):0.##} (expected 50)"; });
            return ok;
        }

        /// <summary>Shows the skinned quad for ten seconds, next to a figure when one is shown.</summary>
        private static void Show(float now, bool nextToFigure)
        {
            if (!Interop.Alive(_shown)) return;
            _shownNextToFigure = nextToFigure;
            _hideAt = now + ShowSeconds;
            Position();
            _shown.SetActive(true);
            ProbeLog.Line($"- {ProbeLog.Stamp} self-test skinned quad shown for {ShowSeconds:0} s {(nextToFigure ? "beside the figure" : "1.2 m in front of the camera")} " +
                          $"on layer {_shown.layer} ({LayerMask.LayerToName(_shown.layer)}); main camera {(Interop.Alive(CameraWatch.Main) ? CameraWatch.MaskText(CameraWatch.Main.cullingMask) : "none")}");
        }

        private static void Position()
        {
            var t = _shown.transform;
            Figure fig = _shownNextToFigure ? Bodies.LocalFigure ?? AnyShownFigure() : null;
            int layer;
            if (fig != null && fig.Shown)
            {
                layer = fig.Layer;
                var body = fig.Owner.Tr;
                t.SetPositionAndRotation(fig.LastHead + body.right * 0.35f - Vector3.up * 0.2f, Quaternion.Euler(0f, body.eulerAngles.y, 0f));
            }
            else
            {
                var cam = CameraWatch.Main;
                if (!Interop.Alive(cam)) return;
                var ct = cam.transform;
                var flat = Vector3.ProjectOnPlane(ct.forward, Vector3.up);
                if (flat.sqrMagnitude < 1e-4f) flat = Vector3.forward;
                flat.Normalize();
                // Its front faces -z, so turn it to face the camera.
                t.SetPositionAndRotation(ct.position + flat * 1.2f - Vector3.up * 0.2f, Quaternion.LookRotation(flat, Vector3.up));
                layer = LowestLayer(cam.cullingMask);
            }
            SetLayer(t, layer);
            var smrBone1 = t.childCount > 0 && t.GetChild(0).childCount > 0 ? t.GetChild(0).GetChild(0) : null;
            if (smrBone1 != null) smrBone1.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(Time.time * Mathf.PI) * 40f);
        }

        private static Figure AnyShownFigure()
        {
            for (var i = 0; i < Bodies.List.Count; i++)
                if (Bodies.List[i].Figure != null && Bodies.List[i].Figure.Shown) return Bodies.List[i].Figure;
            return null;
        }

        private static int LowestLayer(int mask)
        {
            for (var i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) return i;
            return 0;
        }

        private static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (var i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }

        private static void TickDisplay(float now)
        {
            if (_hideAt > 0f && Interop.Alive(_shown))
            {
                if (now < _hideAt) { Position(); return; }
                var visible = false;
                try { visible = _shown.GetComponent<SkinnedMeshRenderer>().isVisible; } catch { }
                _shown.SetActive(false);
                _hideAt = -1f;
                ProbeLog.Line($"- {ProbeLog.Stamp} self-test skinned quad hidden again; a camera drew it in its last frame: {visible}");
                Note($"skinned quad {(_shownNextToFigure ? "beside the figure" : "in front of the camera")}: drawn by a camera in its last frame = {visible}");
                if (_shownNextToFigure) { _waitingForFigure = false; Cleanup(); }
                return;
            }

            // A second showing, beside the first figure that appears.
            if (_waitingForFigure && _hideAt < 0f && Interop.Alive(_shown) && (Bodies.LocalFigure?.Shown == true || AnyShownFigure() != null))
                Show(now, true);
        }

        /// <summary>Destroys everything the construction test made. Called also on quit.</summary>
        public static void Cleanup()
        {
            _waitingForFigure = false;
            _hideAt = -1f;
            if (Interop.Alive(_shown)) { try { UnityEngine.Object.Destroy(_shown); } catch { } }
            _shown = null;
            if (Interop.Alive(_material)) { try { UnityEngine.Object.Destroy(_material); } catch { } }
            _material = null;
            if (Interop.Alive(_mesh)) { try { UnityEngine.Object.Destroy(_mesh); } catch { } }
            _mesh = null;
            for (var i = 0; i < Textures.Count; i++)
                if (Interop.Alive(Textures[i])) { try { UnityEngine.Object.Destroy(Textures[i]); } catch { } }
            Textures.Clear();
        }
    }
}
