using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VisualCues.Hud
{
    /// <summary>
    /// The head-locked HUD: a plane <c>HudDistance</c> in front of the eyes that the cues are
    /// drawn on. Since 0.3.0 it only points at what is outside the view: a cue whose source is
    /// within <c>view_angle</c> left or right (<see cref="ViewMath"/>) draws nothing, whether the
    /// source is visible, behind a wall or on the ceiling; a cue outside it is a slim arc of
    /// the edge ring on the side to turn to, with a small tip pointing outward (right side for
    /// the right, bottom for straight behind, left side for the left). Only the call may draw a
    /// faint thin circle on a caller in view (<c>call_in_view_marker</c>). Noise arcs carry no
    /// text; swarm, special and call arcs carry one short word, small, just inside the arc.
    /// Text notices (COMBAT, calls) sit low in the view, <c>hud_text_degrees</c> below centre.
    /// The second headset session (2026-12-11) found 0.2.0's circles on every enemy in view and
    /// its eye-level text far too much for a player who can see fine and only cannot hear.
    ///
    /// The rig is repositioned in LateUpdate to the camera pose, not parented to it, so it
    /// ignores any scale on the rig and never gets destroyed with a scene. The arc and the
    /// circle are two generated double-sided meshes with a UI shader whose depth test is
    /// switched off, so walls and enemies closer than the plane do not cover the marker; the
    /// log names the shader it got. Labels are 3D TextMeshPro with the game's own font,
    /// captured from any live text.
    ///
    /// Ported unchanged in its drawing from the DoE mod. The AtF changes: the eyes are
    /// <c>Camera.main</c> (the camera CustomAvatars also follows) with the local pawn's
    /// <c>HeadBehaviour</c> as the fallback; the font is taken from any <c>TMP_Text</c>, because
    /// this game's text is mostly TextMeshProUGUI on canvases; and a cue can be
    /// <see cref="Cue.Urgent"/>, which keeps it pulsing (a close enemy, a downed teammate).
    ///
    /// The game's own close-enemy indicator is a different thing: <c>AttackIndicatorViewModule</c>
    /// shows a pooled <c>MarkerViewBehaviour</c> on the <c>HUDCanvas</c> when an enemy that is
    /// after you starts an attack telegraph (the game's "enemy attack telegraph" setting). Those
    /// markers are fed through the il2cpp interface <c>IMarker</c>, which a mod could only
    /// implement by injecting a class into il2cpp, so VisualCues draws its own markers beside
    /// them rather than extending that pool.
    /// </summary>
    public static class CueHud
    {
        public struct Cue
        {
            public string Key;
            public Vector3 World;
            public string Label;
            public Color Color;
            public float Started, Until;
            public int Priority;
            /// <summary>Draw a faint thin circle on the source when it is in view (the call only). Every other cue draws nothing in view.</summary>
            public bool ShowInView;
            /// <summary>Keeps pulsing for as long as it is up (a close enemy).</summary>
            public bool Urgent;
        }

        public static readonly Color SummonColor = new Color(0.30f, 0.90f, 1.00f);
        public static readonly Color NoiseColor = new Color(1.00f, 0.50f, 0.15f);
        public static readonly Color BossColor = new Color(1.00f, 0.30f, 0.80f);
        public static readonly Color UrgentColor = new Color(1.00f, 0.22f, 0.18f);
        public static readonly Color SwarmColor = new Color(1.00f, 0.15f, 0.45f);
        public static readonly Color HandleColor = new Color(1.00f, 0.88f, 0.25f);
        public static readonly Color DownedColor = new Color(1.00f, 1.00f, 1.00f);
        public static readonly Color RuleColor = new Color(0.75f, 0.55f, 1.00f);

        private sealed class Marker
        {
            public string Key;
            public GameObject Root;
            public Transform Shape;
            public MeshFilter ShapeFilter;
            public Material ShapeMaterial;
            public TextMeshPro Label;
            public string LastText;
            public bool Used;
        }

        private static readonly List<Cue> Pending = new List<Cue>();
        private static readonly List<Marker> Markers = new List<Marker>();
        private static GameObject _rig;
        private static Transform _head;
        private static float _headCheckedAt = -100f;
        private static string _headSource = "";

        private static Mesh _arcMesh, _thinCircleMesh;
        private static float _meshScaleKey = -1f;
        private static Material _shapeTemplate;
        private static bool _onTop, _materialLogged;
        private static TMP_FontAsset _font;
        private static Material _fontMaterial;
        private static float _fontRetryAt = -100f;

        private static TextMeshPro _flash;

        // ---- head -------------------------------------------------------------------------

        /// <summary>The eyes: the main camera when there is one, else the local avatar's eye or head transform.</summary>
        public static Transform HeadTransform
        {
            get
            {
                var now = Time.unscaledTime;
                if (Interop.Alive(_head) && now - _headCheckedAt < 3f) return _head;
                _headCheckedAt = now;
                var found = ResolveHead(out var source);
                if (Interop.Alive(found) && (found != _head || source != _headSource))
                {
                    CueLog.Line($"HUD follows {source}: {Interop.ScenePath(found)}");
                }
                _head = found; _headSource = source;
                return _head;
            }
        }

        private static Transform ResolveHead(out string source)
        {
            source = "nothing";
            try
            {
                var cam = Camera.main;
                if (Interop.Alive(cam) && cam.enabled) { source = "Camera.main"; return cam.transform; }
            }
            catch { }
            try
            {
                var head = Game.GameRefs.LocalPawn?.BodyReferencesModule?.HeadBehaviour?.transform;
                if (Interop.Alive(head)) { source = "the local pawn's HeadBehaviour"; return head; }
            }
            catch { }
            return null;
        }

        /// <summary>Early in the frame: publish the eyes for the hooks and the cue ticks (<see cref="Game.GameRefs.HeadPosition"/>).</summary>
        public static void TrackHead()
        {
            var head = HeadTransform;
            if (!Interop.Alive(head)) { Game.GameRefs.HeadValid = false; return; }
            try
            {
                Game.GameRefs.HeadPosition = head.position;
                Game.GameRefs.HeadForward = head.forward;
                Game.GameRefs.HeadFlatForward = FlatForward(head);
                Game.GameRefs.HeadValid = true;
            }
            catch { Game.GameRefs.HeadValid = false; }
        }

        /// <summary>
        /// Where the head faces, flat. Looking straight down the forward vector has no flat part,
        /// but the head's up then points the way you face (and away from it looking straight up).
        /// </summary>
        private static Vector3 FlatForward(Transform head)
        {
            var f = head.forward; f.y = 0f;
            if (f.sqrMagnitude < 0.04f)
            {
                var up = head.up;
                f = head.forward.y < 0f ? up : -up;
                f.y = 0f;
            }
            if (f.sqrMagnitude < 1e-6f) return Game.GameRefs.HeadFlatForward;
            return f.normalized;
        }

        /// <summary>The left-right bearing of a point from the eyes (+ right) and its flat distance.</summary>
        public static float Bearing(Vector3 eyes, Vector3 flatForward, Vector3 world, out float flatDistance)
        {
            var d = world - eyes;
            flatDistance = new Vector2(d.x, d.z).magnitude;
            return ViewMath.Bearing(flatForward.x, flatForward.z, d.x, d.z);
        }

        /// <summary>The source is in view (<c>view_angle</c>, left-right only): nothing is drawn for it.</summary>
        public static bool InView(Vector3 world)
        {
            if (!Game.GameRefs.HeadValid) return true;
            var b = Bearing(Game.GameRefs.HeadPosition, Game.GameRefs.HeadFlatForward, world, out var flat);
            return ViewMath.InView(b, flat, Settings.ViewAngle);
        }

        // ---- API --------------------------------------------------------------------------

        public static void Submit(Cue cue) => Pending.Add(cue);

        private sealed class FlashLine
        {
            public string Text;
            public Color Color;
            public float Until;
            public bool Small;
        }

        /// <summary>
        /// Text notices low in the view (<c>hud_text_degrees</c> below centre), small. Up to two
        /// show at once, newest at the bottom. The same text again only extends its line.
        /// <paramref name="small"/> draws the line smaller still (the teammate-down notice).
        /// </summary>
        public static void Flash(string text, Color color, float seconds, bool small = false)
        {
            try
            {
                EnsureRig();
                if (_flash == null) return;
                var until = Clock.Now + seconds;
                var line = FlashLines.Find(l => l.Text == text);
                if (line == null)
                {
                    line = new FlashLine { Text = text };
                    FlashLines.Add(line);
                    while (FlashLines.Count > 2) FlashLines.RemoveAt(0);
                }
                line.Color = color;
                line.Small = small;
                line.Until = Mathf.Max(line.Until, until);
                _flashDirty = true;
            }
            catch (Exception e) { CueLog.Line($"[flash] {text} ({e.GetType().Name})"); }
        }

        private static readonly List<FlashLine> FlashLines = new List<FlashLine>();
        private static bool _flashDirty;
        private static readonly System.Text.StringBuilder FlashText = new System.Text.StringBuilder();

        private static void DrawFlash(float now, float fontSize, float opacity, float D)
        {
            var before = FlashLines.Count;
            FlashLines.RemoveAll(l => now >= l.Until);
            if (FlashLines.Count != before) _flashDirty = true;
            if (FlashLines.Count == 0) { if (_flash.gameObject.activeSelf) _flash.gameObject.SetActive(false); return; }
            if (!_flash.gameObject.activeSelf) _flash.gameObject.SetActive(true);
            // Rebuilt every frame while any line is fading; otherwise only when lines change.
            var fading = false;
            foreach (var l in FlashLines) if (l.Until - now < 0.3f) fading = true;
            if (_flashDirty || fading)
            {
                _flashDirty = false;
                FlashText.Clear();
                for (var i = 0; i < FlashLines.Count; i++)
                {
                    var l = FlashLines[i];
                    var c = l.Color; c.a = Mathf.Clamp01(opacity + 0.15f) * Mathf.Clamp01((l.Until - now) / 0.3f);
                    if (i > 0) FlashText.Append('\n');
                    if (l.Small) FlashText.Append("<size=75%>");
                    FlashText.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(c)).Append('>').Append(l.Text).Append("</color>");
                    if (l.Small) FlashText.Append("</size>");
                }
                _flash.text = FlashText.ToString();
                _flash.color = Color.white;
            }
            _flash.fontSize = fontSize;
            // Low in the view; the block grows upward from there, so a second line never drops lower.
            var y = -D * Mathf.Tan(Mathf.Clamp(Settings.HudTextDegrees, 0f, 45f) * Mathf.Deg2Rad);
            _flash.transform.localPosition = new Vector3(0f, y + (FlashLines.Count - 1) * fontSize * 0.06f, D);
        }

        /// <summary>Scene changed: forget the head, keep the rig (it lives in DontDestroyOnLoad).</summary>
        public static void Reset()
        {
            _head = null; _headCheckedAt = -100f;
            Pending.Clear();
            foreach (var m in Markers) SafeSetActive(m.Root, false);
        }

        // ---- per frame (LateUpdate) ------------------------------------------------------

        public static void LateTick()
        {
            try { Layout(); }
            catch (Exception e) { CueLog.Headline($"HUD layout threw: {e.GetType().Name}: {e.Message}"); }
            Pending.Clear();
        }

        private static void Layout()
        {
            var head = Settings.Enabled ? HeadTransform : null;
            if (!Interop.Alive(head))
            {
                if (Interop.Alive(_rig) && _rig.activeSelf) _rig.SetActive(false);
                return;
            }
            EnsureRig();
            if (!_rig.activeSelf) _rig.SetActive(true);
            _rig.transform.position = head.position;
            _rig.transform.rotation = head.rotation;

            var D = Mathf.Clamp(Settings.HudDistance, 0.4f, 5f);
            var size = Mathf.Clamp(Settings.HudSize, 0.3f, 3f);
            var opacity = Mathf.Clamp(Settings.HudOpacity, 0.15f, 1f);
            var ringR = D * Mathf.Tan(Mathf.Clamp(Settings.HudRingDegrees, 8f, 45f) * Mathf.Deg2Rad);
            var circleR = 0.03f * D * size;
            // 0.2.0 drew labels at 0.22 and notices at 0.40 (times D); about half that now.
            var labelSize = 0.11f * D * size;
            var noticeSize = 0.14f * D * size;
            var now = Clock.Now; // the clock the cues stamp Started and Until with
            var eyes = head.position;
            var flatFwd = FlatForward(head);
            var viewAngle = Settings.ViewAngle;
            EnsureShapeAssets(size);

            foreach (var m in Markers) m.Used = false;
            Pending.Sort((a, b) => b.Priority.CompareTo(a.Priority));

            foreach (var cue in Pending)
            {
                var bearing = Bearing(eyes, flatFwd, cue.World, out var flat);
                var inView = ViewMath.InView(bearing, flat, viewAngle);
                var local = _rig.transform.InverseTransformPoint(cue.World);
                Vector2 proj = Vector2.zero;
                var onTarget = false;
                if (inView)
                {
                    // Nothing in view, except a faint circle on a caller that is inside the ring.
                    if (!cue.ShowInView || local.z <= 0.05f) continue;
                    proj = new Vector2(local.x / local.z * D, local.y / local.z * D);
                    if (proj.magnitude > ringR) continue;
                    onTarget = true;
                }
                var m = Acquire(cue.Key);
                if (m == null) continue;
                m.Used = true;

                // Pulse briefly, sit quietly, fade over the last 0.6 s; urgent ones keep pulsing.
                var age = now - cue.Started;
                var left = cue.Until - now;
                var alpha = opacity;
                if (age < 0.6f) alpha = opacity * (0.7f + 0.6f * Mathf.Abs(Mathf.Sin(age * 10f)));
                else if (cue.Urgent) alpha = opacity * (0.85f + 0.5f * Mathf.Abs(Mathf.Sin(age * 6f)));
                if (onTarget) alpha *= 0.6f;
                if (left < 0.6f) alpha *= Mathf.Clamp01(left / 0.6f);
                var c = cue.Color; c.a = Mathf.Clamp01(alpha);

                m.Root.transform.localPosition = new Vector3(0f, 0f, D);
                m.Root.transform.localRotation = Quaternion.identity;
                Vector3 labelPos = Vector3.zero;
                if (onTarget)
                {
                    if (m.ShapeFilter != null && _thinCircleMesh != null && m.ShapeFilter.sharedMesh != _thinCircleMesh) m.ShapeFilter.sharedMesh = _thinCircleMesh;
                    m.Shape.localPosition = new Vector3(proj.x, proj.y, 0f);
                    m.Shape.localRotation = Quaternion.identity;
                    m.Shape.localScale = new Vector3(circleR, circleR, 1f);
                }
                else
                {
                    // A slim arc of the edge ring on the side to turn to, tip outward; the word just inside it.
                    ViewMath.RingDirection(bearing, out var dx, out var dy);
                    if (m.ShapeFilter != null && _arcMesh != null && m.ShapeFilter.sharedMesh != _arcMesh) m.ShapeFilter.sharedMesh = _arcMesh;
                    var deg = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg - 90f;
                    m.Shape.localPosition = Vector3.zero;
                    m.Shape.localRotation = Quaternion.Euler(0f, 0f, deg);
                    m.Shape.localScale = new Vector3(ringR, ringR, 1f);
                    var inset = ringR - labelSize * 0.12f - 0.015f * D * size;
                    labelPos = new Vector3(dx * inset, dy * inset, 0f);
                }
                if (m.ShapeMaterial != null) m.ShapeMaterial.color = c;

                if (m.Label != null)
                {
                    var text = onTarget ? "" : cue.Label ?? "";
                    if (text != m.LastText) { m.Label.text = text; m.LastText = text; }
                    m.Label.fontSize = labelSize;
                    m.Label.color = c;
                    m.Label.transform.localPosition = labelPos;
                    m.Label.gameObject.SetActive(text.Length > 0);
                }
                if (!m.Root.activeSelf) m.Root.SetActive(true);
            }

            for (var i = Markers.Count - 1; i >= 0; i--)
            {
                var m = Markers[i];
                if (m.Used) continue;
                m.Key = null;
                SafeSetActive(m.Root, false);
                if (Markers.Count > 24) { SafeDestroy(m.Root); Markers.RemoveAt(i); }
            }

            if (_flash != null) DrawFlash(now, noticeSize, opacity, D);
        }

        private static Marker Acquire(string key)
        {
            Marker free = null;
            foreach (var m in Markers)
            {
                if (m.Key == key && !m.Used) return m;
                if (free == null && m.Key == null) free = m;
            }
            if (free == null)
            {
                free = Build();
                if (free == null) return null;
                Markers.Add(free);
            }
            free.Key = key;
            free.LastText = null;
            return free;
        }

        // ---- construction ------------------------------------------------------------------

        private static void EnsureRig()
        {
            if (Interop.Alive(_rig)) return;
            _rig = new GameObject("VisualCues_HUD");
            UnityEngine.Object.DontDestroyOnLoad(_rig);
            Markers.Clear();
            _flash = null;
            EnsureFont();
            _flash = MakeLabel(_rig.transform, "Flash", TextAlignmentOptions.Center);
            if (_flash != null) { _flash.richText = true; _flash.gameObject.SetActive(false); }
        }

        private static Marker Build()
        {
            try
            {
                EnsureShapeAssets(Mathf.Clamp(Settings.HudSize, 0.3f, 3f));
                EnsureFont();
                var root = new GameObject("Cue");
                root.transform.SetParent(_rig.transform, false);

                var shape = new GameObject("Shape");
                shape.transform.SetParent(root.transform, false);
                Material mat = null;
                MeshFilter mf = null;
                if (_arcMesh != null && _shapeTemplate != null)
                {
                    mf = shape.AddComponent(Il2CppType.Of<MeshFilter>()).TryCast<MeshFilter>();
                    var mr = shape.AddComponent(Il2CppType.Of<MeshRenderer>()).TryCast<MeshRenderer>();
                    mf.sharedMesh = _arcMesh;
                    mat = new Material(_shapeTemplate);
                    mr.sharedMaterial = mat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                }

                var label = MakeLabel(root.transform, "Label", TextAlignmentOptions.Center);
                return new Marker { Root = root, Shape = shape.transform, ShapeFilter = mf, ShapeMaterial = mat, Label = label };
            }
            catch (Exception e)
            {
                CueLog.Headline($"HUD marker build failed: {e.GetType().Name}: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// The two shapes, at unit radius so the marker's scale sets the radius. The band width
        /// and the tip are relative to that radius and multiplied by <c>hud_size</c>; both
        /// meshes are rebuilt when the size changes. Double-sided so nothing ever culls away.
        /// </summary>
        private static void EnsureShapeAssets(float scale)
        {
            if (_arcMesh == null || _thinCircleMesh == null || Mathf.Abs(scale - _meshScaleKey) > 0.001f)
            {
                _meshScaleKey = scale;
                // Edge-ring arc: ±10° of band, 1.8 % of the radius wide, with a small outward tip
                // (0.2.0: ±16°, 2.5 %).
                var arc = BuildArc(10f, 0.018f * scale, tipHeight: 0.04f * scale, tipHalfWidth: 0.022f * scale);
                if (_arcMesh != null) SwapMesh(_arcMesh, arc); else _arcMesh = arc;
                // The faint circle on a caller in view.
                var thin = BuildArc(180f, 0.06f * Mathf.Sqrt(scale), tipHeight: 0f, tipHalfWidth: 0f);
                if (_thinCircleMesh != null) SwapMesh(_thinCircleMesh, thin); else _thinCircleMesh = thin;
            }
            if (_shapeTemplate == null)
            {
                Shader shader = null;
                var name = "";
                var wantTop = Settings.HudOnTop;
                if (wantTop) { shader = Shader.Find("UI/Default"); name = "UI/Default"; }
                if (shader == null) { shader = Shader.Find("Sprites/Default"); name = "Sprites/Default"; }
                if (shader == null) { shader = Shader.Find("Unlit/Color"); name = "Unlit/Color"; }
                if (shader == null) { shader = Shader.Find("Unlit/Transparent"); name = "Unlit/Transparent"; }
                if (shader == null) { CueLog.Headline("HUD: no usable shader for markers; labels only."); return; }
                var mat = new Material(shader) { name = "VisualCues_Marker" };
                _onTop = false;
                if (wantTop && name == "UI/Default")
                {
                    try { mat.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always); mat.renderQueue = 4000; _onTop = true; }
                    catch (Exception e) { CueLog.Line($"HUD: depth-test switch failed ({e.GetType().Name}); markers can be covered by near walls."); }
                }
                _shapeTemplate = mat;
                if (!_materialLogged)
                {
                    _materialLogged = true;
                    CueLog.Line($"HUD markers use shader {name}{(_onTop ? ", drawn over everything" : ", depth-tested (near walls can cover them)")}.");
                }
            }
        }

        /// <summary>Copy geometry from a freshly built mesh into one that markers already reference.</summary>
        private static void SwapMesh(Mesh target, Mesh fresh)
        {
            try
            {
                target.Clear();
                target.vertices = fresh.vertices;
                target.uv = fresh.uv;
                target.triangles = fresh.triangles;
                target.RecalculateBounds();
                UnityEngine.Object.Destroy(fresh);
            }
            catch (Exception e) { CueLog.Line($"HUD mesh rebuild failed: {e.GetType().Name}"); }
        }

        /// <summary>
        /// A band of a unit-radius ring centred on +Y spanning ±<paramref name="halfDeg"/>,
        /// <paramref name="width"/> thick, plus an optional triangular tip on the outside at the
        /// centre of the arc. Both windings are emitted.
        /// </summary>
        private static Mesh BuildArc(float halfDeg, float width, float tipHeight, float tipHalfWidth)
        {
            var segments = Mathf.Max(6, Mathf.CeilToInt(halfDeg / 3f));
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            var ri = 1f - width * 0.5f;
            var ro = 1f + width * 0.5f;
            for (var i = 0; i <= segments; i++)
            {
                var a = (90f - halfDeg + 2f * halfDeg * i / segments) * Mathf.Deg2Rad;
                var cx = Mathf.Cos(a); var cy = Mathf.Sin(a);
                verts.Add(new Vector3(cx * ri, cy * ri, 0f)); uvs.Add(new Vector2((float)i / segments, 0f));
                verts.Add(new Vector3(cx * ro, cy * ro, 0f)); uvs.Add(new Vector2((float)i / segments, 1f));
            }
            for (var i = 0; i < segments; i++)
            {
                var b = i * 2;
                Quad(tris, b, b + 1, b + 3, b + 2);
            }
            if (tipHeight > 0f)
            {
                var b = verts.Count;
                verts.Add(new Vector3(-tipHalfWidth, ro - width * 0.25f, 0f)); uvs.Add(new Vector2(0f, 0f));
                verts.Add(new Vector3(tipHalfWidth, ro - width * 0.25f, 0f)); uvs.Add(new Vector2(1f, 0f));
                verts.Add(new Vector3(0f, ro + tipHeight, 0f)); uvs.Add(new Vector2(0.5f, 1f));
                tris.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 1 });
            }
            var mesh = new Mesh { name = tipHeight > 0f ? "VisualCues_Arc" : "VisualCues_Circle" };
            mesh.vertices = (Il2CppStructArray<Vector3>)verts.ToArray();
            mesh.uv = (Il2CppStructArray<Vector2>)uvs.ToArray();
            mesh.triangles = (Il2CppStructArray<int>)tris.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void Quad(List<int> tris, int a, int b, int c, int d)
        {
            tris.AddRange(new[] { a, b, c, a, c, d, a, c, b, a, d, c });
        }

        private static void EnsureFont()
        {
            if (Interop.Alive(_font) || Time.unscaledTime < _fontRetryAt) return;
            _fontRetryAt = Time.unscaledTime + 2f;
            try
            {
                // The game's UI is mostly TextMeshProUGUI on canvases, so any TMP_Text will do: the
                // font asset and its material work for a 3D TextMeshPro label too.
                foreach (var t in UnityEngine.Object.FindObjectsOfType<TMP_Text>(true))
                {
                    if (!Interop.Alive(t) || !Interop.Alive(t.font)) continue;
                    _font = t.font;
                    _fontMaterial = t.fontSharedMaterial;
                    CueLog.Line($"HUD font captured from `{Interop.ScenePath(t.transform)}` ({_font.name}).");
                    break;
                }
            }
            catch (Exception e) { CueLog.Line($"HUD font search failed: {e.GetType().Name}"); }
        }

        private static TextMeshPro MakeLabel(Transform parent, string name, TextAlignmentOptions align)
        {
            try
            {
                var go = new GameObject(name);
                go.transform.SetParent(parent, false);
                var tmp = go.AddComponent(Il2CppType.Of<TextMeshPro>()).TryCast<TextMeshPro>();
                if (tmp == null) { UnityEngine.Object.Destroy(go); return null; }
                if (Interop.Alive(_font)) tmp.font = _font;
                if (Interop.Alive(_fontMaterial)) tmp.fontSharedMaterial = _fontMaterial;
                tmp.fontSize = 0.3f;
                tmp.alignment = align;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.richText = false;
                tmp.rectTransform.sizeDelta = new Vector2(2f, 0.2f);
                tmp.rectTransform.pivot = new Vector2(0.5f, 0.5f);
                tmp.text = "";
                if (Settings.HudOnTop)
                {
                    try
                    {
                        // fontMaterial (not fontSharedMaterial) is this label's own instance.
                        var m = tmp.fontMaterial;
                        m.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);
                        m.renderQueue = 4001;
                    }
                    catch { }
                }
                var r = go.GetComponent<Renderer>();
                if (Interop.Alive(r)) { r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; }
                return tmp;
            }
            catch (Exception e)
            {
                CueLog.Line($"HUD label build failed: {e.GetType().Name}: {e.Message}");
                return null;
            }
        }

        private static void SafeSetActive(GameObject go, bool on)
        {
            try { if (Interop.Alive(go) && go.activeSelf != on) go.SetActive(on); } catch { }
        }

        private static void SafeDestroy(GameObject go)
        {
            try { if (Interop.Alive(go)) UnityEngine.Object.Destroy(go); } catch { }
        }

        public static string Describe() => $"head={_headSource}, markers pooled {Markers.Count}, markers {(_shapeTemplate == null ? "none" : _onTop ? "on top" : "depth-tested")}, font {(Interop.Alive(_font) ? _font.name : "none")}";
    }
}
