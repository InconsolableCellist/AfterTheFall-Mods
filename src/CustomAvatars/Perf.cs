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

        public static long Begin() => Stopwatch.GetTimestamp();

        public static void End(Part p, long t0) => Frame[(int)p] += Stopwatch.GetTimestamp() - t0;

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
            sb.Append($"stalls over 50 ms: {_stalls} (worst {_worstStall:0} ms), {_stallsWithIl2cpp} in a frame where the il2cpp heap was collected, {_stallsWithClr} where CoreCLR collected");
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
