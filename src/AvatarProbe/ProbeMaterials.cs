using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace AtfAvatarProbe
{
    /// <summary>
    /// The shader, the four materials and the two meshes every figure shares. All are made by
    /// the mod and marked DontUnloadUnusedAsset so a scene change does not unload them.
    /// </summary>
    public static class ProbeMaterials
    {
        // The handoff's order, then a plain unlit colour shader the game has loaded in every
        // recon session.
        private static readonly string[] Candidates =
        {
            "Universal Render Pipeline/Lit",
            "Vertigo/PBR/Simple",
            "Vertigo/PBR/Base",
            "Universal Render Pipeline/Unlit",
            "Vertigo/Unlit/Color",
        };

        private static readonly string[] ColorProperties = { "_BaseColor", "_Color", "_MainColor", "_TintColor" };

        public static readonly Color LeftColor = new Color(0.95f, 0.15f, 0.1f);    // red
        public static readonly Color RightColor = new Color(0.1f, 0.35f, 1f);      // blue
        public static readonly Color CenterColor = new Color(1f, 0.85f, 0.1f);     // yellow
        public static readonly Color FlagColor = new Color(0.1f, 0.9f, 0.9f);      // cyan (magenta looked like the error shader)

        public static Shader Shader { get; private set; }
        public static string ShaderName { get; private set; } = "none";
        public static string ShaderReport { get; private set; } = "not chosen yet";
        public static Material Left, Right, Center, Flag;
        public static Mesh Cube, FlagMesh;

        private static string _requested;
        private static bool _gaveUp;

        // Set by the shader audit: the shader that passed, by preference, and its tint properties.
        private static string _auditChoice;
        private static string _auditReason;
        private static List<string> _auditTint = new List<string>();

        public static void SetAuditChoice(string name, List<string> tintProperties, string reason)
        {
            if (name == _auditChoice) return;
            _auditChoice = name;
            _auditReason = reason;
            _auditTint = new List<string>(tintProperties);
            ProbeLog.Headline($"{ProbeLog.Stamp} shader audit picked `{name}` for the figure ({reason}); tint properties {(tintProperties.Count == 0 ? "none" : string.Join(" ", tintProperties))}" +
                              $"{(string.Equals(Settings.Current.Shader, "auto", StringComparison.OrdinalIgnoreCase) ? "" : $". The setting `shader = {Settings.Current.Shader}` still comes first")}");
        }

        public static Material ForSide(int side) => side < 0 ? Left : side > 0 ? Right : Center;

        /// <summary>
        /// Makes sure the shader, materials and meshes exist. Returns false when no shader could
        /// be found; that is logged once per requested shader setting.
        /// </summary>
        public static bool Ensure()
        {
            var requested = Settings.Current.Shader;
            var key = requested + "|" + _auditChoice;
            if (key != _requested)
            {
                _requested = key;
                _gaveUp = false;
                DestroyMaterials();
                Shader = null;
            }
            if (_gaveUp) return false;

            if (!Interop.Alive(Shader))
            {
                Shader = Choose(requested);
                if (Shader == null) { _gaveUp = true; return false; }
                DestroyMaterials();
            }

            if (!Interop.Alive(Left) || !Interop.Alive(Right) || !Interop.Alive(Center) || !Interop.Alive(Flag))
            {
                DestroyMaterials();
                Left = Make("left", LeftColor);
                Right = Make("right", RightColor);
                Center = Make("center", CenterColor);
                Flag = Make("flag", FlagColor);
                Generation++;
                LogMaterial(Center);
            }

            if (!Interop.Alive(Cube)) Cube = BuildCube();
            if (!Interop.Alive(FlagMesh)) FlagMesh = BuildFlag();
            return true;
        }

        /// <summary>Goes up each time the materials are rebuilt, so figures know to reassign them.</summary>
        public static int Generation { get; private set; }

        private static Shader Choose(string requested)
        {
            var log = new StringBuilder();
            var list = new List<string>();
            var auto = string.Equals(requested, "auto", StringComparison.OrdinalIgnoreCase);
            if (!auto) list.Add(requested);
            if (_auditChoice != null) list.Add(_auditChoice);
            list.AddRange(Candidates);

            Shader[] loaded = null;
            for (var i = 0; i < list.Count; i++)
            {
                var name = list[i];
                Shader found = null;
                var how = "";
                try
                {
                    found = Shader.Find(name);
                    if (Interop.Alive(found)) how = "Shader.Find";
                    else
                    {
                        found = null;
                        if (loaded == null)
                        {
                            var all = Resources.FindObjectsOfTypeAll<Shader>();
                            loaded = new Shader[all == null ? 0 : all.Length];
                            for (var k = 0; k < loaded.Length; k++) loaded[k] = all[k];
                        }
                        for (var k = 0; k < loaded.Length; k++)
                        {
                            if (!Interop.Alive(loaded[k])) continue;
                            if (loaded[k].name == name) { found = loaded[k]; how = "Resources.FindObjectsOfTypeAll"; break; }
                        }
                    }
                }
                catch (Exception e) { log.Append($"`{name}`: lookup threw {e.GetType().Name}; "); continue; }

                if (found == null) { log.Append($"`{name}`: not loaded; "); continue; }
                bool supported;
                try { supported = found.isSupported; } catch { supported = false; }
                if (!supported) { log.Append($"`{name}`: found by {how} but isSupported=False; "); continue; }

                // The setting is always honoured. Otherwise a shader the audit saw fail is skipped.
                var audited = ShaderAudit.Find(name);
                if (!(i == 0 && !auto) && audited != null && audited.Mesh != AuditResult.NotRun && !audited.Passed && !audited.ColourOnly)
                {
                    log.Append($"`{name}`: skipped, the shader audit measured mesh {ShaderAudit.Describe(audited.Mesh)}, skinned {ShaderAudit.Describe(audited.Skinned)}; ");
                    continue;
                }
                if (name == _auditChoice) how += $", chosen by the shader audit ({_auditReason})";

                log.Append($"`{name}`: found by {how}, isSupported=True. USED.");
                ShaderName = name;
                ShaderReport = log.ToString();
                ProbeLog.Headline($"{ProbeLog.Stamp} figure shader: {ShaderName} (setting `shader = {requested}`)");
                ProbeLog.Line($"  - candidates: {ShaderReport}");
                return found;
            }

            ShaderName = "none";
            ShaderReport = log + " No candidate is usable, so no figure is made.";
            ProbeLog.Headline($"{ProbeLog.Stamp} figure shader: NONE usable (setting `shader = {requested}`). {ShaderReport}");
            return null;
        }

        private static Material Make(string name, Color color)
        {
            var m = new Material(Shader) { name = $"AtfAvatarProbe {name}" };
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            for (var i = 0; i < ColorProperties.Length; i++)
                if (m.HasProperty(ColorProperties[i])) m.SetColor(ColorProperties[i], color);
            if (Shader.name == _auditChoice)
                for (var i = 0; i < _auditTint.Count; i++)
                    if (m.HasProperty(_auditTint[i])) m.SetColor(_auditTint[i], color);
            return m;
        }

        private static void LogMaterial(Material m)
        {
            ProbeLog.Try("logging the figure material", () =>
            {
                var colorProps = new List<string>();
                for (var i = 0; i < ColorProperties.Length; i++)
                    if (m.HasProperty(ColorProperties[i])) colorProps.Add(ColorProperties[i]);
                var keywords = m.shaderKeywords;
                var kw = new List<string>();
                if (keywords != null) for (var i = 0; i < keywords.Length; i++) kw.Add(keywords[i]);
                var sh = m.shader;
                ProbeLog.Line($"  - material: colour set through {(colorProps.Count == 0 ? "NO colour property (the figure keeps the shader's default colour)" : string.Join(", ", colorProps))}; " +
                              $"keywords [{string.Join(" ", kw)}]; renderQueue {m.renderQueue}; enableInstancing {m.enableInstancing}; " +
                              $"shader passCount {sh.passCount}, renderQueue {sh.renderQueue}, maximumLOD {sh.maximumLOD}");
                var globals = new List<string>();
                foreach (var k in new[] { "STEREO_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON" })
                    globals.Add($"{k}={Shader.IsKeywordEnabled(k)}");
                ProbeLog.Line($"  - global keywords read outside rendering: {string.Join(", ", globals)}");
            });
        }

        private static void DestroyMaterials()
        {
            DestroyOne(ref Left); DestroyOne(ref Right); DestroyOne(ref Center); DestroyOne(ref Flag);
        }

        private static void DestroyOne(ref Material m)
        {
            if (Interop.Alive(m)) { try { UnityEngine.Object.Destroy(m); } catch { } }
            m = null;
        }

        /// <summary>A unit cube centred on the origin, 24 vertices so each face has its own normal.</summary>
        private static Mesh BuildCube()
        {
            var v = new Vector3[24];
            var n = new Vector3[24];
            var tri = new int[36];
            Vector3[] normals = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            for (var f = 0; f < 6; f++)
            {
                var normal = normals[f];
                var a = Vector3.Cross(normal, Mathf.Abs(normal.y) > 0.5f ? Vector3.forward : Vector3.up);
                var b = Vector3.Cross(normal, a);
                var c = normal * 0.5f;
                v[f * 4 + 0] = c + (-a - b) * 0.5f;
                v[f * 4 + 1] = c + (a - b) * 0.5f;
                v[f * 4 + 2] = c + (a + b) * 0.5f;
                v[f * 4 + 3] = c + (-a + b) * 0.5f;
                for (var k = 0; k < 4; k++) n[f * 4 + k] = normal;
                // Unity draws a triangle whose (v1 - v0) x (v2 - v0) points along the normal.
                // Wind each face that way whichever way a and b came out.
                var outward = Vector3.Dot(Vector3.Cross(v[f * 4 + 1] - v[f * 4], v[f * 4 + 2] - v[f * 4]), normal) > 0f;
                var t = f * 6;
                if (outward)
                {
                    tri[t] = f * 4; tri[t + 1] = f * 4 + 1; tri[t + 2] = f * 4 + 2;
                    tri[t + 3] = f * 4; tri[t + 4] = f * 4 + 2; tri[t + 5] = f * 4 + 3;
                }
                else
                {
                    tri[t] = f * 4; tri[t + 1] = f * 4 + 2; tri[t + 2] = f * 4 + 1;
                    tri[t + 3] = f * 4; tri[t + 4] = f * 4 + 3; tri[t + 5] = f * 4 + 2;
                }
            }
            var mesh = new Mesh { name = "AtfAvatarProbe cube" };
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            mesh.vertices = v;
            mesh.normals = n;
            mesh.triangles = tri;
            mesh.RecalculateBounds();
            return mesh;
        }

        public const float FlagHeight = 0.3f;
        public const float FlagWidth = 0.12f;

        /// <summary>
        /// A two-sided vertical strip in three rows, skinned to two bones: row 0 to bone 0, row 1
        /// half and half, row 2 to bone 1. Bone 1 sits at half height in the bind pose.
        /// </summary>
        private static Mesh BuildFlag()
        {
            var v = new Vector3[12];
            var n = new Vector3[12];
            var w = new BoneWeight[12];
            for (var side = 0; side < 2; side++)
            {
                for (var row = 0; row < 3; row++)
                {
                    for (var col = 0; col < 2; col++)
                    {
                        var i = side * 6 + row * 2 + col;
                        v[i] = new Vector3(col * FlagWidth, row * FlagHeight * 0.5f, 0f);
                        n[i] = side == 0 ? Vector3.back : Vector3.forward;
                        var bw = new BoneWeight();
                        if (row == 0) { bw.boneIndex0 = 0; bw.weight0 = 1f; }
                        else if (row == 2) { bw.boneIndex0 = 1; bw.weight0 = 1f; }
                        else { bw.boneIndex0 = 0; bw.weight0 = 0.5f; bw.boneIndex1 = 1; bw.weight1 = 0.5f; }
                        w[i] = bw;
                    }
                }
            }
            var tri = new List<int>();
            for (var row = 0; row < 2; row++)
            {
                int a = row * 2, b = row * 2 + 1, c = row * 2 + 2, d = row * 2 + 3;
                tri.AddRange(new[] { a, c, b, b, c, d });                 // front (faces -z)
                tri.AddRange(new[] { 6 + a, 6 + b, 6 + c, 6 + b, 6 + d, 6 + c }); // back
            }
            var mesh = new Mesh { name = "AtfAvatarProbe flag" };
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            mesh.vertices = v;
            mesh.normals = n;
            mesh.triangles = tri.ToArray();
            mesh.boneWeights = w;
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.Translate(new Vector3(0f, -FlagHeight * 0.5f, 0f)) };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Puts a renderer into the state every figure piece uses.</summary>
        public static void Prepare(Renderer r)
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
    }
}
