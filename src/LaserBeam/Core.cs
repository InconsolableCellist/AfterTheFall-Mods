using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppVertigo.Snowbreed;
using LaserBeam;
using MelonLoader;
using UnityEngine;
using ClientGun = Il2CppVertigo.Snowbreed.Client.Gun;
using PositionRotation = Il2Cpp.PositionRotation;

[assembly: MelonInfo(typeof(Core), "LaserBeam", "0.2.0", "Foxipso")]
[assembly: MelonGame("Vertigo Games", "AfterTheFall")]

namespace LaserBeam
{
    /// <summary>
    /// Draws a soft beam of light from a gun's laser emitter to the dot the game draws.
    ///
    /// Two render-only Harmony postfixes on Vertigo.Snowbreed.GunLaserPointerView:
    ///   - DrawLaserPointer(distance, position, normal) records where the game put the dot;
    ///   - OnUpdate() (the per-frame callback that calls it) draws the beam, so a frame on which
    ///     the async raycast had no fresh result still gets the beam to the last dot (for 0.1 s),
    ///     and a laser that hits nothing gets a short beam that fades out.
    /// The game runs OnUpdate only while the gun has the laser attachment, the laser setting is
    /// on and the gun is grabbed locally and visible, so the beam follows the same rules.
    ///
    /// Purely local: nothing is sent, nothing of the game's state is written, no object is
    /// created in a scene (the beam is a Graphics.DrawMesh call). Every entry point catches its
    /// own exceptions and logs to UserData\LaserBeam\log.md, never to Unity's log.
    /// </summary>
    public class Core : MelonMod
    {
        public const string Version = "0.2.0";
        public static MelonLogger.Instance Logger;

        public override void OnInitializeMelon()
        {
            Logger = LoggerInstance;
            Log.Open();
            Log.Headline($"LaserBeam {Version}: a beam of light from a gun's laser to its dot, scattering in the air, fog and smoke around it. Local and visual only: nothing is sent and no game value changes.");
            Log.Line($"files: settings `{Settings.FilePath}`, log `{Log.FilePath}`");
            Settings.Poll(true);
            try { Patches.Install(HarmonyInstance); }
            catch (Exception e) { Log.Fail("installing the patches (the interop types may have changed after a game update)", e); }
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            try
            {
                Log.Line($"scene initialized: `{sceneName}` (build index {buildIndex})");
                Look.ListCandidates($"at the first scene (`{sceneName}`)");
                Medium.OnScene(sceneName);
            }
            catch (Exception e) { Log.Fail("OnSceneWasInitialized", e); }
        }

        public override void OnUpdate()
        {
            try
            {
                Clock.Frame++;
                Stats.EndFrame();
                if (Settings.Poll()) Look.Validate();
                Views.Tick();
                if (Patches.Installed && Settings.Current.Enabled)
                {
                    var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    Medium.Tick();
                    Stats.MediumTicksThisFrame += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                }
            }
            catch (Exception e) { Log.Fail("OnUpdate", e); }
        }

        public override void OnApplicationQuit()
        {
            try { Stats.Report(true); } catch { }
            Log.Close();
        }
    }

    /// <summary>Counters for the line every 30 s.</summary>
    public static class Stats
    {
        public static int BeamsThisFrame;
        public static long TicksThisFrame;
        private static int _frames, _framesWithBeam, _maxBeams, _beams, _fresh, _held, _noHit, _dots;
        private static long _ticks, _maxTicks;
        private static float _maxMismatch;
        private static int _stale, _smokeBeams, _medN, _motes, _maxMotes;
        private static double _medSum;
        private static long _mediumTicks, _maxMediumTicks;
        public static long MediumTicksThisFrame;
        private static double _next = 30.0, _windowStart;

        public static void Beam(bool fresh, bool held, bool noHit)
        {
            BeamsThisFrame++;
            _beams++;
            if (fresh) _fresh++;
            if (held) _held++;
            if (noHit) _noHit++;
        }

        public static void Dot() => _dots++;
        public static void Stale() => _stale++;

        public static void Medium(float med, bool inSmoke, int motes)
        {
            _medSum += med;
            _medN++;
            if (inSmoke) _smokeBeams++;
            _motes += motes;
            if (motes > _maxMotes) _maxMotes = motes;
        }
        public static void Mismatch(float m) { if (m > _maxMismatch) _maxMismatch = m; }

