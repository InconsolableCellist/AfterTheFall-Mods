using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace AtfAvatarProbe
{
    public enum AuditResult { NotRun, Textured, TexturedWrongTint, Tinted, OtherColour, Pink, Black, Nothing, Failed }

    /// <summary>One shader's audit: the result per renderer type and where its inputs go.</summary>
    public sealed class AuditEntry
    {
        public string Name;
        public Shader Shader;
        public AuditResult Mesh = AuditResult.NotRun, Skinned = AuditResult.NotRun;
        public string MeshDetail = "", SkinnedDetail = "";
        public bool NeedsArray;
        public readonly List<string> BaseTextureProperties = new List<string>();
        public readonly List<string> TintProperties = new List<string>();
        public string Mapping = "";
        public string TestedAt;

        public bool Passed => Mesh == AuditResult.Textured && Skinned == AuditResult.Textured;
        public bool ColourOnly => !Passed && IsColour(Mesh) && IsColour(Skinned);
        private static bool IsColour(AuditResult r) => r == AuditResult.Textured || r == AuditResult.Tinted;
    }

    /// <summary>
    /// Measures which loaded shaders really draw. Each candidate gets a material with a checker
    /// texture and an orange tint, on a quad drawn once by a MeshRenderer and once by a
    /// SkinnedMeshRenderer with one bone. A camera the mod creates (disabled, rendering on
    /// demand into a 32x32 RenderTexture, culling one layer no game camera draws, 5 km below
    /// the floor) renders it, and the pixels are read back and classified.
    ///
    /// <c>isSupported</c> is not enough: URP Lit reported isSupported=True with one pass and
    /// drew as the pink error shader in 0.1.0.
    ///
    /// One shader is tested every third frame, so a run is spread over a few seconds. The
    /// audit runs a few seconds after each scene settles and tests only shaders not tested
    /// before. Everything it creates is destroyed when the run ends.
    /// </summary>
    public static class ShaderAudit
    {
        private const int Size = 32;
        private const int FramesPerShader = 3;
        private const float MaxRunSeconds = 90f;
        private const float DelayAfterScene = 8f;
        private const float CameraSettleSeconds = 5f;
        private static readonly Vector3 RigPosition = new Vector3(0f, -5000f, 0f);
        private static readonly Color Background = new Color(0f, 0.5f, 0f, 1f);
        public static readonly Color AuditTint = new Color(1f, 0.6f, 0.2f, 1f);

        // The preference order for the figure, then everything else that passed by name.
        public static readonly string[] Preference =
        {
            "Universal Render Pipeline/Lit",
            "Universal Render Pipeline/Simple Lit",
            "Vertigo/PBR/Simple",
            "Vertigo/PBR/Base",
            "Vertigo/Character/Skin",
            "Vertigo/Character/Clothing",
            "Universal Render Pipeline/Unlit",
            "Vertigo/Unlit/Base",
            "Vertigo/Unlit/Color",
            "Standard",
            "Sprites/Default",
            "UI/Default",
        };

        private static readonly string[] Prefixes =
        {
            "Vertigo/PBR/", "Vertigo/Character/", "Vertigo/Unlit/", "Vertigo/SimpleLit/", "Universal Render Pipeline/", "Unlit/",
        };

        public static readonly List<AuditEntry> Entries = new List<AuditEntry>();
        private static readonly Dictionary<string, AuditEntry> ByName = new Dictionary<string, AuditEntry>();
        private static readonly Queue<AuditEntry> Pending = new Queue<AuditEntry>();
        public static readonly List<string> Runs = new List<string>();

        public static bool FirstRunDone { get; private set; }
        public static bool Running { get; private set; }
        /// <summary>null until the first render: whether Camera.Render into a RenderTexture works.</summary>
        public static bool? RenderWorks { get; private set; }
        public static string RenderNote { get; private set; } = "not tried yet";
        public static int CameraId { get; private set; }

        private static float _runAt = -1f;
        private static float _cameraSince = -1f;
        private static float _runStarted;
        private static int _nextFrame;
        private static int _runTested;
        private static string _runScene;

        // The rig, alive only while a run is going.
        private static GameObject _root;
        private static Camera _cam;
        private static RenderTexture _rt;
        private static Texture2D _read;
        private static Texture2D _checker;
        private static Mesh _quad, _skinQuad;
        private static MeshRenderer _meshRenderer;
        private static SkinnedMeshRenderer _skinRenderer;
        private static int _layer = -1;

        public static void OnScene(float now, string scene)
        {
            _runAt = now + DelayAfterScene;
            _cameraSince = -1f;
            _runScene = scene;
        }

        public static void Tick(float now)
        {
            if (Running) { Step(now); return; }
            if (_runAt < 0f || now < _runAt) return;
            if (!Interop.Alive(CameraWatch.Main)) { _cameraSince = -1f; _runAt = now + 1f; return; }
            if (_cameraSince < 0f) _cameraSince = now;
            if (now - _cameraSince < CameraSettleSeconds) return;
            _runAt = -1f;
            try { Start(now); }
            catch (Exception e) { ProbeLog.Fail("starting the shader audit", e); Finish("starting it threw"); }
        }

        public static bool Wanted(string n)
        {
            if (string.IsNullOrEmpty(n) || n.StartsWith("Hidden/", StringComparison.Ordinal)) return false;
            if (n.Contains("Particle") || n.Contains("VFX")) return false;
            if (n == "UI/Default") return true;
            if (n.Contains("UI")) return false;
            if (n == "Standard" || n == "Sprites/Default") return true;
            for (var i = 0; i < Prefixes.Length; i++) if (n.StartsWith(Prefixes[i], StringComparison.Ordinal)) return true;
            return false;
        }

        private static void Start(float now)
        {
            var all = Resources.FindObjectsOfTypeAll<Shader>();
            var fresh = new List<AuditEntry>();
            var loaded = all == null ? 0 : all.Length;
            for (var i = 0; i < loaded; i++)
            {
                var sh = all[i];
                if (!Interop.Alive(sh)) continue;
                var name = sh.name;
                if (!Wanted(name) || ByName.ContainsKey(name)) continue;
                var e = new AuditEntry { Name = name, Shader = sh };
                ByName[name] = e;
                fresh.Add(e);
            }
            fresh.Sort((a, b) => Rank(a.Name).CompareTo(Rank(b.Name)));

            ProbeLog.Section($"Shader audit in scene `{_runScene}`");
            ProbeLog.Line($"- {ProbeLog.Stamp} {loaded} shaders loaded, {fresh.Count} new candidates to test (already tested: {Entries.Count})");
            if (fresh.Count == 0)
            {
                Runs.Add($"{DateTime.Now:HH:mm:ss} scene `{_runScene}`: no new candidates among {loaded} loaded shaders");
                FirstRunDone = true;
                return;
            }

            for (var i = 0; i < fresh.Count; i++) { Entries.Add(fresh[i]); Pending.Enqueue(fresh[i]); }
            _runStarted = now;
            _runTested = 0;
            Running = true;
            _nextFrame = Time.frameCount + 1;

            if (RenderWorks != false && !BuildRig())
            {
                RenderWorks = false;
                RenderNote = "the offscreen camera could not be built (see the failure above)";
            }
        }

        private static int Rank(string name)
        {
            for (var i = 0; i < Preference.Length; i++) if (Preference[i] == name) return i;
            return Preference.Length;
        }

        /// <summary>Preference order first, then by name.</summary>
        public static int Compare(AuditEntry a, AuditEntry b)
        {
            var r = Rank(a.Name).CompareTo(Rank(b.Name));
            return r != 0 ? r : string.CompareOrdinal(a.Name, b.Name);
        }

        private static bool BuildRig()
        {
            try
            {
                _layer = ChooseLayer();
                _root = new GameObject("AtfAvatarProbe shader audit");
                _root.transform.position = RigPosition;
                UnityEngine.Object.DontDestroyOnLoad(_root);   // a scene change must not end a run halfway

                _rt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "AtfAvatarProbe audit target" };
                _rt.Create();
                _read = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true) { name = "AtfAvatarProbe audit readback" };

                var camGo = new GameObject("AtfAvatarProbe audit camera");
                camGo.transform.SetParent(_root.transform, false);
                _cam = camGo.AddComponent<Camera>();
                _cam.enabled = false;
                CameraId = _cam.GetInstanceID();
                _cam.orthographic = true;
                _cam.orthographicSize = 0.25f;
                _cam.nearClipPlane = 0.05f;
                _cam.farClipPlane = 5f;
                _cam.clearFlags = CameraClearFlags.SolidColor;
                _cam.backgroundColor = Background;
                _cam.cullingMask = 1 << _layer;
                _cam.stereoTargetEye = StereoTargetEyeMask.None;
                _cam.allowHDR = false;
                _cam.allowMSAA = false;
                _cam.useOcclusionCulling = false;
                _cam.depth = -100f;
                _cam.targetTexture = _rt;

                _checker = MakeChecker();
                _quad = MakeQuad(false);
                _skinQuad = MakeQuad(true);

                var meshGo = new GameObject("AtfAvatarProbe audit quad (MeshRenderer)");
                meshGo.layer = _layer;
                meshGo.transform.SetParent(_root.transform, false);
                meshGo.transform.localPosition = new Vector3(0f, 0f, 1f);
                meshGo.AddComponent<MeshFilter>().sharedMesh = _quad;
                _meshRenderer = meshGo.AddComponent<MeshRenderer>();
                ProbeMaterials.Prepare(_meshRenderer);
                _meshRenderer.enabled = false;

                var skinGo = new GameObject("AtfAvatarProbe audit quad (SkinnedMeshRenderer)");
                skinGo.layer = _layer;
                skinGo.transform.SetParent(_root.transform, false);
                skinGo.transform.localPosition = new Vector3(0f, 0f, 1f);
                var bone = new GameObject("audit bone").transform;
                bone.SetParent(skinGo.transform, false);
                _skinRenderer = skinGo.AddComponent<SkinnedMeshRenderer>();
                ProbeMaterials.Prepare(_skinRenderer);
                _skinRenderer.bones = new[] { bone };
                _skinRenderer.rootBone = bone;
                _skinRenderer.sharedMesh = _skinQuad;
                _skinRenderer.updateWhenOffscreen = true;
                _skinRenderer.enabled = false;

                ProbeLog.Line($"- {ProbeLog.Stamp} audit camera built: {Size}x{Size} linear RenderTexture, orthographic, cullingMask {CameraWatch.MaskText(1 << _layer)}, " +
                              $"at {Interop.Vec(RigPosition)}; the quads are enabled only for the instant of each render");
                return true;
            }
            catch (Exception e)
            {
                ProbeLog.Fail("building the audit camera", e);
                DestroyRig();
                return false;
            }
        }

        /// <summary>The highest layer that no game camera seen so far draws (cameras that draw every layer are ignored).</summary>
        private static int ChooseLayer()
        {
            var used = CameraWatch.UnionOfMasks();
            for (var i = 31; i >= 0; i--)
                if ((used & (1 << i)) == 0) return i;
            return 31;
        }

        private static Texture2D MakeChecker()
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false, false) { name = "AtfAvatarProbe audit checker", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var data = new byte[64];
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
            return t;
        }

        /// <summary>A 0.3 m quad facing -z, the camera's way. Skinned: every vertex on bone 0.</summary>
        public static Mesh MakeQuad(bool skinned, float width = 0.3f, float height = 0.3f)
        {
            var m = new Mesh { name = skinned ? "AtfAvatarProbe skinned quad" : "AtfAvatarProbe quad" };
            var hw = width * 0.5f;
            var hh = height * 0.5f;
            m.vertices = new[] { new Vector3(-hw, -hh, 0f), new Vector3(hw, -hh, 0f), new Vector3(-hw, hh, 0f), new Vector3(hw, hh, 0f) };
            m.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            m.tangents = new[] { new Vector4(1f, 0f, 0f, -1f), new Vector4(1f, 0f, 0f, -1f), new Vector4(1f, 0f, 0f, -1f), new Vector4(1f, 0f, 0f, -1f) };
            m.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
            m.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            m.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            if (skinned)
            {
                var w = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                m.boneWeights = new[] { w, w, w, w };
                m.bindposes = new[] { Matrix4x4.identity };
            }
            m.RecalculateBounds();
            return m;
        }

        private static void Step(float now)
        {
            if (Time.frameCount < _nextFrame) return;
            _nextFrame = Time.frameCount + FramesPerShader;

            if (now - _runStarted > MaxRunSeconds && Pending.Count > 0)
            {
                ProbeLog.Line($"- {ProbeLog.Stamp} audit stopped after {MaxRunSeconds:0} s; {Pending.Count} shaders left untested this run (they are tried in the next scene)");
                while (Pending.Count > 0) { var e = Pending.Dequeue(); Entries.Remove(e); ByName.Remove(e.Name); }
            }
            if (Pending.Count == 0) { Finish(null); return; }

            var entry = Pending.Dequeue();
            _runTested++;
            try { TestOne(entry); }
            catch (Exception e)
            {
                entry.Mesh = entry.Mesh == AuditResult.NotRun ? AuditResult.Failed : entry.Mesh;
                entry.Skinned = entry.Skinned == AuditResult.NotRun ? AuditResult.Failed : entry.Skinned;
                ProbeLog.Line($"- `{entry.Name}`: the test threw {e.GetType().Name}: {e.Message}");
            }
        }

        private static void TestOne(AuditEntry entry)
        {
            entry.TestedAt = DateTime.Now.ToString("HH:mm:ss");
            var sh = entry.Shader;
            if (!Interop.Alive(sh)) { entry.Mesh = entry.Skinned = AuditResult.Failed; ProbeLog.Line($"- `{entry.Name}`: the shader was unloaded before its turn"); return; }

            DescribeProperties(entry);

            var supported = false;
            try { supported = sh.isSupported; } catch { }
            ProbeLog.Line($"- `{entry.Name}`: isSupported {supported}, passCount {sh.passCount}, renderQueue {sh.renderQueue}");

            Material mat = null;
            try
            {
                mat = MakeMaterial(entry, sh, _checker, AuditTint);
                if (RenderWorks == false)
                {
                    entry.Mesh = entry.Skinned = AuditResult.NotRun;
                    entry.MeshDetail = entry.SkinnedDetail = "not measured: offscreen rendering does not work";
                    return;
                }
                try { entry.Mesh = Measure(_meshRenderer, mat, out entry.MeshDetail); }
                catch (Exception e) when (RenderWorks == null)
                {
                    RenderWorks = false;
                    RenderNote = $"Camera.Render into a RenderTexture does NOT work under this URP setup: rendering threw {e.GetType().Name}: {e.Message}. Shaders are shown to you in a gallery instead.";
                    ProbeLog.Headline($"{ProbeLog.Stamp} {RenderNote}");
                }
                if (RenderWorks == false) { entry.Mesh = AuditResult.NotRun; entry.MeshDetail = "not measured: offscreen rendering does not work"; return; }
                entry.Skinned = Measure(_skinRenderer, mat, out entry.SkinnedDetail);
                ProbeLog.Line($"  - MeshRenderer: {Describe(entry.Mesh)}; {entry.MeshDetail}");
                ProbeLog.Line($"  - SkinnedMeshRenderer: {Describe(entry.Skinned)}; {entry.SkinnedDetail}");
            }
            finally
            {
                if (Interop.Alive(mat)) UnityEngine.Object.Destroy(mat);
            }
        }

        /// <summary>
        /// Makes a material for a shader and sets the texture and tint on every property whose
        /// name suggests base colour. Records which properties took them.
        /// </summary>
        public static Material MakeMaterial(AuditEntry entry, Shader sh, Texture2D texture, Color tint)
        {
            var mat = new Material(sh) { name = $"AtfAvatarProbe audit {entry.Name}" };
            var record = entry.BaseTextureProperties.Count == 0 && entry.TintProperties.Count == 0;
            var count = sh.GetPropertyCount();
            for (var i = 0; i < count; i++)
            {
                var name = sh.GetPropertyName(i);
                var type = sh.GetPropertyType(i);
                if (type == ShaderPropertyType.Texture && IsBaseTextureName(name))
                {
                    var dim = sh.GetPropertyTextureDimension(i);
                    if (dim == TextureDimension.Tex2D)
                    {
                        mat.SetTexture(name, texture);
                        if (record) entry.BaseTextureProperties.Add(name);
                    }
                    else if (dim == TextureDimension.Tex2DArray && record) entry.NeedsArray = true;
                }
                else if (type == ShaderPropertyType.Color && IsTintName(name))
                {
                    mat.SetColor(name, tint);
                    if (record) entry.TintProperties.Add(name);
                }
            }
            return mat;
        }

        private static bool IsBaseTextureName(string n)
        {
            if (n == "_BaseMap" || n == "_MainTex" || n == "_Albedo" || n == "_AlbedoMap") return true;
            return n.IndexOf("Albedo", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("BaseColor", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsTintName(string n)
        {
            if (n == "_BaseColor" || n == "_Color" || n == "_MainColor" || n == "_TintColor") return true;
            return n.IndexOf("Tint", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("BaseColor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Albedo", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Logs the property list once, and a line saying where each kind of avatar input would go.</summary>
        private static void DescribeProperties(AuditEntry entry)
        {
            var sh = entry.Shader;
            var count = sh.GetPropertyCount();
            var normal = new List<string>();
            var emission = new List<string>();
            var cutoff = new List<string>();
            var cull = new List<string>();
            var blend = new List<string>();
            var baseTex = new List<string>();
            var arrays = new List<string>();
            var tint = new List<string>();

            ProbeLog.Line($"- `{entry.Name}` properties ({count}):");
            ProbeLog.Line("  ```");
            for (var i = 0; i < count; i++)
            {
                var name = sh.GetPropertyName(i);
                var type = sh.GetPropertyType(i);
                var extra = "";
                if (type == ShaderPropertyType.Texture)
                {
                    var dim = sh.GetPropertyTextureDimension(i);
                    extra = $" [{dim}]";
                    if (IsBaseTextureName(name)) (dim == TextureDimension.Tex2D ? baseTex : arrays).Add(name);
                    if (Has(name, "Normal") || Has(name, "Bump")) normal.Add(name);
                    if (Has(name, "Emission") || Has(name, "Emissive")) emission.Add(name);
                }
                else
                {
                    if (type == ShaderPropertyType.Color && IsTintName(name)) tint.Add(name);
                    if (Has(name, "Emission") || Has(name, "Emissive")) emission.Add(name);
                    if (Has(name, "Cutoff") || Has(name, "AlphaClip") || Has(name, "Clip")) cutoff.Add(name);
                    if (Has(name, "Cull")) cull.Add(name);
                    if (name == "_Surface" || name == "_Blend" || name == "_SrcBlend" || name == "_DstBlend" || name == "_ZWrite") blend.Add(name);
                }
                string flags;
                try { flags = sh.GetPropertyFlags(i).ToString(); } catch { flags = "?"; }
                ProbeLog.Line($"  {type,-8} {name}{extra}{(flags == "None" ? "" : "  (" + flags + ")")}");
            }
            ProbeLog.Line("  ```");
            entry.Mapping = $"base texture {List(baseTex)}{(arrays.Count > 0 ? $", base texture arrays {List(arrays)}" : "")}; tint {List(tint)}; normal map {List(normal)}; " +
                            $"emission {List(emission)}; alpha cutoff {List(cutoff)}; cull {List(cull)}; blend {List(blend)}";
            ProbeLog.Line($"  - where avatar inputs would go: {entry.Mapping}");
        }

        private static bool Has(string name, string part) => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        private static string List(List<string> l) => l.Count == 0 ? "none" : string.Join(" ", l);

        /// <summary>Renders the quad with one renderer and classifies 16 points, one per checker cell.</summary>
        private static AuditResult Measure(Renderer r, Material mat, out string detail)
        {
            r.sharedMaterial = mat;
            r.enabled = true;
            try { _cam.Render(); }
            finally { r.enabled = false; }

            var previous = RenderTexture.active;
            RenderTexture.active = _rt;
            try { _read.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false); }
            finally { RenderTexture.active = previous; }

            var bg = _read.GetPixel(1, 1);
            if (RenderWorks == null)
            {
                var cleared = bg.g > 0.3f && bg.r < 0.1f && bg.b < 0.1f;
                RenderWorks = cleared;
                RenderNote = cleared
                    ? $"Camera.Render into a RenderTexture works: the background read back as ({bg.r:0.00}, {bg.g:0.00}, {bg.b:0.00})"
                    : $"Camera.Render into a RenderTexture does NOT work under this URP setup: the background read back as ({bg.r:0.00}, {bg.g:0.00}, {bg.b:0.00}) instead of the clear colour (0, 0.5, 0). Shaders are shown to you in a gallery instead.";
                ProbeLog.Headline($"{ProbeLog.Stamp} {RenderNote}");
                if (!cleared) { detail = "offscreen rendering does not work"; return AuditResult.NotRun; }
            }

            // The quad covers the middle 60 % of the view: cell centres of its 4x4 checker.
            var samples = new Color[16];
            var drawn = 0;
            for (var cy = 0; cy < 4; cy++)
                for (var cx = 0; cx < 4; cx++)
                {
                    var px = (int)((0.2f + 0.6f * (cx + 0.5f) / 4f) * Size);
                    var py = (int)((0.2f + 0.6f * (cy + 0.5f) / 4f) * Size);
                    var c = _read.GetPixel(px, py);
                    samples[cy * 4 + cx] = c;
                    if (MaxDiff(c, bg) > 0.03f) drawn++;
                }

            Color meanA = Color.clear, meanB = Color.clear;
            float lumA = 0f, lumB = 0f, sqA = 0f, sqB = 0f;
            int pinks = 0, blacks = 0;
            for (var i = 0; i < 16; i++)
            {
                var c = samples[i];
                var l = 0.3f * c.r + 0.59f * c.g + 0.11f * c.b;
                if (((i % 4 + i / 4) & 1) == 0) { meanA += c; lumA += l; sqA += l * l; }
                else { meanB += c; lumB += l; sqB += l * l; }
                if (c.r > 0.5f && c.b > 0.5f && c.g < 0.2f) pinks++;
                if (Mathf.Max(c.r, Mathf.Max(c.g, c.b)) < 0.02f) blacks++;
            }
            meanA /= 8f; meanB /= 8f; lumA /= 8f; lumB /= 8f;
            var sdA = Mathf.Sqrt(Mathf.Max(0f, sqA / 8f - lumA * lumA));
            var sdB = Mathf.Sqrt(Mathf.Max(0f, sqB / 8f - lumB * lumB));
            var bright = lumA >= lumB ? meanA : meanB;
            var dark = lumA >= lumB ? meanB : meanA;
            var brightLum = Mathf.Max(lumA, lumB);
            var darkLum = Mathf.Min(lumA, lumB);

            detail = $"{drawn} of 16 points drawn; bright cells ({bright.r:0.00}, {bright.g:0.00}, {bright.b:0.00}), dark cells ({dark.r:0.00}, {dark.g:0.00}, {dark.b:0.00}), " +
                     $"background ({bg.r:0.00}, {bg.g:0.00}, {bg.b:0.00})";

            if (drawn < 4) return AuditResult.Nothing;
            if (pinks >= 12) return AuditResult.Pink;
            if (blacks >= 12) return AuditResult.Black;
            var contrast = brightLum - darkLum;
            var checker = contrast > 0.03f && brightLum > 2.5f * Mathf.Max(darkLum, 0.001f) && Mathf.Max(sdA, sdB) < 0.35f * contrast;
            var orange = bright.r > bright.g * 1.15f && bright.g > bright.b * 1.15f;
            if (checker) return orange ? AuditResult.Textured : AuditResult.TexturedWrongTint;
            var mean = (meanA + meanB) * 0.5f;
            return mean.r > mean.g * 1.15f && mean.g > mean.b * 1.15f ? AuditResult.Tinted : AuditResult.OtherColour;
        }

        private static float MaxDiff(Color a, Color b) => Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Max(Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b)));

        public static string Describe(AuditResult r)
        {
            switch (r)
            {
                case AuditResult.Textured: return "PASS: checker and tint as set";
                case AuditResult.TexturedWrongTint: return "checker drawn, tint wrong";
                case AuditResult.Tinted: return "tint drawn, no checker";
                case AuditResult.OtherColour: return "drawn in another colour";
                case AuditResult.Pink: return "FAIL: error pink";
                case AuditResult.Black: return "FAIL: black";
                case AuditResult.Nothing: return "FAIL: nothing drawn";
                case AuditResult.Failed: return "FAIL: the test threw";
                default: return "not measured";
            }
        }

        private static void Finish(string why)
        {
            Running = false;
            Pending.Clear();
            DestroyRig();
            FirstRunDone = true;

            var passed = 0;
            for (var i = 0; i < Entries.Count; i++) if (Entries[i].Passed) passed++;
            var line = $"{DateTime.Now:HH:mm:ss} scene `{_runScene}`: tested {_runTested}{(why != null ? $" ({why})" : "")}; {passed} of {Entries.Count} passed so far; offscreen rendering: {(RenderWorks == true ? "works" : RenderWorks == false ? "DOES NOT WORK" : "not tried")}";
            Runs.Add(line);
            ProbeLog.Headline($"{ProbeLog.Stamp} shader audit finished: {line}");

            ChooseFigureShader();
            Gallery.AfterAudit();
        }

        /// <summary>The figure uses the first shader by preference that passed on both renderers, else one that drew the tint.</summary>
        private static void ChooseFigureShader()
        {
            var sorted = new List<AuditEntry>(Entries);
            sorted.Sort(Compare);
            AuditEntry pick = null;
            for (var i = 0; i < sorted.Count && pick == null; i++) if (sorted[i].Passed) pick = sorted[i];
            for (var i = 0; i < sorted.Count && pick == null; i++) if (sorted[i].ColourOnly) pick = sorted[i];
            if (pick == null)
            {
                ProbeLog.Line($"- {ProbeLog.Stamp} no audited shader drew the tint on both renderers; the figure keeps its fallback order");
                return;
            }
            ProbeMaterials.SetAuditChoice(pick.Name, pick.TintProperties, pick.Passed ? "passed the audit on both renderers" : "drew the tint (no checker) on both renderers");
        }

        public static AuditEntry Find(string name) => name != null && ByName.TryGetValue(name, out var e) ? e : null;

        private static void DestroyRig()
        {
            DestroyOne(_root); _root = null;
            if (Interop.Alive(_rt)) { try { _rt.Release(); } catch { } }
            DestroyOne(_rt); _rt = null;
            DestroyOne(_read); _read = null;
            DestroyOne(_checker); _checker = null;
            DestroyOne(_quad); _quad = null;
            DestroyOne(_skinQuad); _skinQuad = null;
            _cam = null; _meshRenderer = null; _skinRenderer = null;
            CameraId = 0;
        }

        private static void DestroyOne(UnityEngine.Object o)
        {
            if (Interop.Alive(o)) { try { UnityEngine.Object.Destroy(o); } catch { } }
        }

        public static void Shutdown()
        {
            if (Running) { Running = false; Pending.Clear(); }
            DestroyRig();
        }

        public static string StatusText()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"- offscreen rendering: {RenderNote}");
            for (var i = 0; i < Runs.Count; i++) sb.AppendLine($"- run {Runs[i]}");
            var sorted = new List<AuditEntry>(Entries);
            sorted.Sort(Compare);
            Group(sb, "passed (checker and tint on both renderers)", sorted, e => e.Passed);
            Group(sb, "tint only, no checker, on both renderers", sorted, e => e.ColourOnly);
            Group(sb, "failed pink (either renderer)", sorted, e => !e.Passed && !e.ColourOnly && (e.Mesh == AuditResult.Pink || e.Skinned == AuditResult.Pink));
            Group(sb, "failed black or nothing drawn (either renderer)", sorted, e => !e.Passed && !e.ColourOnly && e.Mesh != AuditResult.Pink && e.Skinned != AuditResult.Pink &&
                                                                                     (e.Mesh == AuditResult.Black || e.Skinned == AuditResult.Black || e.Mesh == AuditResult.Nothing || e.Skinned == AuditResult.Nothing));
            Group(sb, "other results", sorted, e => !e.Passed && !e.ColourOnly && e.Mesh != AuditResult.Pink && e.Skinned != AuditResult.Pink &&
                                                     e.Mesh != AuditResult.Black && e.Skinned != AuditResult.Black && e.Mesh != AuditResult.Nothing && e.Skinned != AuditResult.Nothing);
            Group(sb, "needs an array (its base colour texture is a Texture2DArray)", sorted, e => e.NeedsArray);
            return sb.ToString();
        }

        private static void Group(StringBuilder sb, string title, List<AuditEntry> sorted, Func<AuditEntry, bool> pick)
        {
            var names = new List<string>();
            for (var i = 0; i < sorted.Count; i++)
                if (pick(sorted[i]))
                    names.Add($"`{sorted[i].Name}` (mesh: {Short(sorted[i].Mesh)}, skinned: {Short(sorted[i].Skinned)})");
            sb.AppendLine($"- {title}: {names.Count}{(names.Count == 0 ? "" : ": " + string.Join(", ", names))}");
        }

        private static string Short(AuditResult r)
        {
            switch (r)
            {
                case AuditResult.Textured: return "pass";
                case AuditResult.TexturedWrongTint: return "checker, wrong tint";
                case AuditResult.Tinted: return "tint only";
                case AuditResult.OtherColour: return "other colour";
                case AuditResult.Pink: return "pink";
                case AuditResult.Black: return "black";
                case AuditResult.Nothing: return "nothing";
                case AuditResult.Failed: return "threw";
                default: return "not measured";
            }
        }
    }
}
