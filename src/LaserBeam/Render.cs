using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace LaserBeam
{
    /// <summary>
    /// Vector maths on plain floats. Il2CppInterop runs most methods and operators of Unity's
    /// value types through il2cpp_runtime_invoke, which boxes the result on the il2cpp heap, so
    /// the per-frame path touches only the fields of Vector3, Quaternion and Matrix4x4.
    /// </summary>
    public static class M
    {
        public static Vector3 V(float x, float y, float z) { Vector3 v = default; v.x = x; v.y = y; v.z = z; return v; }
        public static Vector3 Add(Vector3 a, Vector3 b) => V(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 Sub(Vector3 a, Vector3 b) => V(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 Mul(Vector3 a, float s) => V(a.x * s, a.y * s, a.z * s);
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) => V(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public static float Len(Vector3 a) => MathF.Sqrt(Dot(a, a));
        public static bool Finite(Vector3 a) => float.IsFinite(a.x) && float.IsFinite(a.y) && float.IsFinite(a.z);

        public static Vector3 Norm(Vector3 a)
        {
            var l = Len(a);
            return l > 1e-8f ? Mul(a, 1f / l) : V(0f, 0f, 1f);
        }

        /// <summary>q * (0, 0, 1).</summary>
        public static Vector3 Forward(Quaternion q) =>
            V(2f * (q.x * q.z + q.w * q.y), 2f * (q.y * q.z - q.w * q.x), 1f - 2f * (q.x * q.x + q.y * q.y));

        /// <summary>The x and y axes <see cref="Frame"/> uses for a z axis <paramref name="dir"/>.</summary>
        public static void Basis(Vector3 dir, out Vector3 x, out Vector3 y)
        {
            var up = MathF.Abs(dir.y) < 0.99f ? V(0f, 1f, 0f) : V(1f, 0f, 0f);
            x = Norm(Cross(up, dir));
            y = Cross(dir, x);
        }

        /// <summary>A matrix whose z axis is <paramref name="dir"/> (unit), at <paramref name="pos"/>, uniformly scaled.</summary>
        public static Matrix4x4 Frame(Vector3 pos, Vector3 dir, float scale)
        {
            var up = MathF.Abs(dir.y) < 0.99f ? V(0f, 1f, 0f) : V(1f, 0f, 0f);
            var x = Norm(Cross(up, dir));
            var y = Cross(dir, x);
            Matrix4x4 m = default;
            m.m00 = x.x * scale; m.m10 = x.y * scale; m.m20 = x.z * scale;
            m.m01 = y.x * scale; m.m11 = y.y * scale; m.m21 = y.z * scale;
            m.m02 = dir.x * scale; m.m12 = dir.y * scale; m.m22 = dir.z * scale;
            m.m03 = pos.x; m.m13 = pos.y; m.m23 = pos.z; m.m33 = 1f;
            return m;
        }

        public static Color32 C32(float r, float g, float b, float a)
        {
            Color32 c = default;
            c.r = (byte)Math.Clamp((int)(r * 255f + 0.5f), 0, 255);
            c.g = (byte)Math.Clamp((int)(g * 255f + 0.5f), 0, 255);
            c.b = (byte)Math.Clamp((int)(b * 255f + 0.5f), 0, 255);
            c.a = (byte)Math.Clamp((int)(a * 255f + 0.5f), 0, 255);
            return c;
        }

        public static string F(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###}, {2:0.###})", v.x, v.y, v.z);
        public static string F(Color c) => string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###}, {2:0.###}, {3:0.###})", c.r, c.g, c.b, c.a);
    }

    /// <summary>
    /// The beam's material and the halo's, on one shader chosen from the shaders the game has
    /// loaded (the mod cannot ship an asset bundle), plus their two small generated textures.
    /// </summary>
    public static class Look
    {
        public static Material BeamMaterial, HaloMaterial;
        public static string ShaderName = "none";
        private static Texture2D _beamTex, _haloTex;
        private static string _builtFor;
        private static bool _listed;
        private static double _nextRetry;

        /// <summary>Shaders tried by `shader = auto`, best first, with the reason.</summary>
        private static readonly (string name, string why)[] Preferred =
        {
            ("Vertigo/FX/Particle/Particle Unlit Addative", "the game's own additive particle shader, so it renders in both eyes like the game's effects"),
            ("Vertigo/FX/Particle/Particle Unlit Addative DoubleSided", "the double-sided variant of the game's additive particle shader"),
            ("Vertigo/FX/Particle/Particle Unlit AddBlend", "another of the game's additive particle shaders"),
            ("Legacy Shaders/Particles/Additive", "Unity's legacy additive particle shader"),
            ("Sprites/Default", "Unity's built-in sprite shader (alpha blended, not additive), which supports single-pass instanced stereo"),
        };

        private static readonly string[] Interesting = { "add", "particle", "unlit", "beam", "laser", "line", "tracer", "sprite", "glow", "dot", "fx" };

        /// <summary>Logs the loaded shaders that could draw a beam. Once per session, at the first scene.</summary>
        public static void ListCandidates(string when)
        {
            if (_listed) return;
            _listed = true;
            try
            {
                var all = Resources.FindObjectsOfTypeAll<Shader>();
                var names = new List<string>();
                for (var i = 0; i < all.Length; i++)
                {
                    var s = all[i];
                    if (s == null) continue;
                    var n = s.name;
                    var lower = n.ToLowerInvariant();
                    foreach (var k in Interesting)
                        if (lower.Contains(k)) { names.Add(n); break; }
                }
                names.Sort(StringComparer.Ordinal);
                Log.Line($"shader: {all.Length} shaders loaded {when}; {names.Count} could draw a beam: {string.Join(", ", names.ConvertAll(x => "`" + x + "`"))}");
            }
            catch (Exception e) { Log.Fail("listing the loaded shaders", e); }
        }

        /// <summary>True when the materials exist for the current `shader` setting. Builds them when needed.</summary>
        public static bool Ready()
        {
            var want = Settings.Current.Shader;
            // ReferenceEquals: Unity's == goes through an interop call; Validate() catches a destroyed material once a second.
            if (!ReferenceEquals(BeamMaterial, null) && _builtFor == want) return true;
            if (Clock.Now < _nextRetry) return false;
            _nextRetry = Clock.Now + 5.0;
            try { Build(want); }
            catch (Exception e) { Log.Fail("building the beam material", e); BeamMaterial = null; HaloMaterial = null; }
            return !ReferenceEquals(BeamMaterial, null);
        }

        /// <summary>Called once a second: the shader can go away with a scene's bundle.</summary>
        public static void Validate()
        {
            try
            {
                if (ReferenceEquals(BeamMaterial, null)) return;
                if (BeamMaterial == null || BeamMaterial.shader == null)
                {
                    Log.Line("shader: the beam material or its shader was destroyed; choosing again");
                    BeamMaterial = null; HaloMaterial = null; _builtFor = null; _nextRetry = 0;
                }
            }
            catch (Exception e) { Log.Fail("checking the beam material", e); BeamMaterial = null; }
        }

        private static void Build(string want)
        {
            _listed = false;
            ListCandidates("when the first beam was needed");
            Shader shader = null;
            var why = "";
            if (!string.Equals(want, "auto", StringComparison.OrdinalIgnoreCase))
            {
                shader = FindLoaded(want);
                why = "named in settings.txt";
                if (!Usable(shader, out var reason))
                {
                    Log.Headline($"shader: `{want}` from settings.txt cannot be used ({reason}); falling back to auto");
                    shader = null;
                }
            }
            if (shader == null)
            {
                var tried = new StringBuilder();
                foreach (var p in Preferred)
                {
                    var s = FindLoaded(p.name);
                    if (Usable(s, out var reason)) { shader = s; why = p.why; break; }
                    tried.Append($"`{p.name}` {reason}; ");
                }
                if (tried.Length > 0) Log.Line($"shader: skipped {tried.ToString().TrimEnd(' ', ';')}");
            }
            if (shader == null)
            {
                Log.Headline("shader: no usable shader is loaded yet; no beam is drawn. Trying again in 5 s.");
                return;
            }

            _beamTex ??= MakeAtlas();
            _haloTex ??= MakeTexture(32, 32, true);

            try
            {
                if (BeamMaterial != null) UnityEngine.Object.Destroy(BeamMaterial);
                if (HaloMaterial != null) UnityEngine.Object.Destroy(HaloMaterial);
            }
            catch (Exception e) { Log.Fail("destroying the previous beam material", e); }
            BeamMaterial = MakeMaterial(shader, _beamTex, "LaserBeam beam");
            HaloMaterial = MakeMaterial(shader, _haloTex, "LaserBeam halo");
            ShaderName = shader.name;
            _builtFor = want;
            Log.Headline($"shader: chose `{shader.name}` ({why}); render queue {BeamMaterial.renderQueue}, {shader.passCount} pass(es)");
            LogProperties(shader);
        }

        private static Shader FindLoaded(string name)
        {
            var all = Resources.FindObjectsOfTypeAll<Shader>();
            for (var i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].name == name) return all[i];
            return Shader.Find(name);
        }

        private static bool Usable(Shader s, out string reason)
        {
            if (s == null) { reason = "is not loaded"; return false; }
            if (!s.isSupported) { reason = "is not supported"; return false; }
            if (s.passCount < 1) { reason = "has no pass"; return false; }
            if (s.FindPropertyIndex("_MainTex") < 0) { reason = "has no _MainTex"; return false; }
            reason = "ok";
            return true;
        }

        private static Material MakeMaterial(Shader shader, Texture2D tex, string name)
        {
            var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
            m.SetTexture("_MainTex", tex);
            // The colour and the fades come in through the vertex colours. Every colour property is
            // set to neutral: white, except a legacy _TintColor, which those shaders double.
            var n = shader.GetPropertyCount();
            for (var i = 0; i < n; i++)
            {
                if (shader.GetPropertyType(i) != ShaderPropertyType.Color) continue;
                var p = shader.GetPropertyName(i);
                if (p.IndexOf("Emission", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var v = p.IndexOf("Tint", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.5f : 1f;
                Color c = default; c.r = v; c.g = v; c.b = v; c.a = v;
                m.SetColor(p, c);
            }
            if (m.renderQueue < 3000) m.renderQueue = 3000;
            return m;
        }

        private static void LogProperties(Shader s)
        {
            try
            {
                var sb = new StringBuilder();
                var n = s.GetPropertyCount();
                for (var i = 0; i < n; i++)
                {
                    var t = s.GetPropertyType(i);
                    sb.Append(i == 0 ? "" : ", ").Append(s.GetPropertyName(i)).Append(' ').Append(t);
                    if (t == ShaderPropertyType.Float || t == ShaderPropertyType.Range)
                        sb.Append(" = ").Append(s.GetPropertyDefaultFloatValue(i).ToString("0.###", CultureInfo.InvariantCulture));
                }
                Log.Line($"shader: `{s.name}` properties: {sb}");
            }
            catch (Exception e) { Log.Fail("listing the shader's properties", e); }
        }

        /// <summary>
        /// A soft profile: a bright narrow centre on a wider falloff, zero at the edge. The beam
        /// texture varies across u only; the halo texture is radial. Grey scale with alpha equal
        /// to the brightness, so additive and alpha-blended shaders both give a soft edge.
        /// </summary>
        /// <summary>
        /// The beam material's texture, 64 x 32: the left half is a round soft speck (the dust
        /// motes), the right half the beam's cross profile, constant along v. See BeamMesh for the
        /// uv ranges used.
        /// </summary>
        private static Texture2D MakeAtlas()
        {
            const int w = 64, h = 32;
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = "LaserBeam atlas", hideFlags = HideFlags.HideAndDontSave };
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            var px = new Il2CppStructArray<Color32>(w * h);
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                float p;
                if (x < 32)
                {
                    var u = (x + 0.5f) / 32f * 2f - 1f;
                    var v = (y + 0.5f) / 32f * 2f - 1f;
                    var r = MathF.Sqrt(u * u + v * v);
                    p = MathF.Exp(-r * r * 16f) * 0.8f + MathF.Exp(-r * r * 5f) * 0.2f;
                    p *= Math.Clamp((1f - r) * 5f, 0f, 1f);
                }
                else
                {
                    var r = MathF.Abs((x - 32 + 0.5f) / 32f * 2f - 1f);
                    p = MathF.Exp(-r * r * 14f) * 0.7f + MathF.Exp(-r * r * 4f) * 0.3f;
                    p *= Math.Clamp((1f - r) * 6f, 0f, 1f);
                }
                p = Math.Clamp(p, 0f, 1f);
                px[y * w + x] = M.C32(p, p, p, p);
            }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        private static Texture2D MakeTexture(int w, int h, bool radial)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = radial ? "LaserBeam halo" : "LaserBeam profile", hideFlags = HideFlags.HideAndDontSave };
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            var px = new Il2CppStructArray<Color32>(w * h);
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var u = (x + 0.5f) / w * 2f - 1f;
                var v = (y + 0.5f) / h * 2f - 1f;
                var r = radial ? MathF.Sqrt(u * u + v * v) : MathF.Abs(u);
                float p;
                if (radial) p = MathF.Exp(-r * r * 9f) * 0.6f + MathF.Exp(-r * r * 3f) * 0.4f;
                else p = MathF.Exp(-r * r * 14f) * 0.7f + MathF.Exp(-r * r * 4f) * 0.3f;
                var edge = Math.Clamp((1f - r) * 6f, 0f, 1f);
                p = Math.Clamp(p * edge, 0f, 1f);
                px[y * w + x] = M.C32(p, p, p, p);
            }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }
    }

    /// <summary>
    /// One beam's mesh, in the beam's own frame (z along the beam from the emitter):
    ///   - three crossed planes for the glow and three for the core, each a strip of 52 stations
    ///     at fixed distances from the emitter (dense near the gun, sparse far away), drawn from
    ///     both sides. Each station's brightness and width come from the haze noise, sampled at
    ///     the station's world position so the patches stay in the air while the gun moves, the
    ///     fog, smoke effects the beam crosses, the ambient light and the view angle;
    ///   - up to 32 dust motes, each three small crossed quads, at fixed world points for their
    ///     short lifetime. A mote shows only while the beam passes through its point.
    /// The vertex count is fixed; unused stations and motes are collapsed to a point. All arrays
    /// are allocated once and rewritten each frame.
    /// </summary>
    public sealed class BeamMesh
    {
        private const int Near = 4;
        private const int Stations = 52;
        private const int Planes = 6;                  // 0..2 glow, 3..5 core
        private const int BeamVerts = Planes * Stations * 2;
        private const int MaxMotes = 32;
        private const int MoteVerts = MaxMotes * 12;   // three quads of four
        private const int Verts = BeamVerts + MoteVerts;

        // uv ranges in the atlas (Look.MakeAtlas): beam profile on the right, speck on the left
        private const float BeamU0 = 33f / 64f, BeamU1 = 63f / 64f, BeamV = 0.5f;
        private const float MoteU0 = 0.5f / 64f, MoteU1 = 31.5f / 64f, MoteV0 = 0.5f / 32f, MoteV1 = 31.5f / 32f;

        private const float InvCell = 1f / 0.8f;       // haze patches about 0.8 m across

        public readonly Mesh Mesh;
        private readonly Il2CppStructArray<Vector3> _pos = new Il2CppStructArray<Vector3>(Verts);
        private readonly Il2CppStructArray<Color32> _col = new Il2CppStructArray<Color32>(Verts);

        private static readonly float[] D = new float[Stations];
        private static float _tableFadeIn = -1f;
        private static readonly float[] Cos = new float[Planes], Sin = new float[Planes];

        // motes
        private readonly Vector3[] _mPos = new Vector3[MaxMotes];
        private readonly double[] _mBorn = new double[MaxMotes];
        private readonly float[] _mLife = new float[MaxMotes];
        private readonly float[] _mSize = new float[MaxMotes];
        private readonly bool[] _mAlive = new bool[MaxMotes];
        private int _mNext;
        private float _spawnAcc;
        private double _last;

        // results of the last Update, for the stats and the halo
        public float LastMedium, LastSmokeEnd;
        public bool LastInSmoke;
        public int LastMotes;

        static BeamMesh()
        {
            for (var p = 0; p < Planes; p++)
            {
                var a = (p % 3) * MathF.PI / 3f + (p >= 3 ? MathF.PI / 6f : 0f);
                Cos[p] = MathF.Cos(a); Sin[p] = MathF.Sin(a);
            }
        }

        public BeamMesh()
        {
            Mesh = new Mesh { name = "LaserBeam beam", hideFlags = HideFlags.HideAndDontSave };
            Mesh.MarkDynamic();
            var uv = new Il2CppStructArray<Vector2>(Verts);
            for (var p = 0; p < Planes; p++)
            for (var s = 0; s < Stations; s++)
            {
                var i = (p * Stations + s) * 2;
                uv[i] = UV(BeamU0, BeamV); uv[i + 1] = UV(BeamU1, BeamV);
                _pos[i] = M.V(0f, 0f, s * 0.1f); _pos[i + 1] = M.V(0.001f, 0f, s * 0.1f);
            }
            for (var m = 0; m < MaxMotes * 3; m++)
            {
                var i = BeamVerts + m * 4;
                uv[i] = UV(MoteU0, MoteV0); uv[i + 1] = UV(MoteU1, MoteV0); uv[i + 2] = UV(MoteU0, MoteV1); uv[i + 3] = UV(MoteU1, MoteV1);
            }
            var tris = new Il2CppStructArray<int>(Planes * (Stations - 1) * 12 + MaxMotes * 3 * 12);
            var k = 0;
            for (var p = 0; p < Planes; p++)
            for (var s = 0; s < Stations - 1; s++)
            {
                var i0 = (p * Stations + s) * 2;
                k = Quad(tris, k, i0, i0 + 1, i0 + 2, i0 + 3);
            }
            for (var m = 0; m < MaxMotes * 3; m++)
            {
                var i0 = BeamVerts + m * 4;
                k = Quad(tris, k, i0, i0 + 1, i0 + 2, i0 + 3);
            }
            Mesh.vertices = _pos;
            Mesh.uv = uv;
            Mesh.colors32 = _col;
            Mesh.triangles = tris;
        }

        private static Vector2 UV(float u, float v) { Vector2 r = default; r.x = u; r.y = v; return r; }

        /// <summary>Two triangles each way for the quad a b / c d (a, b along one edge).</summary>
        private static int Quad(Il2CppStructArray<int> t, int k, int a, int b, int c, int d)
        {
            t[k++] = a; t[k++] = c; t[k++] = b;
            t[k++] = b; t[k++] = c; t[k++] = d;
            t[k++] = a; t[k++] = b; t[k++] = c;
            t[k++] = b; t[k++] = d; t[k++] = c;
            return k;
        }

        private static void EnsureTable(float fadeIn)
        {
            if (fadeIn == _tableFadeIn) return;
            _tableFadeIn = fadeIn;
            var f = Math.Max(fadeIn, 0.01f);
            for (var i = 0; i < Near; i++) D[i] = f * i / (Near - 1);
            for (var i = Near; i < Stations; i++) D[i] = D[i - 1] + 0.12f + 0.08f * D[i - 1];   // about 61 m at the last station
        }

        private static float Smooth(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        /// <summary>Haze density noise, 0..1, at a world point. Two octaves, drifting slowly.</summary>
        private static float Haze(float x, float y, float z, float t, bool twoOctaves)
        {
            var qx = x * InvCell + 0.09f * t;
            var qy = y * InvCell + 0.025f * t;
            var qz = z * InvCell + 0.06f * t;
            var n = Noise.Value(qx, qy, qz);
            if (twoOctaves) n = 0.65f * n + 0.35f * Noise.Value(qx * 2.3f + 17.1f, qy * 2.3f + 3.7f, qz * 2.3f + 9.2f);
            return Smooth((n - 0.2f) / 0.6f);
        }

        /// <summary>
        /// Rewrites the mesh for a beam of <paramref name="length"/> metres from
        /// <paramref name="e"/> along <paramref name="dir"/> (unit). <paramref name="fadeOut"/>
        /// fades it to nothing at the far end (no hit).
        /// </summary>
        public void Update(Vector3 e, Vector3 dir, float length, bool fadeOut, Color colour, Settings s, double now)
        {
            EnsureTable(s.FadeIn);
            M.Basis(dir, out var bx, out var by);
            var k = Math.Min(s.Scatter, 1f);           // scales every response; 0 = the 0.1.0 beam
            var scatter = s.Scatter;
            var inSmoke = s.SmokeResponse > 0f && k > 0f && Medium.BeginBeam(e, M.Add(e, M.Mul(dir, length))) > 0;
            var fog = Medium.FogTerm * s.FogResponse * k;
            var light = 1f + (Medium.Light - 1f) * k;
            var haveCam = Medium.HaveCamera;
            var cam = Medium.CameraPos;
            var fadeIn = Math.Min(s.FadeIn, length * 0.3f);
            var t = (float)(now % 4096.0);
            var b = s.Brightness;
            var va = s.ViewAngle * k;

            // Core: the laser colour lifted towards white; glow: the plain colour.
            var cr = colour.r + (1f - colour.r) * 0.45f;
            var cg = colour.g + (1f - colour.g) * 0.45f;
            var cb = colour.b + (1f - colour.b) * 0.45f;

            // Glow planes sample the haze 5 cm to the side, each its own way, so the patches look soft across the beam.
            float o0x = 0, o0y = 0, o0z = 0, o1x = 0, o1y = 0, o1z = 0, o2x = 0, o2y = 0, o2z = 0;
            Offset(0, bx, by, ref o0x, ref o0y, ref o0z);
            Offset(1, bx, by, ref o1x, ref o1y, ref o1z);
            Offset(2, bx, by, ref o2x, ref o2y, ref o2z);

            float medSum = 0f, medNearSum = 0f;
            int medN = 0, medNearN = 0;
            var smokeEnd = 0f;
            var done = false;

            for (var st = 0; st < Stations; st++)
            {
                if (done) { Collapse(st, length); continue; }
                var d = D[st];
                if (d >= length || st == Stations - 1) { d = length; done = true; }

                var px = e.x + dir.x * d; var py = e.y + dir.y * d; var pz = e.z + dir.z * d;
                var p = M.V(px, py, pz);
                var smoke = inSmoke ? Medium.SmokeAt(p) * s.SmokeResponse * k : 0f;
                if (done) smokeEnd = smoke;
                var med = 1f + fog + smoke;
                medSum += med; medN++;
                if (d < 5f) { medNearSum += med; medNearN++; }

                // Patches fade into an even average far from the viewer, where they would only shimmer.
                var dv = d + 0.3f;
                var viewF = 1f;
                if (haveCam)
                {
                    var vx = px - cam.x; var vy = py - cam.y; var vz = pz - cam.z;
                    dv = MathF.Sqrt(vx * vx + vy * vy + vz * vz);
                    if (va > 0f && dv > 1e-3f)
                    {
                        var c = Math.Max((vx * dir.x + vy * dir.y + vz * dir.z) / dv, 0f);
                        var c2 = c * c;
                        var vf = 1f + va * (1.5f * c2 * c2 - 0.5f);
                        viewF = 1f + (vf - 1f) * Smooth(dv / 1.5f);   // not near your eyes: no glare bar from the gun
                    }
                }
                var detail = 1f - Smooth((dv - 8f) / 20f);

                var a = fadeIn > 1e-4f ? Smooth(d / fadeIn) : 1f;
                a *= 0.12f + 0.88f * MathF.Exp(-d / Math.Max(s.FadeDistance, 0.1f) * 1.1f);
                if (fadeOut) { var u = 1f - d / Math.Max(length, 1e-3f); a *= u * u; }
                a *= b * light * viewF;

                float n0 = 0.5f, n1 = 0.5f, n2 = 0.5f, n3 = 0.5f;
                if (scatter > 0f)
                {
                    n0 = 0.5f + (Haze(px, py, pz, t, true) - 0.5f) * detail;
                    n1 = 0.5f + (Haze(px + o0x, py + o0y, pz + o0z, t, false) - 0.5f) * detail;
                    n2 = 0.5f + (Haze(px + o1x, py + o1y, pz + o1z, t, false) - 0.5f) * detail;
                    n3 = 0.5f + (Haze(px + o2x, py + o2y, pz + o2z, t, false) - 0.5f) * detail;
                }
                var smokeC = Math.Min(smoke, 1f);
                var coreF = Math.Max((1f - scatter) + scatter * (0.45f + 0.55f * med * (0.5f + 1.0f * n0)), 0f);
                var coreA = Math.Min(a * coreF * (1f - 0.3f * smokeC), 2f);
                var hwCore = 0.5f * (s.Width + s.WidthPerMetre * d) * (1f + 0.15f * Math.Min(smoke, 2f));
                var hwGlow = 0.5f * (s.GlowWidth + 2f * s.WidthPerMetre * d) * (1f + k * (0.25f * fog + 0.9f * Math.Min(smoke, 1.5f)));
                var glowBase = a * s.Glow * (1f + 0.6f * Math.Min(smoke, 2f));

                var cCore = M.C32(cr * coreA, cg * coreA, cb * coreA, coreA);
                for (var pl = 0; pl < Planes; pl++)
                {
                    Color32 c;
                    float hw;
                    if (pl >= 3) { c = cCore; hw = hwCore; }
                    else
                    {
                        var n = pl == 0 ? n1 : pl == 1 ? n2 : n3;
                        var gf = Math.Max((1f - scatter) + scatter * (0.3f + 0.7f * med * (0.35f + 1.3f * n)), 0f);
                        var ga = Math.Min(glowBase * gf, 2f);
                        c = M.C32(colour.r * ga, colour.g * ga, colour.b * ga, ga);
                        hw = hwGlow;
                    }
                    var i = (pl * Stations + st) * 2;
                    _pos[i] = M.V(-Cos[pl] * hw, -Sin[pl] * hw, d);
                    _pos[i + 1] = M.V(Cos[pl] * hw, Sin[pl] * hw, d);
                    _col[i] = c; _col[i + 1] = c;
                }
            }

            LastMedium = medN > 0 ? medSum / medN : 1f;
            LastInSmoke = inSmoke;
            LastSmokeEnd = smokeEnd;
            var medNear = medNearN > 0 ? medNearSum / medNearN : 1f + fog;
            LastMotes = UpdateMotes(e, dir, bx, by, length, colour, s, now, k, light, medNear, cr, cg, cb);

            Mesh.vertices = _pos;   // also recalculates the bounds
            Mesh.colors32 = _col;
        }

        private static void Offset(int plane, Vector3 bx, Vector3 by, ref float x, ref float y, ref float z)
        {
            const float r = 0.05f;
            x = (bx.x * Cos[plane] + by.x * Sin[plane]) * r;
            y = (bx.y * Cos[plane] + by.y * Sin[plane]) * r;
            z = (bx.z * Cos[plane] + by.z * Sin[plane]) * r;
        }

        private void Collapse(int st, float length)
        {
            Color32 zero = default;
            var p = M.V(0f, 0f, length);
            for (var pl = 0; pl < Planes; pl++)
            {
                var i = (pl * Stations + st) * 2;
                _pos[i] = p; _pos[i + 1] = p;
                _col[i] = zero; _col[i + 1] = zero;
            }
        }

        private int UpdateMotes(Vector3 e, Vector3 dir, Vector3 bx, Vector3 by, float length, Color colour, Settings s, double now,
                                float k, float light, float medNear, float cr, float cg, float cb)
        {
            var dt = (float)Math.Clamp(now - _last, 0.0, 0.05);
            _last = now;
            var amount = s.Motes * k;
            var range = Math.Min(length, 5f);
            if (amount > 0f && range > 0.3f)
            {
                // About three visible per metre near you at the defaults, more in fog and smoke.
                var rate = amount * 26f * (range / 5f) * (0.6f + 0.4f * Math.Min(medNear, 3f));
                _spawnAcc = Math.Min(_spawnAcc + rate * dt, 4f);
                while (_spawnAcc >= 1f)
                {
                    _spawnAcc -= 1f;
                    var m = _mNext;
                    _mNext = (_mNext + 1) % MaxMotes;
                    var d = 0.2f + (range - 0.2f) * MathF.Pow(Noise.Rand(), 1.4f);
                    var r = Noise.Rand() * 0.6f * 0.5f * s.GlowWidth;
                    var ang = Noise.Rand() * MathF.PI * 2f;
                    var ca = MathF.Cos(ang) * r; var sa = MathF.Sin(ang) * r;
                    _mPos[m] = M.V(e.x + dir.x * d + bx.x * ca + by.x * sa, e.y + dir.y * d + bx.y * ca + by.y * sa, e.z + dir.z * d + bx.z * ca + by.z * sa);
                    _mBorn[m] = now;
                    _mLife[m] = 0.18f + 0.45f * Noise.Rand();
                    _mSize[m] = 0.004f + 0.003f * Noise.Rand();
                    _mAlive[m] = true;
                }
            }
            else _spawnAcc = 0f;

            var shown = 0;
            for (var m = 0; m < MaxMotes; m++)
            {
                var weight = 0f;
                float lx = 0, ly = 0, lz = 0;
                if (_mAlive[m])
                {
                    var age = (float)(now - _mBorn[m]);
                    if (age > _mLife[m] || amount <= 0f) _mAlive[m] = false;
                    else
                    {
                        var w = M.Sub(_mPos[m], e);
                        lx = M.Dot(w, bx); ly = M.Dot(w, by); lz = M.Dot(w, dir);
                        if (lz > 0.05f && lz < length)
                        {
                            var rad = 0.5f * (s.GlowWidth + 2f * s.WidthPerMetre * lz) + 0.003f;
                            var rr = (lx * lx + ly * ly) / (rad * rad);
                            var env = MathF.Sin(MathF.PI * age / _mLife[m]);
                            weight = env * env * env * MathF.Exp(-rr) * MathF.Exp(-lz / 8f)
                                   * s.Brightness * light * 1.6f * (0.7f + 0.3f * Math.Min(medNear, 3f)) * Math.Min(amount, 1.5f);
                        }
                    }
                }
                var i = BeamVerts + m * 12;
                if (weight < 0.004f)
                {
                    Color32 zero = default;
                    for (var j = 0; j < 12; j++) { _pos[i + j] = M.V(0f, 0f, 0f); _col[i + j] = zero; }
                    continue;
                }
                shown++;
                var sz = _mSize[m] * (1f + 0.12f * lz);
                var cw = Math.Min(weight, 2f);
                var col = M.C32(cr * cw, cg * cw, cb * cw, cw);
                // xy, xz and yz quads around the speck
                _pos[i + 0] = M.V(lx - sz, ly - sz, lz); _pos[i + 1] = M.V(lx + sz, ly - sz, lz); _pos[i + 2] = M.V(lx - sz, ly + sz, lz); _pos[i + 3] = M.V(lx + sz, ly + sz, lz);
                _pos[i + 4] = M.V(lx - sz, ly, lz - sz); _pos[i + 5] = M.V(lx + sz, ly, lz - sz); _pos[i + 6] = M.V(lx - sz, ly, lz + sz); _pos[i + 7] = M.V(lx + sz, ly, lz + sz);
                _pos[i + 8] = M.V(lx, ly - sz, lz - sz); _pos[i + 9] = M.V(lx, ly + sz, lz - sz); _pos[i + 10] = M.V(lx, ly - sz, lz + sz); _pos[i + 11] = M.V(lx, ly + sz, lz + sz);
                for (var j = 0; j < 12; j++) _col[i + j] = col;
            }
            return shown;
        }
    }

    /// <summary>A unit quad in the xy plane, both sides, with one vertex colour.</summary>
    public sealed class HaloMesh
    {
        public readonly Mesh Mesh;
        private readonly Il2CppStructArray<Color32> _col = new Il2CppStructArray<Color32>(4);
        private Color32 _last;

        public HaloMesh()
        {
            Mesh = new Mesh { name = "LaserBeam halo", hideFlags = HideFlags.HideAndDontSave };
            var pos = new Il2CppStructArray<Vector3>(4);
            pos[0] = M.V(-0.5f, -0.5f, 0f); pos[1] = M.V(0.5f, -0.5f, 0f); pos[2] = M.V(-0.5f, 0.5f, 0f); pos[3] = M.V(0.5f, 0.5f, 0f);
            var uv = new Il2CppStructArray<Vector2>(4);
            Vector2 a = default, b = default, c = default, d = default;
            b.x = 1f; c.y = 1f; d.x = 1f; d.y = 1f;
            uv[0] = a; uv[1] = b; uv[2] = c; uv[3] = d;
            var tris = new Il2CppStructArray<int>(12);
            int[] t = { 0, 2, 1, 1, 2, 3, 0, 1, 2, 1, 3, 2 };
            for (var i = 0; i < 12; i++) tris[i] = t[i];
            Mesh.vertices = pos;
            Mesh.uv = uv;
            Mesh.colors32 = _col;
            Mesh.triangles = tris;
        }

        public void SetColour(Color colour, float strength)
        {
            var c = M.C32(colour.r * strength, colour.g * strength, colour.b * strength, strength);
            if (c.r == _last.r && c.g == _last.g && c.b == _last.b && c.a == _last.a) return;
            _last = c;
            for (var i = 0; i < 4; i++) _col[i] = c;
            Mesh.colors32 = _col;
        }
    }
}