        public static void EndFrame()
        {
            _frames++;
            if (BeamsThisFrame > 0) _framesWithBeam++;
            if (BeamsThisFrame > _maxBeams) _maxBeams = BeamsThisFrame;
            _ticks += TicksThisFrame;
            if (TicksThisFrame > _maxTicks) _maxTicks = TicksThisFrame;
            BeamsThisFrame = 0;
            TicksThisFrame = 0;
            _mediumTicks += MediumTicksThisFrame;
            if (MediumTicksThisFrame > _maxMediumTicks) _maxMediumTicks = MediumTicksThisFrame;
            MediumTicksThisFrame = 0;
            if (Clock.Now >= _next) Report(false);
        }

        public static void Report(bool final)
        {
            var now = Clock.Now;
            var secs = Math.Max(now - _windowStart, 1e-3);
            var withBeam = Math.Max(_framesWithBeam, 1);
            Log.Line(string.Format(CultureInfo.InvariantCulture,
                "stats{0}: {1} frames in {2:0} s ({3:0} fps), {4} with a beam; beams per frame avg {5:0.##} max {6}; " +
                "beams {7} (to a fresh dot {8}, held over a raycast gap {9}, no hit {10}); dots drawn by the game {11}; " +
                "time in the patches per frame with a beam avg {12:0.0} us max {13:0.0} us; emitter-to-dot vs game distance max diff {14:0.###} m; " +
                "views {15}; shader `{16}`; " +
                "medium: avg density {18:0.##} (1 is clear air), beams inside smoke {19}, fog term {20:0.##}, light factor {21:0.##}, smoke candidates shown {22}, motes visible avg {23:0.#} max {24}, stale dots corrected {25}, " +
                "medium upkeep per frame avg {26:0.0} us max {27:0.0} us; failures: {17}",
                final ? " (final)" : "", _frames, secs, _frames / secs, _framesWithBeam, _framesWithBeam > 0 ? (double)_beams / withBeam : 0.0, _maxBeams,
                _beams, _fresh, _held, _noHit, _dots,
                _framesWithBeam > 0 ? Clock.Micros(_ticks) / withBeam : 0.0, Clock.Micros(_maxTicks), _maxMismatch,
                Views.Count, Look.ShaderName, Log.FailureSummary(),
                _medN > 0 ? _medSum / _medN : 0.0, _smokeBeams, LaserBeam.Medium.FogTerm, LaserBeam.Medium.Light, LaserBeam.Medium.ActiveVolumes(),
                _medN > 0 ? (double)_motes / _medN : 0.0, _maxMotes, _stale,
                _frames > 0 ? Clock.Micros(_mediumTicks) / _frames : 0.0, Clock.Micros(_maxMediumTicks)));
            _frames = _framesWithBeam = _maxBeams = _beams = _fresh = _held = _noHit = _dots = 0;
            _ticks = _maxTicks = 0;
            _maxMismatch = 0f;
            _stale = _smokeBeams = _medN = _motes = _maxMotes = 0;
            _medSum = 0;
            _mediumTicks = _maxMediumTicks = 0;
            _windowStart = now;
            _next = now + 30.0;
        }
    }

    /// <summary>What the mod keeps per GunLaserPointerView, keyed by its native pointer.</summary>
    public sealed class View
    {
        public IntPtr Ptr, GunPtr, PosRotPtr, MaterialPtr;
        public PositionRotation PosRot;
        public Material DotMaterial;
        public BeamMesh Beam;
        public HaloMesh Halo;
        public Color Colour;
        public bool HasColour;
        public Vector3 HitPos, HitNormal;
        public float HitDistance;
        public double HitTime = -1;
        public bool Fresh, HitValid = true;
        public float Seed;
        public float DotScale = 0.02f, DotScaleOverDistance;
        public float DotMeshSize = 1f;
        public double LastActive;
        public double NextColourPoll;
        public int Checks;
        public string Name = "?";
    }

    public static unsafe class Views
    {
        private static readonly Dictionary<IntPtr, View> All = new Dictionary<IntPtr, View>();
        private static readonly List<IntPtr> Drop = new List<IntPtr>();
        private static readonly Stack<BeamMesh> FreeBeams = new Stack<BeamMesh>();
        private static readonly Stack<HaloMesh> FreeHalos = new Stack<HaloMesh>();
        private static double _nextTick;
        private static int _seen;
        private static Color _lastColour;
        private static bool _haveColour;

