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
        private static int _frames, _over11, _over22;
        private static double _unitySum, _unityWorst;
        private static float _windowStart = -1f;
        private static int _mainThread = -1;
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
            _frames++;
            var ms = unityDelta * 1000.0;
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
            sb.Append($"Unity frame {_unitySum / f:0.0} ms on average, worst {_unityWorst:0.0} ms, {_over11} of {_frames} frames over 11 ms, {_over22} over 22 ms");
            LastLine = sb.ToString();
            ModLog.Line($"- {ModLog.Stamp} frame time (every 10 s, {_frames} frames): {LastLine}");
            Array.Clear(Sum, 0, N);
            Array.Clear(Worst, 0, N);
            _sumTotal = _worstTotal = 0;
            _frames = _over11 = _over22 = 0;
            _unitySum = _unityWorst = 0;
            _windowStart = now;
        }
    }
}
