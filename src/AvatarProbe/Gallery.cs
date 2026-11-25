using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace AtfAvatarProbe
{
    /// <summary>
    /// After an audit: up to eight shaders that passed, as a row of skinned quads 1.5 m in front
    /// of the camera for 30 seconds, so the owner can say which look right in both eyes (the
    /// audit camera sees one eye only). Position k, counted from the owner's left, has k small
    /// cubes under it and a text label above it when a font is available. Each quad has the
    /// checker texture and its own tint. When offscreen rendering does not work, the gallery
    /// shows every candidate instead, eight at a time.
    /// </summary>
    public static class Gallery
    {
        private const int PerRow = 8;
        private const float ShowSeconds = 30f;
        private const float WaitForFullMaskSeconds = 20f;
        private const int MaxFallbackRows = 4;

        private static readonly Color[] Tints =
        {
            new Color(1f, 0.2f, 0.2f),   // red
            new Color(1f, 0.6f, 0.1f),   // orange
            new Color(1f, 1f, 0.2f),     // yellow
            new Color(0.2f, 1f, 0.2f),   // green
            new Color(0.2f, 1f, 1f),     // cyan
            new Color(0.2f, 0.4f, 1f),   // blue
            new Color(1f, 1f, 1f),       // white
            new Color(0.6f, 0.6f, 0.6f), // grey
        };
        private static readonly string[] TintNames = { "red", "orange", "yellow", "green", "cyan", "blue", "white", "grey" };

        private static readonly Queue<List<AuditEntry>> Rows = new Queue<List<AuditEntry>>();
        private static readonly HashSet<string> Shown = new HashSet<string>();
        public static readonly List<string> History = new List<string>();

        private static float _waitSince = -1f;
        private static float _hideAt = -1f;
        private static GameObject _root;
        private static readonly List<UnityEngine.Object> Owned = new List<UnityEngine.Object>();
        private static bool _labelsFailed;

        /// <summary>Queues the shaders that passed and have not been in a gallery yet.</summary>
        public static void AfterAudit()
        {
            try
            {
                var sorted = new List<AuditEntry>(ShaderAudit.Entries);
                sorted.Sort(ShaderAudit.Compare);
                var fallback = ShaderAudit.RenderWorks == false;
                var eligible = new List<AuditEntry>();
                for (var i = 0; i < sorted.Count; i++)
                {
                    var e = sorted[i];
                    if (Shown.Contains(e.Name)) continue;
                    if (fallback ? e.Mesh == AuditResult.NotRun : e.Passed) eligible.Add(e);
                }
                // Passed shaders: one row of the best eight. Unmeasured ones: up to four rows.
                var maxRows = fallback ? MaxFallbackRows : 1;
                for (var r = 0; r < maxRows && r * PerRow < eligible.Count; r++)
                {
                    var row = eligible.GetRange(r * PerRow, Math.Min(PerRow, eligible.Count - r * PerRow));
                    for (var i = 0; i < row.Count; i++) Shown.Add(row[i].Name);
                    Rows.Enqueue(row);
                }
                if (Rows.Count > 0 && _waitSince < 0f) _waitSince = Time.realtimeSinceStartup;
                if (Rows.Count == 0) ProbeLog.Line($"- {ProbeLog.Stamp} gallery: nothing new to show");
            }
            catch (Exception e) { ProbeLog.Fail("queueing the gallery", e); }
        }

        public static void Tick(float now)
        {
            if (_hideAt > 0f)
            {
                if (now < _hideAt) return;
                Hide("its 30 s are over");
                if (Rows.Count > 0) _waitSince = now;
                return;
            }
            if (Rows.Count == 0 || _waitSince < 0f) return;
            var cam = CameraWatch.Main;
            if (!Interop.Alive(cam)) return;

            // Wait until the main camera draws its normal set of layers (the void intro narrows it).
            var full = CountBits(cam.cullingMask) >= CountBits(CameraWatch.WidestMainMask);
            if (!full && now - _waitSince < WaitForFullMaskSeconds) return;

            var row = Rows.Dequeue();
            _waitSince = -1f;
            try { Show(row, cam, now); }
            catch (Exception e) { ProbeLog.Fail("showing the gallery", e); Hide("showing it threw"); }
        }

        private static void Show(List<AuditEntry> row, Camera cam, float now)
        {
            var ct = cam.transform;
            var flat = Vector3.ProjectOnPlane(ct.forward, Vector3.up);
            if (flat.sqrMagnitude < 1e-4f) flat = Vector3.forward;
            flat.Normalize();
            var right = Vector3.Cross(Vector3.up, flat);
            var layer = LowestLayer(cam.cullingMask);
            var centre = ct.position + flat * 1.5f - Vector3.up * 0.1f;

            _root = new GameObject("AtfAvatarProbe gallery");
            _root.transform.SetPositionAndRotation(centre, Quaternion.LookRotation(flat, Vector3.up));
            Owned.Add(_root);

            var texture = MakeChecker();
            var quad = ShaderAudit.MakeQuad(true, 0.2f, 0.3f);
            Owned.Add(texture);
            Owned.Add(quad);
            var cube = ProbeMaterials.Cube;
            var font = _labelsFailed ? null : FindFont();

            const float spacing = 0.26f;
            var start = -(row.Count - 1) * spacing * 0.5f;
            var sb = new StringBuilder();
            for (var k = 0; k < row.Count; k++)
            {
                var e = row[k];
                var x = start + k * spacing;
                var tint = Tints[k % Tints.Length];
                Material mat = null;
                try
                {
                    if (!Interop.Alive(e.Shader)) throw new InvalidOperationException("the shader was unloaded");
                    mat = ShaderAudit.MakeMaterial(e, e.Shader, texture, tint);
                    Owned.Add(mat);

                    var go = new GameObject($"gallery {k + 1}: {e.Name}");
                    go.layer = layer;
                    go.transform.SetParent(_root.transform, false);
                    go.transform.localPosition = new Vector3(x, 0f, 0f);
                    var bone = new GameObject("bone").transform;
                    bone.SetParent(go.transform, false);
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    ProbeMaterials.Prepare(smr);
                    smr.bones = new[] { bone };
                    smr.rootBone = bone;
                    smr.sharedMesh = quad;
                    smr.sharedMaterial = mat;
                    smr.updateWhenOffscreen = true;

                    // k + 1 small cubes under position k + 1, in the same material.
                    for (var d = 0; d <= k && Interop.Alive(cube); d++)
                    {
                        var dot = new GameObject("dot");
                        dot.layer = layer;
                        dot.transform.SetParent(go.transform, false);
                        dot.transform.localPosition = new Vector3((d - k * 0.5f) * 0.03f, -0.19f, 0f);
                        dot.transform.localScale = new Vector3(0.02f, 0.02f, 0.02f);
                        dot.AddComponent<MeshFilter>().sharedMesh = cube;
                        var mr = dot.AddComponent<MeshRenderer>();
                        ProbeMaterials.Prepare(mr);
                        mr.sharedMaterial = mat;
                    }
                    if (font != null) Label(go.transform, font, $"{k + 1} {Short(e.Name)}", layer);
                    sb.Append($"{(sb.Length > 0 ? "; " : "")}{k + 1} = `{e.Name}` ({TintNames[k % TintNames.Length]})");
                }
                catch (Exception ex)
                {
                    sb.Append($"{(sb.Length > 0 ? "; " : "")}{k + 1} = `{e.Name}` NOT SHOWN ({ex.GetType().Name}: {ex.Message})");
                }
            }

            _hideAt = now + ShowSeconds;
            var kind = ShaderAudit.RenderWorks == false ? "unmeasured candidates (offscreen rendering does not work)" : "shaders that passed the audit";
            var line = $"{DateTime.Now:HH:mm:ss}: {row.Count} {kind}, left to right: {sb}. Layer {layer} ({LayerMask.LayerToName(layer)}), 1.5 m ahead, for {ShowSeconds:0} s; " +
                       $"position k has k cubes under it{(font != null ? " and a label above it" : "")}";
            History.Add(line);
            ProbeLog.Headline($"{ProbeLog.Stamp} gallery shown: {line}");
        }

        private static void Label(Transform parent, Font font, string text, int layer)
        {
            try
            {
                var go = new GameObject("label");
                go.layer = layer;
                go.transform.SetParent(parent, false);
                go.transform.localPosition = new Vector3(0f, 0.17f, 0f);
                // TextMesh text reads correctly from its -z side; the quad faces -z too.
                var tm = go.AddComponent<TextMesh>();
                tm.font = font;
                tm.text = text;
                tm.fontSize = 48;
                tm.characterSize = 0.004f;
                tm.anchor = TextAnchor.LowerCenter;
                tm.color = Color.white;
                var mr = go.GetComponent<MeshRenderer>();
                if (Interop.Alive(mr)) { mr.sharedMaterial = font.material; ProbeMaterials.Prepare(mr); }
            }
            catch (Exception e)
            {
                _labelsFailed = true;
                ProbeLog.Line($"- gallery labels unavailable ({e.GetType().Name}: {e.Message}); the cube count under each quad gives its position");
            }
        }

        private static Font FindFont()
        {
            try
            {
                var fonts = Resources.FindObjectsOfTypeAll<Font>();
                for (var i = 0; fonts != null && i < fonts.Length; i++)
                    if (Interop.Alive(fonts[i]) && Interop.Alive(fonts[i].material)) return fonts[i];
            }
            catch { }
            _labelsFailed = true;
            ProbeLog.Line("- gallery labels unavailable: no loaded Font with a material; the cube count under each quad gives its position");
            return null;
        }

        private static string Short(string name)
        {
            var slash = name.LastIndexOf('/');
            return slash >= 0 && slash < name.Length - 1 ? name.Substring(slash + 1) : name;
        }

        private static Texture2D MakeChecker()
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false, false) { name = "AtfAvatarProbe gallery checker", filterMode = FilterMode.Point };
            var data = new byte[64];
            for (var y = 0; y < 4; y++)
                for (var x = 0; x < 4; x++)
                {
                    var o = (y * 4 + x) * 4;
                    var on = ((x + y) & 1) == 0;
                    data[o] = data[o + 1] = data[o + 2] = on ? (byte)255 : (byte)40;
                    data[o + 3] = 255;
                }
            t.LoadRawTextureData(data);
            t.Apply(false, false);
            return t;
        }

        private static int LowestLayer(int mask)
        {
            for (var i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) return i;
            return 0;
        }

        private static int CountBits(int v)
        {
            var n = 0;
            for (var i = 0; i < 32; i++) if ((v & (1 << i)) != 0) n++;
            return n;
        }

        public static void Hide(string why)
        {
            _hideAt = -1f;
            var any = Owned.Count > 0;
            for (var i = 0; i < Owned.Count; i++)
                if (Interop.Alive(Owned[i])) { try { UnityEngine.Object.Destroy(Owned[i]); } catch { } }
            Owned.Clear();
            _root = null;
            if (any) ProbeLog.Line($"- {ProbeLog.Stamp} gallery removed: {why}");
        }

        public static string StatusText()
        {
            var sb = new StringBuilder();
            if (History.Count == 0) sb.AppendLine($"- not shown yet{(Rows.Count > 0 ? $" ({Rows.Count} rows waiting)" : "")}");
            for (var i = 0; i < History.Count; i++) sb.AppendLine($"- {History[i]}");
            return sb.ToString();
        }
    }
}
