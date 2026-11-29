using System;
using System.Diagnostics;
using UnityEngine;

namespace CustomAvatars
{
    /// <summary>
    /// Unity's clock, read once per frame at the start of OnUpdate. Every Unity Time property read
    /// through Il2CppInterop boxes its float on the il2cpp heap, and the mod read them a few
    /// hundred times per second; now each is read once per frame.
    /// </summary>
    public static class Clock
    {
        /// <summary>Time.realtimeSinceStartup at the start of this frame.</summary>
        public static float Now;
        /// <summary>Time.deltaTime of this frame (scaled by the game's time scale).</summary>
        public static float Dt;
        /// <summary>Time.unscaledDeltaTime of this frame.</summary>
        public static float UnscaledDt;
        /// <summary>The mod's own frame counter (one per OnUpdate).</summary>
        public static long Frame;

        public static void Tick()
        {
            // Through the native functions directly: three boxed floats a frame otherwise.
            Now = Fast.RealtimeSinceStartup();
            Dt = Fast.DeltaTime();
            UnscaledDt = Fast.UnscaledDeltaTime();
            Frame++;
        }
    }

    /// <summary>The schedule of scene-wide searches (ScanSchedule) with the mod's clock and log.</summary>
    public static class Scans
    {
        public static readonly ScanSchedule Schedule = new ScanSchedule();
        private static readonly System.Collections.Generic.Dictionary<string, int> Logged = new System.Collections.Generic.Dictionary<string, int>();

        /// <summary>Wanted again only if this kind has not given up since its last real trigger.</summary>
        public static void Retry(string name, string reason)
        {
            if (Schedule.Wanted(name) || Schedule.GaveUp(name)) return;
            ModLog.Line($"- {ModLog.Stamp} search `{name}` wanted: {reason}");
            Schedule.Retry(name, reason, Clock.Now);
        }

        public static void Trigger(string name, string reason)
        {
            if (!Schedule.Wanted(name)) ModLog.Line($"- {ModLog.Stamp} search `{name}` wanted: {reason}");
            Schedule.Trigger(name, reason, Clock.Now);
        }

        public static bool Due(string name, out string reason) => Schedule.Due(name, Clock.Now, Clock.Frame, out reason);

        public static long Start() => Stopwatch.GetTimestamp();

        /// <summary>Reports a search: its trigger, what it found and its cost. The first five of each kind are logged, then every twentieth.</summary>
        public static void Done(string name, string reason, long t0, int count, bool resolved, string what)
        {
            var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            var gaveUp = false;
            if (resolved) Schedule.Found(name); else gaveUp = !Schedule.NotFound(name, Clock.Now);
            Logged.TryGetValue(name, out var n);
            Logged[name] = n + 1;
            // Every run that cost more than a millisecond is logged, so no spike in `scans` goes unexplained.
            if (n < 5 || n % 20 == 0 || gaveUp || ms > 1.0)
                ModLog.Line($"- {ModLog.Stamp} search `{name}` ({reason}): {count} objects, {ms:0.00} ms, {(resolved ? $"found {what}; no more searches until the next trigger" : $"not found ({what}); {(gaveUp ? "giving up until the next trigger" : "trying again later")}")}");
        }
    }

    /// <summary>
    /// Logs any once-a-frame or once-a-second step in `scans` that took more than 1 ms, with its
    /// name and cost: the first 20 of each kind, then every 50th, so no spike goes unexplained.
    /// </summary>
    public static class Slow
    {
        private static readonly System.Collections.Generic.Dictionary<string, int> Seen = new System.Collections.Generic.Dictionary<string, int>();

        public static long Start() => Stopwatch.GetTimestamp();

        public static long Check(string what, long t0)
        {
            var now = Stopwatch.GetTimestamp();
            var ms = (now - t0) * 1000.0 / Stopwatch.Frequency;
            if (ms > 1.0)
            {
                Seen.TryGetValue(what, out var n);
                Seen[what] = n + 1;
                if (n < 20 || n % 50 == 0) ModLog.Line($"- {ModLog.Stamp} slow step: {what} took {ms:0.00} ms ({n + 1} times over 1 ms so far)");
            }
            return now;
        }
    }
}