        public static int Count => All.Count;

        public static View Get(IntPtr ptr)
        {
            if (All.TryGetValue(ptr, out var v)) return v;
            v = new View { Ptr = ptr };
            All[ptr] = v;
            return v;
        }

        /// <summary>Once a second: forget views not active for 10 s, check the material.</summary>
        public static void Tick()
        {
            var now = Clock.Now;
            if (now < _nextTick) return;
            _nextTick = now + 1.0;
            Look.Validate();
            Drop.Clear();
            foreach (var kv in All)
                if (now - kv.Value.LastActive > 10.0) Drop.Add(kv.Key);
            foreach (var p in Drop)
            {
                var v = All[p];
                if (v.Beam != null) FreeBeams.Push(v.Beam);
                if (v.Halo != null) FreeHalos.Push(v.Halo);
                All.Remove(p);
            }
        }

        /// <summary>
        /// Reads the view's gun and emitter pointers (raw field reads, no interop wrapper unless
        /// one changed). Logs the view the first time it is seen.
        /// </summary>
        public static bool Refresh(View v)
        {
            var gun = *(IntPtr*)((byte*)v.Ptr + Patches.OffGun);
            if (gun == IntPtr.Zero) return false;
            var mat = *(IntPtr*)((byte*)v.Ptr + Patches.OffMaterial);
            var pr = *(IntPtr*)((byte*)gun + Patches.OffLaserPose);
            if (pr == IntPtr.Zero) return false;
            var changed = gun != v.GunPtr;
            if (pr != v.PosRotPtr) { v.PosRotPtr = pr; v.PosRot = new PositionRotation(pr); }
            if (mat != v.MaterialPtr) { v.MaterialPtr = mat; v.DotMaterial = mat == IntPtr.Zero ? null : new Material(mat); v.NextColourPoll = 0; }
            if (changed)
            {
                v.GunPtr = gun;
                v.Checks = 0;
                if (!v.Fresh) v.HitTime = -1;   // never draw to a hit recorded for another gun
                v.Seed = (gun.ToInt64() & 0xFFFF) * 0.013f;
                v.DotScale = *(float*)((byte*)v.Ptr + Patches.OffScale);
                v.DotScaleOverDistance = *(float*)((byte*)v.Ptr + Patches.OffScaleOverDistance);
                FirstSeen(v);
            }
            v.Beam ??= FreeBeams.Count > 0 ? FreeBeams.Pop() : new BeamMesh();
            v.Halo ??= FreeHalos.Count > 0 ? FreeHalos.Pop() : new HaloMesh();
            if (Clock.Now >= v.NextColourPoll) PollColour(v);
            return true;
        }

        private static void FirstSeen(View v)
        {
            _seen++;
            string gunName = "?", parent = "none", local = "?", dot = "?";
            try
            {
                var g = new ClientGun(v.GunPtr);
                var b = g.Behaviour;
                gunName = b != null ? b.gameObject.name : g.ToString();
            }
            catch (Exception e) { gunName = $"? ({e.GetType().Name})"; }
            try
            {
                var p = v.PosRot.Parent;
                parent = p != null ? $"`{p.name}` under `{(p.parent != null ? p.parent.name : "-")}`" : "none (pose given in world space or by a parent PositionRotation)";
                local = M.F(v.PosRot.LocalPosition);
            }
            catch (Exception e) { parent = $"? ({e.GetType().Name})"; }
            try
            {
                if (v.DotMaterial != null)
                {
                    var sh = v.DotMaterial.shader;
                    dot = $"material `{v.DotMaterial.name}`, shader `{(sh != null ? sh.name : "none")}`, queue {v.DotMaterial.renderQueue}";
                }
                var meshPtr = *(IntPtr*)((byte*)v.Ptr + Patches.OffMesh);
                if (meshPtr != IntPtr.Zero)
                {
                    var mesh = new Mesh(meshPtr);
                    var ext = mesh.bounds.extents;
                    v.DotMeshSize = Math.Max(Math.Max(ext.x, ext.y), 1e-3f) * 2f;
                    dot += $", mesh `{mesh.name}` size {v.DotMeshSize:0.###}";
                }
            }
            catch (Exception e) { dot += $" ({e.GetType().Name} reading it)"; }
            Log.Line(string.Format(CultureInfo.InvariantCulture,
                "laser view #{0} first seen: gun `{1}`; emitter pose source Gun.LaserPointerPositionRotation, parent {2}, local position {3}; dot {4}, scale {5:0.####} + {6:0.####} per metre",
                _seen, gunName, parent, local, dot, v.DotScale, v.DotScaleOverDistance));
            v.Name = gunName;
        }

