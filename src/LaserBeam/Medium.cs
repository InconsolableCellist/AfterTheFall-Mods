using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LaserBeam
{
    /// <summary>
    /// What the air around the beam is like: the game's distance fog, smoke and dust effects the
    /// beam passes through, the ambient brightness, and the head camera's position. Searches for
    /// effects run at a scene load and then with back-off (2, 8, 30, 90 s, then every 180 s);
    /// each search only classifies renderers it has not seen before. Per frame the mod reads the
    /// state of at most 8 candidates through native calls (no boxing) and tests the beam against
    /// cached boxes.
    /// </summary>
    public static unsafe class Medium
    {
        // ---- results the beam reads
        /// <summary>0 in clear air; about 1 in moderate fog, up to 2 in thick fog.</summary>
        public static float FogTerm;
        /// <summary>Brightness factor from the ambient light: above 1 in the dark, below 1 in daylight.</summary>
        public static float Light = 1f;
        public static bool HaveCamera;
        public static Vector3 CameraPos;

        // ---- native calls
        private static delegate* unmanaged<IntPtr, Bounds*, void> _bounds;
        private static delegate* unmanaged<IntPtr, byte> _active;
        private static delegate* unmanaged<IntPtr, byte> _enabled;
        private static delegate* unmanaged<IntPtr, Vector3*, void> _position;
        private static int _cachedPtr = -1;
        private static bool _init;

        private struct Volume
        {
            public Renderer Rend;      // kept to hold the native object alive while we use it
            public GameObject Go;
            public IntPtr RendPtr, GoPtr;
            public float Weight;
            public string Name;
            public bool Active;
            public Vector3 Centre, InvExt, Min, Max;
        }

        private const int MaxVolumes = 96;
        private static readonly Volume[] Volumes = new Volume[MaxVolumes];
        private static int _count, _refreshCursor;
        private static readonly HashSet<IntPtr> Seen = new HashSet<IntPtr>();
        private static readonly int[] Hit = new int[16];
        private static int _hitCount;

        private static readonly double[] Backoff = { 2, 8, 30, 90 };
        private static int _searchIndex;
        private static double _sceneStart, _nextSearch = double.MaxValue, _nextSlow;
        private static string _scene = "?";
        private static bool _loggedFog;

        private static IntPtr _camTr;
        private static Transform _camTrWrapper;

        // ---- keywords: what marks a particle effect as something light scatters in
        private static readonly (string key, float weight)[] Keys =
        {
            ("smoke", 1f), ("steam", 0.8f), ("vapor", 0.8f), ("vapour", 0.8f), ("gas", 0.7f),
            ("mist", 0.6f), ("fog", 0.6f), ("haze", 0.6f), ("cloud", 0.5f), ("dust", 0.5f), ("snow", 0.15f),
        };
        private static readonly string[] Exclude = { "steamvr", "blood", "spark", "muzzle", "shell", "flash", "ui_", "/ui" };

        private static void Init()
        {
            _init = true;
            try
            {
                _bounds = (delegate* unmanaged<IntPtr, Bounds*, void>)IL2CPP.il2cpp_resolve_icall("UnityEngine.Renderer::get_bounds_Injected");
                _active = (delegate* unmanaged<IntPtr, byte>)IL2CPP.il2cpp_resolve_icall("UnityEngine.GameObject::get_activeInHierarchy");
                _enabled = (delegate* unmanaged<IntPtr, byte>)IL2CPP.il2cpp_resolve_icall("UnityEngine.Renderer::get_enabled");
                _position = (delegate* unmanaged<IntPtr, Vector3*, void>)IL2CPP.il2cpp_resolve_icall("UnityEngine.Transform::get_position_Injected");
                var f = IL2CPP.il2cpp_class_get_field_from_name(Il2CppClassPointerStore<UnityEngine.Object>.NativeClassPtr, "m_CachedPtr");
                if (f != IntPtr.Zero) _cachedPtr = (int)IL2CPP.il2cpp_field_get_offset(f);
                Log.Line($"medium: native calls bounds {(_bounds != null ? "ok" : "MISSING")}, activeInHierarchy {(_active != null ? "ok" : "MISSING")}, enabled {(_enabled != null ? "ok" : "MISSING")}, position {(_position != null ? "ok" : "MISSING")}, m_CachedPtr offset {_cachedPtr}");
            }
            catch (Exception e) { Log.Fail("resolving the native calls", e); }
        }

        /// <summary>True when the Unity object behind the il2cpp pointer still exists.</summary>
        private static bool Alive(IntPtr p) => p != IntPtr.Zero && _cachedPtr > 0 && *(IntPtr*)((byte*)p + _cachedPtr) != IntPtr.Zero;

        public static void OnScene(string name)
        {
            if (!_init) Init();
            _scene = name;
            _sceneStart = Clock.Now;
            _searchIndex = 0;
            _nextSearch = _sceneStart + Backoff[0];
            _nextSlow = 0;
            _loggedFog = false;
            _count = 0;
            _refreshCursor = 0;
            for (var i = 0; i < MaxVolumes; i++) Volumes[i] = default;
            Seen.Clear();
            _camTr = IntPtr.Zero;
            _camTrWrapper = null;
        }

        /// <summary>Once per frame, from Core.OnUpdate.</summary>
        public static void Tick()
        {
            if (!_init) Init();
            var now = Clock.Now;
            if (now >= _nextSearch)
            {
                _searchIndex++;
                _nextSearch = now + (_searchIndex < Backoff.Length ? Backoff[_searchIndex] - Backoff[_searchIndex - 1] : 180.0);
                Search();
            }
            if (now >= _nextSlow) { _nextSlow = now + 2.0; ReadFogAndLight(); FindCamera(); }
            RefreshSome(8);
            ReadCamera();
        }

        // ---------------------------------------------------------------- camera

        private static void FindCamera()
        {
            try
            {
                if (_camTr != IntPtr.Zero && Alive(_camTr)) return;
                _camTr = IntPtr.Zero; _camTrWrapper = null; HaveCamera = false;
                var cam = Camera.main;
                if (cam == null) return;
                _camTrWrapper = cam.transform;
                _camTr = _camTrWrapper.Pointer;
                Log.Line($"medium: head camera `{cam.name}` for the view-angle factor");
            }
            catch (Exception e) { Log.Fail("finding the head camera", e); }
        }

        private static void ReadCamera()
        {
            if (_camTr == IntPtr.Zero || _position == null || !Alive(_camTr)) { HaveCamera = false; return; }
            Vector3 v;
            _position(_camTr, &v);
            CameraPos = v;
            HaveCamera = M.Finite(v);
        }

        // ---------------------------------------------------------------- fog and light

        private static void ReadFogAndLight()
        {
            try
            {
                float start = 0, end = 0, fogY = 0, fogTop = 0, fogBottom = 0;
                Color top = default, bottom = default;
                var have = false;
                try
                {
                    var p = Il2CppVertigo.Snowbreed.VertigoShaderHelper.fogParams;
                    if (p != null && p.Length >= 13)
                    {
                        fogY = p[0]; fogTop = p[1];
                        top.r = p[2]; top.g = p[3]; top.b = p[4]; top.a = p[5];
                        fogBottom = p[6];
                        bottom.r = p[7]; bottom.g = p[8]; bottom.b = p[9]; bottom.a = p[10];
                        start = p[11]; end = p[12];
                        have = true;
                    }
                }
                catch (Exception e) { Log.Fail("reading the game's fog (VertigoShaderHelper.fogParams)", e); }

                var unityFog = RenderSettings.fog;
                var mode = unityFog ? RenderSettings.fogMode : FogMode.Linear;
                var density = unityFog ? RenderSettings.fogDensity : 0f;
                var uStart = unityFog ? RenderSettings.fogStartDistance : 0f;
                var uEnd = unityFog ? RenderSettings.fogEndDistance : 0f;
                var ambient = RenderSettings.ambientLight;

                float term = 0f;
                if (have && end > start) term += Math.Clamp(25f / Math.Max(end - start, 5f), 0f, 2f);
                if (unityFog)
                {
                    if (mode == FogMode.Linear) { if (uEnd > uStart) term += Math.Clamp(25f / Math.Max(uEnd - uStart, 5f), 0f, 2f); }
                    else term += Math.Clamp(density * 40f, 0f, 2f);
                }
                FogTerm = Math.Clamp(term, 0f, 2f);

                // The fog colour follows the sky in this game's scenes; take the brighter of it and the ambient colour.
                var fogLum = have ? 0.5f * (Lum(top) + Lum(bottom)) : 0f;
                var lum = Math.Max(Lum(ambient), fogLum);
                var r = Settings.Current.LightResponse;
                Light = Math.Clamp(1f + r * (0.3f - lum) * 1.6f, 0.55f, 1.6f);

                if (!_loggedFog)
                {
                    _loggedFog = true;
                    Log.Line(string.Format(CultureInfo.InvariantCulture,
                        "fog in `{0}`: game fog {1} (fogY {2:0.##}, top y {3:0.##} colour {4}, bottom y {5:0.##} colour {6}, distance {7:0.#} to {8:0.#} m); Unity fog {9} (mode {10}, density {11:0.####}, {12:0.#} to {13:0.#} m); ambient {14}; fog term {15:0.##}, light factor {16:0.##} (luminance {17:0.###})",
                        _scene, have ? "read" : "not read", fogY, fogTop, M.F(top), fogBottom, M.F(bottom), start, end,
                        unityFog ? "on" : "off", mode, density, uStart, uEnd, M.F(ambient), FogTerm, Light, lum));
                }
            }
            catch (Exception e) { Log.Fail("reading fog and ambient light", e); }
        }

        private static float Lum(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

        // ---------------------------------------------------------------- smoke and dust

        private static void Search()
        {
            var t0 = Stopwatch.GetTimestamp();
            int total = 0, fresh = 0, added = 0;
            var found = new List<string>();
            try
            {
                var psr = Resources.FindObjectsOfTypeAll<ParticleSystemRenderer>();
                total += psr.Length;
                for (var i = 0; i < psr.Length && _count < MaxVolumes; i++)
                {
                    var p = ElementPtr(psr.Pointer, i);
                    if (p == IntPtr.Zero || !Seen.Add(p)) continue;
                    fresh++;
                    var r = psr[i];
                    if (r == null) continue;
                    var go = r.gameObject;
                    var mat = r.sharedMaterial;
                    var shader = mat != null && mat.shader != null ? mat.shader.name : "";
                    if (Classify(go.name, mat != null ? mat.name : "", shader, out var w))
                        if (Add(r, go, w, $"`{go.name}` (particles, material `{(mat != null ? mat.name : "-")}`, shader `{shader}`, weight {w:0.##})")) { added++; found.Add(Volumes[_count - 1].Name); }
                }
            }
            catch (Exception e) { Log.Fail("searching particle effects", e); }
            try
            {
                var vfx = Resources.FindObjectsOfTypeAll<UnityEngine.VFX.VisualEffect>();
                total += vfx.Length;
                for (var i = 0; i < vfx.Length && _count < MaxVolumes; i++)
                {
                    var p = ElementPtr(vfx.Pointer, i);
                    if (p == IntPtr.Zero || !Seen.Add(p)) continue;
                    fresh++;
                    var v = vfx[i];
                    if (v == null) continue;
                    var go = v.gameObject;
                    var asset = v.visualEffectAsset;
                    var an = asset != null ? asset.name : "";
                    if (!Classify(go.name, an, "", out var w)) continue;
                    var r = go.GetComponent<Renderer>();
                    if (r == null) continue;
                    if (Add(r, go, w, $"`{go.name}` (visual effect `{an}`, weight {w:0.##})")) { added++; found.Add(Volumes[_count - 1].Name); }
                }
            }
            catch (Exception e) { Log.Fail("searching visual effects", e); }
            var ms = Clock.Micros(Stopwatch.GetTimestamp() - t0) / 1000.0;

            var sb = new StringBuilder();
            var shown = Math.Min(found.Count, 40);
            for (var i = 0; i < shown; i++) sb.Append(i == 0 ? "" : "; ").Append(found[i]);
            if (found.Count > shown) sb.Append($"; and {found.Count - shown} more");
            Log.Line(string.Format(CultureInfo.InvariantCulture,
                "smoke search #{0} in `{1}` at {2:0} s: {3} effects, {4} not seen before, {5} added (now {6} of {7}); took {8:0.0} ms{9}",
                _searchIndex, _scene, Clock.Now - _sceneStart, total, fresh, added, _count, MaxVolumes, ms, found.Count > 0 ? ": " + sb : ""));
        }

        /// <summary>Element i of an il2cpp reference array, without making a wrapper.</summary>
        private static IntPtr ElementPtr(IntPtr array, int i) => array == IntPtr.Zero ? IntPtr.Zero : *(IntPtr*)((byte*)array + 0x20 + i * IntPtr.Size);

        private static bool Classify(string a, string b, string c, out float weight)
        {
            weight = 0f;
            var s = (a + "|" + b + "|" + c).ToLowerInvariant();
            foreach (var x in Exclude) if (s.Contains(x)) return false;
            foreach (var k in Keys) if (s.Contains(k.key) && k.weight > weight) weight = k.weight;
            return weight > 0f;
        }

        private static bool Add(Renderer r, GameObject go, float w, string name)
        {
            if (_count >= MaxVolumes) return false;
            Volumes[_count++] = new Volume { Rend = r, Go = go, RendPtr = r.Pointer, GoPtr = go.Pointer, Weight = w, Name = name };
            return true;
        }

        /// <summary>Reads whether up to <paramref name="n"/> candidates are shown, and their boxes.</summary>
        private static void RefreshSome(int n)
        {
            if (_count == 0 || _bounds == null || _active == null) return;
            for (var k = 0; k < n && k < _count; k++)
            {
                _refreshCursor = (_refreshCursor + 1) % _count;
                ref var v = ref Volumes[_refreshCursor];
                v.Active = false;
                if (!Alive(v.RendPtr) || !Alive(v.GoPtr)) continue;
                if (_active(v.GoPtr) == 0) continue;
                if (_enabled != null && _enabled(v.RendPtr) == 0) continue;
                Bounds b;
                _bounds(v.RendPtr, &b);
                var e = b.m_Extents;
                if (!(e.x > 0.02f && e.y > 0.02f && e.z > 0.02f) || !M.Finite(e) || e.x > 500f || e.y > 500f || e.z > 500f) continue;
                v.Centre = b.m_Center;
                v.InvExt = M.V(1f / e.x, 1f / e.y, 1f / e.z);
                v.Min = M.Sub(b.m_Center, e);
                v.Max = M.Add(b.m_Center, e);
                v.Active = true;
            }
        }

        /// <summary>Picks the shown candidates whose box the segment crosses. Returns how many.</summary>
        public static int BeginBeam(Vector3 a, Vector3 b)
        {
            _hitCount = 0;
            for (var i = 0; i < _count && _hitCount < Hit.Length; i++)
            {
                ref var v = ref Volumes[i];
                if (v.Active && SegmentHitsBox(a, b, v.Min, v.Max)) Hit[_hitCount++] = i;
            }
            return _hitCount;
        }

        /// <summary>Smoke density at <paramref name="p"/> from the candidates BeginBeam picked: each is an ellipsoid inside its box.</summary>
        public static float SmokeAt(Vector3 p)
        {
            var s = 0f;
            for (var k = 0; k < _hitCount; k++)
            {
                ref var v = ref Volumes[Hit[k]];
                var qx = (p.x - v.Centre.x) * v.InvExt.x;
                var qy = (p.y - v.Centre.y) * v.InvExt.y;
                var qz = (p.z - v.Centre.z) * v.InvExt.z;
                var r2 = qx * qx + qy * qy + qz * qz;
                if (r2 >= 1f) continue;
                var f = 1f - r2;
                s += v.Weight * f * f;
            }
            return Math.Min(s, 3f);
        }

        public static int ActiveVolumes()
        {
            var n = 0;
            for (var i = 0; i < _count; i++) if (Volumes[i].Active) n++;
            return n;
        }

        private static bool SegmentHitsBox(Vector3 a, Vector3 b, Vector3 min, Vector3 max)
        {
            float t0 = 0f, t1 = 1f;
            return Slab(a.x, b.x - a.x, min.x, max.x, ref t0, ref t1)
                && Slab(a.y, b.y - a.y, min.y, max.y, ref t0, ref t1)
                && Slab(a.z, b.z - a.z, min.z, max.z, ref t0, ref t1);
        }

        private static bool Slab(float o, float d, float min, float max, ref float t0, ref float t1)
        {
            if (MathF.Abs(d) < 1e-7f) return o >= min && o <= max;
            var inv = 1f / d;
            var ta = (min - o) * inv;
            var tb = (max - o) * inv;
            if (ta > tb) (ta, tb) = (tb, ta);
            if (ta > t0) t0 = ta;
            if (tb < t1) t1 = tb;
            return t0 <= t1;
        }
    }

    /// <summary>Smooth 3D value noise and a small random generator, without allocations.</summary>
    public static class Noise
    {
        private static float Hash(int x, int y, int z)
        {
            unchecked
            {
                var h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(z * 83492791);
                h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15; h *= 0x27d4eb2du; h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }

        private static float S(float t) => t * t * (3f - 2f * t);

        /// <summary>0..1, smooth, period-free over any range the game uses.</summary>
        public static float Value(float x, float y, float z)
        {
            var fx = MathF.Floor(x); var fy = MathF.Floor(y); var fz = MathF.Floor(z);
            int ix = (int)fx, iy = (int)fy, iz = (int)fz;
            float tx = S(x - fx), ty = S(y - fy), tz = S(z - fz);
            var a = Lerp(Hash(ix, iy, iz), Hash(ix + 1, iy, iz), tx);
            var b = Lerp(Hash(ix, iy + 1, iz), Hash(ix + 1, iy + 1, iz), tx);
            var c = Lerp(Hash(ix, iy, iz + 1), Hash(ix + 1, iy, iz + 1), tx);
            var d = Lerp(Hash(ix, iy + 1, iz + 1), Hash(ix + 1, iy + 1, iz + 1), tx);
            return Lerp(Lerp(a, b, ty), Lerp(c, d, ty), tz);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;

        private static uint _state = 0x9E3779B9u;
        public static float Rand()
        {
            var x = _state;
            x ^= x << 13; x ^= x >> 17; x ^= x << 5;
            _state = x;
            return (x & 0xFFFFFF) / 16777216f;
        }
    }
}
