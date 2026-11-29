using System;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace CustomAvatars
{
    /// <summary>
    /// Cheap frame timing: the mod's own main-thread time per frame, split by part, and Unity's
    /// frame time, summed over 10 s and logged as one line. Costs two Stopwatch reads per timed
    /// block and no allocation per frame.
    /// </summary>
    public static class Perf
    {
        public enum Part
        {
            /// <summary>Your mirror avatar and the first-person avatar.</summary>
            Local,
            /// <summary>Other bodies' avatars.</summary>
            Others,
            /// <summary>Spring bones, inside Local and Others.</summary>
            Springs,
            /// <summary>Your gloves and the other bodies' gloves: reading, pairing.</summary>
            Hands,
            Face,
            Net,
            /// <summary>The once-a-second searches and bookkeeping: bodies, cameras, rig, avatar loading.</summary>
            Scans,
            Status,
            /// <summary>Writing log lines on the main thread, inside every other part.</summary>
            Logging,
            Count,
        }

        private static readonly string[] Names = { "local avatar", "other avatars", "springs (inside the avatars)", "hands", "face", "net", "scans", "status page", "logging (inside the others)" };
        private const int N = (int)Part.Count;
        private static readonly long[] Frame = new long[N], Sum = new long[N], Worst = new long[N];
        private static long _worstTotal, _sumTotal;
        private static int _frames, _over11, _over22, _mod2, _mod5;
        // The two garbage collectors: CoreCLR (the mod's own C# objects) and il2cpp's Boehm (the game's heap,
        // where every boxed value from an interop call lands).
        private static int _gc0, _gc1, _gc2;
        private static long _clrAllocated = -1, _clrAllocatedAtStart;
        private static long _il2cppUsed = -1, _il2cppGrowth, _il2cppDrops;
        private static int _il2cppCollections, _stalls, _stallsWithIl2cpp, _stallsWithClr;
        private static double _worstStall;
        private static bool _gcLogged;
        private static double _unitySum, _unityWorst;
        private static float _windowStart = -1f;
        private static int _mainThread = -1;
        private static int _lastGc0 = GC.CollectionCount(0), _lastGc1 = GC.CollectionCount(1), _lastGc2 = GC.CollectionCount(2);
        private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

        /// <summary>The mod's average main-thread ms per frame over the last full 10 s window.</summary>
        public static double AverageMs { get; private set; }
        public static double WorstMs { get; private set; }
        public static string LastLine { get; private set; } = "not measured yet";

        // ---- allocation counters
        // il2cpp: il2cpp_stats_get_value(IL2CPP_STAT_NEW_OBJECT_COUNT = 0) is a global counter of
        // objects created through il2cpp's Object::New (every box from an interop call goes there);
        // GameAssembly.dll increments it with `lock inc` in its allocation paths (disassembly). It
        // counts every thread, so a part's figure is an upper bound. CoreCLR:
        // GC.GetAllocatedBytesForCurrentThread, exact for the main thread.
        [System.Runtime.InteropServices.DllImport("GameAssembly", EntryPoint = "il2cpp_stats_get_value")]
        private static extern ulong StatsValue(int stat);
        private static int _objectsOk;   // 0 unknown, 1 works, -1 not available
        public static string CounterState { get; private set; } = "not probed";

        private static ulong Objects()
        {
            if (_objectsOk < 0) return 0;
            try { var v = StatsValue(0); if (_objectsOk == 0) { _objectsOk = 1; CounterState = "il2cpp object counter (il2cpp_stats_get_value) read"; } return v; }
            catch (Exception e) { _objectsOk = -1; CounterState = $"il2cpp object counter not available ({e.GetType().Name}); per-part il2cpp figures are 0"; return 0; }
        }

        public readonly struct Mark
        {
            public readonly long T;
            public readonly ulong O;
            public readonly long B;
            public Mark(long t, ulong o, long b) { T = t; O = o; B = b; }
        }

        public static Mark Begin() => new Mark(Stopwatch.GetTimestamp(), Objects(), GC.GetAllocatedBytesForCurrentThread());

        public static void End(Part p, Mark m)
        {
            var i = (int)p;
            Frame[i] += Stopwatch.GetTimestamp() - m.T;
            var o = Objects();
            if (o >= m.O) FrameObj[i] += (long)(o - m.O);
            FrameClr[i] += GC.GetAllocatedBytesForCurrentThread() - m.B;
        }

        // ---- sub-sections, measured only with log_verbose = on
        public enum Sub { Retarget, Correction, Fingers, Vanilla, BodySolve, Floor, Hider, GloveRead, Face, RemoteGloves,
                          HandTargets, FirstPersonSecond, SettingsFiles, AvatarLoad, Cameras, LocalRig, BodyScan, BodySync, BodyCheck, NetRead, Count }
        private static readonly string[] SubNames = { "retarget", "mirror correction", "fingers", "vanilla mesh and outline check", "first-person body IK", "floor and scale", "glove hider", "glove reads", "face drivers", "remote gloves",
                                                      "hand targets", "first person once a second", "settings files", "avatar loading", "cameras", "local rig", "body scan", "avatars on bodies", "avatar checks", "net session read" };
        private const int NS = (int)Sub.Count;
        private static readonly long[] SubTicks = new long[NS], SubObj = new long[NS], SubClr = new long[NS];
        /// <summary>Set once per frame from log_verbose.</summary>
        public static bool SubOn;

        public static Mark SubBegin() => SubOn ? Begin() : default;

        public static void SubEnd(Sub s, Mark m)
        {
            if (!SubOn || m.T == 0) return;
            var i = (int)s;
            SubTicks[i] += Stopwatch.GetTimestamp() - m.T;
            var o = Objects();
            if (o >= m.O) SubObj[i] += (long)(o - m.O);
            SubClr[i] += GC.GetAllocatedBytesForCurrentThread() - m.B;
        }

        private static readonly long[] FrameObj = new long[N], SumObj = new long[N], FrameClr = new long[N], SumClr = new long[N];
        private static ulong _windowObjects;

        /// <summary>From ModLog: time spent writing a line, counted only on the main thread.</summary>
        public static void Logging(long ticks)
        {
            if (Thread.CurrentThread.ManagedThreadId == _mainThread) Frame[(int)Part.Logging] += ticks;
        }

        /// <summary>At the start of OnUpdate: closes the previous frame.</summary>
        public static void EndFrame(float now, float unityDelta)
        {
            if (_mainThread < 0) _mainThread = Thread.CurrentThread.ManagedThreadId;
            if (_windowStart < 0f) { _windowStart = now; Array.Clear(Frame, 0, N); return; }
            long total = 0;
            for (var i = 0; i < N; i++)
            {
                var t = Frame[i];
                Sum[i] += t;
                if (t > Worst[i]) Worst[i] = t;
                if (i != (int)Part.Springs && i != (int)Part.Logging) total += t;
                Frame[i] = 0;
                SumObj[i] += FrameObj[i]; FrameObj[i] = 0;
                SumClr[i] += FrameClr[i]; FrameClr[i] = 0;
            }
            _sumTotal += total;
            if (total > _worstTotal) _worstTotal = total;
            var modMs = total * MsPerTick;
            if (modMs > 2.0) _mod2++;
            if (modMs > 5.0) _mod5++;
            _frames++;
            var ms = unityDelta * 1000.0;

            // Garbage collections that ended in the frame just finished. A drop of the il2cpp heap's
            // used size by more than 1 MB means its collector ran; a CoreCLR count rise means that one did.
            var g0 = GC.CollectionCount(0); var g1 = GC.CollectionCount(1); var g2 = GC.CollectionCount(2);
            var clrRan = g0 != _lastGc0;
            _gc0 += g0 - _lastGc0; _gc1 += g1 - _lastGc1; _gc2 += g2 - _lastGc2;
            _lastGc0 = g0; _lastGc1 = g1; _lastGc2 = g2;
            var il2cppRan = false;
            try
            {
                var used = Il2CppInterop.Runtime.IL2CPP.il2cpp_gc_get_used_size();
                if (_il2cppUsed >= 0)
                {
                    var d = used - _il2cppUsed;
                    if (d > 0) _il2cppGrowth += d;
                    else if (d < -(1L << 20)) { il2cppRan = true; _il2cppCollections++; _il2cppDrops += -d; }
                }
                _il2cppUsed = used;
            }
            catch { }
            if (ms > 50.0)
            {
                _stalls++;
                if (il2cppRan) _stallsWithIl2cpp++;
                if (clrRan) _stallsWithClr++;
                if (ms > _worstStall) _worstStall = ms;
            }
            _unitySum += ms;
            if (ms > _unityWorst) _unityWorst = ms;
            if (ms > 11.0) _over11++;
            if (ms > 22.0) _over22++;
            // Always on since 0.9.3 (about forty native counter reads a frame): the frame time line
            // names the three sub-sections that made the most il2cpp objects; log_verbose prints all.
            SubOn = true;
            if (now - _windowStart >= 10f) Report(now);
        }

        private static void Report(float now)
        {
            var f = Math.Max(1, _frames);
            AverageMs = _sumTotal * MsPerTick / f;
            WorstMs = _worstTotal * MsPerTick;
            var sb = new StringBuilder();
            sb.Append($"mod {AverageMs:0.00} ms per frame on average, worst {WorstMs:0.00} ms; ");
            for (var i = 0; i < N; i++)
            {
                if (Sum[i] == 0 && Worst[i] == 0) continue;
                sb.Append($"{Names[i]} {Sum[i] * MsPerTick / f:0.000} (worst {Worst[i] * MsPerTick:0.00}); ");
            }
            sb.Append($"mod over 2 ms in {_mod2} frames, over 5 ms in {_mod5}; ");
            sb.Append($"Unity frame {_unitySum / f:0.0} ms on average, worst {_unityWorst:0.0} ms, {_over11} of {_frames} frames over 11 ms, {_over22} over 22 ms (120 Hz budget 8.3 ms); ");
            var clrNow = GC.GetTotalAllocatedBytes(false);
            var clrDelta = _clrAllocated < 0 ? 0 : clrNow - _clrAllocated;
            _clrAllocated = clrNow;
            sb.Append($"gc: CoreCLR {_gc0}/{_gc1}/{_gc2} collections (gen 0/1/2), {clrDelta / 1024.0 / Math.Max(0.001, now - _windowStart):0} kB/s allocated; ");
            sb.Append($"il2cpp {_il2cppCollections} collections, heap grew {_il2cppGrowth / 1024.0 / Math.Max(0.001, now - _windowStart):0} kB/s, used {(_il2cppUsed < 0 ? "-" : (_il2cppUsed / 1048576.0).ToString("0"))} MB; ");
            sb.Append($"stalls over 50 ms: {_stalls} (worst {_worstStall:0} ms), {_stallsWithIl2cpp} in a frame where the il2cpp heap was collected, {_stallsWithClr} where CoreCLR collected; ");

            // Allocations per part: il2cpp objects per second (any thread during the part, so an
            // upper bound) and CoreCLR bytes per second (main thread, exact).
            var secs = Math.Max(0.001, now - _windowStart);
            var procObjNow = Objects();
            var procObj = _windowObjects == 0 || procObjNow < _windowObjects ? 0 : (long)(procObjNow - _windowObjects);
            _windowObjects = procObjNow;
            long modObj = 0, modClr = 0;
            sb.Append("allocations by part (il2cpp objects/s, upper bounds | CoreCLR kB/s): ");
            for (var i = 0; i < N; i++)
            {
                if (SumObj[i] == 0 && SumClr[i] == 0) continue;
                if (i != (int)Part.Springs && i != (int)Part.Logging) { modObj += SumObj[i]; modClr += SumClr[i]; }
                sb.Append($"{Names[i]} {SumObj[i] / secs:0} | {SumClr[i] / 1024.0 / secs:0.0}; ");
            }
            // The il2cpp heap's growth over the process's object count gives the mean object size.
            var bytesPerObj = procObj > 0 && _il2cppGrowth > 0 ? (double)_il2cppGrowth / procObj : 32.0;
            sb.Append($"inside the mod {modObj / secs:0} il2cpp objects/s (about {modObj * bytesPerObj / 1024.0 / secs:0} kB/s at {bytesPerObj:0} bytes each) and {modClr / 1024.0 / secs:0.0} kB/s CoreCLR; " +
                      $"whole process {procObj / secs:0} il2cpp objects/s ({CounterState})");
            // The three sub-sections with the most il2cpp objects, always; every one with log_verbose.
            int a1 = -1, a2 = -1, a3 = -1;
            for (var i = 0; i < NS; i++)
            {
                if (SubObj[i] <= 0) continue;
                if (a1 < 0 || SubObj[i] > SubObj[a1]) { a3 = a2; a2 = a1; a1 = i; }
                else if (a2 < 0 || SubObj[i] > SubObj[a2]) { a3 = a2; a2 = i; }
                else if (a3 < 0 || SubObj[i] > SubObj[a3]) a3 = i;
            }
            sb.Append("; most il2cpp objects in: ");
            if (a1 < 0) sb.Append("none");
            foreach (var i in new[] { a1, a2, a3 }) if (i >= 0) sb.Append($"{SubNames[i]} {SubObj[i] / secs:0}/s ({SubTicks[i] * MsPerTick / f:0.000} ms/frame); ");
            if (Settings.Current.LogVerbose)
            {
                sb.Append("; every sub-section (log_verbose): ");
                for (var i = 0; i < NS; i++)
                {
                    if (SubTicks[i] == 0) continue;
                    sb.Append($"{SubNames[i]} {SubTicks[i] * MsPerTick / f:0.000} ms/frame, {SubObj[i] / secs:0} objects/s, {SubClr[i] / 1024.0 / secs:0.0} kB/s; ");
                }
            }
            Array.Clear(SumObj, 0, N); Array.Clear(SumClr, 0, N);
            Array.Clear(SubTicks, 0, NS); Array.Clear(SubObj, 0, NS); Array.Clear(SubClr, 0, NS);
            LastLine = sb.ToString();
            ModLog.Line($"- {ModLog.Stamp} frame time (every 10 s, {_frames} frames): {LastLine}");
            if (!_gcLogged)
            {
                _gcLogged = true;
                try
                {
                    ModLog.Line($"- {ModLog.Stamp} garbage collectors: il2cpp heap {Il2CppInterop.Runtime.IL2CPP.il2cpp_gc_get_heap_size() / 1048576.0:0} MB, used {Il2CppInterop.Runtime.IL2CPP.il2cpp_gc_get_used_size() / 1048576.0:0} MB, " +
                                $"incremental time slice {UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds} ns (0 = not incremental), GC mode {UnityEngine.Scripting.GarbageCollector.GCMode}; " +
                                $"CoreCLR server GC {System.Runtime.GCSettings.IsServerGC}, latency mode {System.Runtime.GCSettings.LatencyMode}");
                }
                catch (Exception e) { ModLog.Line($"- {ModLog.Stamp} garbage collectors: not readable ({e.GetType().Name}: {e.Message})"); }
            }
            Array.Clear(Sum, 0, N);
            Array.Clear(Worst, 0, N);
            _sumTotal = _worstTotal = 0;
            _frames = _over11 = _over22 = _mod2 = _mod5 = 0;
            _gc0 = _gc1 = _gc2 = 0;
            _il2cppCollections = 0; _il2cppGrowth = 0; _il2cppDrops = 0;
            _stalls = _stallsWithIl2cpp = _stallsWithClr = 0; _worstStall = 0;
            _unitySum = _unityWorst = 0;
            _windowStart = now;
        }
    }
}