        private static void PollColour(View v)
        {
            v.NextColourPoll = Clock.Now + 1.0;
            try
            {
                if (v.DotMaterial == null) { if (!v.HasColour) { v.Colour = Fallback(); v.HasColour = true; } return; }
                var c = v.DotMaterial.color;
                var changed = !v.HasColour || Math.Abs(c.r - v.Colour.r) + Math.Abs(c.g - v.Colour.g) + Math.Abs(c.b - v.Colour.b) > 0.01f;
                v.Colour = c;
                v.HasColour = true;
                if (changed && (!_haveColour || Math.Abs(c.r - _lastColour.r) + Math.Abs(c.g - _lastColour.g) + Math.Abs(c.b - _lastColour.b) > 0.01f))
                {
                    Log.Line($"colour: {(_haveColour ? "changed to" : "first")} {M.F(c)} (the dot material's colour, gun `{v.Name}`)");
                    _lastColour = c;
                    _haveColour = true;
                }
            }
            catch (Exception e) { Log.Fail("reading the dot's colour", e); if (!v.HasColour) { v.Colour = Fallback(); v.HasColour = true; } }
        }

        private static Color Fallback() { Color c = default; c.r = 1f; c.g = 0.1f; c.b = 0.1f; c.a = 1f; return c; }
    }

    public static class Patches
    {
        public static int OffGun, OffMaterial, OffMesh, OffScale, OffScaleOverDistance, OffLaserPose;
        public static bool Installed, Disabled;
        private static int _failures;
        private static int _checksLogged;

        // From the 2026-11-22 dump: each RVA belongs to exactly one method.
        private const long DumpRvaDraw = 0x2197C00, DumpRvaUpdate = 0x2197610;

        public static void Install(HarmonyLib.Harmony harmony)
        {
            var cls = Il2CppClassPointerStore<GunLaserPointerView>.NativeClassPtr;
            var gunCls = Il2CppClassPointerStore<ClientGun>.NativeClassPtr;
            if (cls == IntPtr.Zero || gunCls == IntPtr.Zero) { Log.Headline("patch: OFF, GunLaserPointerView or Gun is not in the game; nothing is drawn"); return; }

            OffGun = Field(cls, "gun", 0x50);
            OffMaterial = Field(cls, "material", 0x38);
            OffMesh = Field(cls, "mesh", 0x30);
            OffScale = Field(cls, "scale", 0x44);
            OffScaleOverDistance = Field(cls, "scaleOverDistance", 0x48);
            OffLaserPose = Field(gunCls, "<LaserPointerPositionRotation>k__BackingField", 0x4E8);
            if (OffGun <= 0 || OffMaterial <= 0 || OffMesh <= 0 || OffScale <= 0 || OffScaleOverDistance <= 0 || OffLaserPose <= 0)
            {
                Log.Headline("patch: OFF, a field the mod reads is missing (see the field lines above); nothing is drawn");
                return;
            }

            var draw = AccessTools.Method(typeof(GunLaserPointerView), "DrawLaserPointer");
            var update = AccessTools.Method(typeof(GunLaserPointerView), "OnUpdate");
            if (draw == null || update == null) { Log.Headline($"patch: OFF, GunLaserPointerView.{(draw == null ? "DrawLaserPointer" : "OnUpdate")} is not in the interop assembly; nothing is drawn"); return; }

            var baseAddr = GameAssemblyBase();
            var nDraw = NativePointer(cls, "DrawLaserPointer", 3);
            var nUpdate = NativePointer(cls, "OnUpdate", 0);
            var stub = NativePointer(Il2CppClassPointerStore<Il2CppSystem.Object>.NativeClassPtr, ".ctor", 0);
            var rDraw = nDraw.ToInt64() - baseAddr;
            var rUpdate = nUpdate.ToInt64() - baseAddr;
            Log.Line($"patch: native DrawLaserPointer RVA 0x{rDraw:X} (dump 0x{DumpRvaDraw:X}, 1 method at that RVA in the dump), OnUpdate RVA 0x{rUpdate:X} (dump 0x{DumpRvaUpdate:X}, 1 method), the empty-method stub 0x{stub.ToInt64() - baseAddr:X}");
            if (nDraw == IntPtr.Zero || nUpdate == IntPtr.Zero) { Log.Headline("patch: OFF, a native method address is unknown; nothing is drawn"); return; }
            if (nDraw == stub || nUpdate == stub || nDraw == nUpdate) { Log.Headline("patch: OFF, a target shares its native address with another method; patching it would patch that one too. Nothing is drawn"); return; }
            if (rDraw != DumpRvaDraw || rUpdate != DumpRvaUpdate)
                Log.Headline("patch: the game changed since the dump of 2026-11-22 (RVAs differ). The targets are not the empty stub, so they are patched; regenerate the dump and check how many methods share each RVA.");

            harmony.Patch(draw, postfix: new HarmonyMethod(typeof(Patches).GetMethod(nameof(DrawPostfix))));
            harmony.Patch(update, postfix: new HarmonyMethod(typeof(Patches).GetMethod(nameof(UpdatePostfix))));
            Installed = true;
            Log.Headline("patch: installed postfixes on GunLaserPointerView.DrawLaserPointer and GunLaserPointerView.OnUpdate");
        }

        private static int Field(IntPtr cls, string name, int dumpOffset)
        {
            var f = IL2CPP.il2cpp_class_get_field_from_name(cls, name);
            if (f == IntPtr.Zero) { Log.Line($"patch: field `{name}` NOT FOUND"); return -1; }
            var off = (int)IL2CPP.il2cpp_field_get_offset(f);
            if (off != dumpOffset) Log.Line($"patch: field `{name}` at 0x{off:X} (the dump had 0x{dumpOffset:X})");
            return off;
        }

        private static IntPtr NativePointer(IntPtr klass, string name, int argc)
        {
            if (klass == IntPtr.Zero) return IntPtr.Zero;
            var mi = IL2CPP.il2cpp_class_get_method_from_name(klass, name, argc);
            return mi == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(mi);
        }

        private static long GameAssemblyBase()
        {
            try
            {
                foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
                    if (string.Equals(m.ModuleName, "GameAssembly.dll", StringComparison.OrdinalIgnoreCase)) return m.BaseAddress.ToInt64();
            }
            catch (Exception e) { Log.Fail("finding GameAssembly.dll", e); }
            return 0;
        }

        /// <summary>The game drew its dot at <paramref name="position"/> (the hit point, before its small offset along the normal).</summary>
        public static void DrawPostfix(GunLaserPointerView __instance, float distance, Vector3 position, Vector3 normal)
        {
            if (Disabled || !Settings.Current.Enabled) return;
            var t0 = Stopwatch.GetTimestamp();
            try
            {
                var v = Views.Get(__instance.Pointer);
                v.HitPos = position;
                v.HitNormal = normal;
                v.HitDistance = distance;
                v.HitTime = Clock.Now;
                v.Fresh = true;
                Stats.Dot();
            }
            catch (Exception e) { Failed("recording the dot", e); }
            Stats.TicksThisFrame += Stopwatch.GetTimestamp() - t0;
        }

        /// <summary>
        /// The game's per-frame laser callback ran. <paramref name="__result"/> is false when the
        /// laser is not shown (no attachment, setting off, gun not held or not visible).
        /// </summary>
        public static void UpdatePostfix(GunLaserPointerView __instance, bool __result)
        {
            if (Disabled || !__result || !Settings.Current.Enabled) return;
            var t0 = Stopwatch.GetTimestamp();
            try { Draw(Views.Get(__instance.Pointer)); }
            catch (Exception e) { Failed("drawing the beam", e); }
            Stats.TicksThisFrame += Stopwatch.GetTimestamp() - t0;
        }

        private const double Hold = 0.1;

        private static void Draw(View v)
        {
            var now = Clock.Now;
            v.LastActive = now;
            if (!Views.Refresh(v) || !Look.Ready()) { v.Fresh = false; return; }
            var s = Settings.Current;

            var emitter = v.PosRot.Position;   // one interop call (the boxed Vector3 return)
            if (!M.Finite(emitter)) { v.Fresh = false; return; }

            var fresh = v.Fresh;
            v.Fresh = false;
            var hit = v.HitTime >= 0 && (fresh || now - v.HitTime < Hold);
            Vector3 dir;
            float length;
            var stale = false;
            if (hit)
            {
                var d = M.Sub(v.HitPos, emitter);
                length = M.Len(d);
                dir = length > 1e-4f ? M.Mul(d, 1f / length) : M.V(0f, 0f, 1f);
                if (fresh)
                {
                    var mismatch = MathF.Abs(length - v.HitDistance);
                    Stats.Mismatch(mismatch);
                    // The game sometimes draws its dot once at a hit left over from before the gun was
                    // grabbed again (0.1.0 logged 3.99 m to the dot against a ray of 1.78 m). A dot whose
                    // distance disagrees with the game's own ray distance is not used: the beam goes
                    // along the emitter's forward direction for the game's distance instead, without a halo.
                    var tolerance = 0.1f + 0.15f * v.HitDistance;
                    stale = mismatch > tolerance;
                    v.HitValid = !stale;
                    if (stale)
                    {
                        Stats.Stale();
                        var rot = v.PosRot.Rotation;   // a second interop call, only on such frames
                        dir = M.Norm(M.Forward(rot));
                        length = v.HitDistance;
                        v.HitPos = M.Add(emitter, M.Mul(dir, length));
                    }
                    if ((v.Checks < 3 || stale) && _checksLogged < 24)
                    {
                        v.Checks++;
                        _checksLogged++;
                        Log.Line(string.Format(CultureInfo.InvariantCulture,
                            "check `{0}`: emitter {1}, dot {2}, emitter-to-dot {3:0.###} m, the game's ray distance {4:0.###} m{5}",
                            v.Name, M.F(emitter), M.F(v.HitPos), M.Len(M.Sub(v.HitPos, emitter)), v.HitDistance,
                            stale ? string.Format(CultureInfo.InvariantCulture, " (STALE dot: {0:0.###} m off, tolerance {1:0.###} m; beam drawn along the emitter's forward direction)", mismatch, tolerance) : ""));
                    }
                }
                if (length < 0.02f) return;
            }
            else
            {
                if (s.NoHitLength <= 0f) return;
                var rot = v.PosRot.Rotation;   // a second interop call, only when nothing is hit
                dir = M.Norm(M.Forward(rot));
                length = s.NoHitLength;
            }
            if (!M.Finite(dir)) return;

            v.Beam.Update(emitter, dir, length, !hit, v.Colour, s, now);
            Graphics.DrawMesh(v.Beam.Mesh, M.Frame(emitter, dir, 1f), Look.BeamMaterial, 0, null, 0, null, false, false);

            if (hit && v.HitValid && s.Halo > 0f && !ReferenceEquals(Look.HaloMaterial, null))
            {
                var n = M.Norm(v.HitNormal);
                var dotSize = (v.DotScale + v.HitDistance * v.DotScaleOverDistance) * v.DotMeshSize;
                var size = Math.Clamp(dotSize * 3.5f, 0.01f, 1.5f);
                var offset = 0.005f + 0.001f * v.HitDistance;   // half the game's dot offset: between the surface and the dot
                // A slight flicker, as laser speckle does, and a brighter halo in smoke.
                var k = Math.Min(s.Scatter, 1f);
                var speckle = 1f - 0.12f * k + 0.24f * k * Noise.Value((float)(now % 4096.0) * 7f, v.Seed, 0.5f);
                var smoke = 1f + 0.8f * Math.Min(v.Beam.LastSmokeEnd, 2f);
                v.Halo.SetColour(v.Colour, s.Halo * s.Brightness * speckle * smoke);
                Graphics.DrawMesh(v.Halo.Mesh, M.Frame(M.Add(v.HitPos, M.Mul(n, offset)), n, size), Look.HaloMaterial, 0, null, 0, null, false, false);
            }
            Stats.Medium(v.Beam.LastMedium, v.Beam.LastInSmoke, v.Beam.LastMotes);
            Stats.Beam(fresh, hit && !fresh, !hit);
        }

        private static void Failed(string what, Exception e)
        {
            var n = Log.Fail(what, e);
            if (++_failures >= 50 && !Disabled)
            {
                Disabled = true;
                Log.Headline($"OFF: {_failures} failures in the patches; the mod stops drawing for this session (the game's dot is unaffected)");
            }
        }
    }
}
