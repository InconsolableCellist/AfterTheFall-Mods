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
            Now = Time.realtimeSinceStartup;
            Dt = Time.deltaTime;
            UnscaledDt = Time.unscaledDeltaTime;
            Frame++;
        }
    }

    /// <summary>The schedule of scene-wide searches (ScanSchedule) with the mod's clock and log.</summary>
    public static class Scans
    {
        public static readonly ScanSchedule Schedule = new ScanSchedule();
        private static readonly System.Collections.Generic.Dictionary<string, int> Logged = new System.Collections.Generic.Dictionary<string, int>();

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
            if (n < 5 || n % 20 == 0 || gaveUp)
                ModLog.Line($"- {ModLog.Stamp} search `{name}` ({reason}): {count} objects, {ms:0.00} ms, {(resolved ? $"found {what}; no more searches until the next trigger" : $"not found ({what}); {(gaveUp ? "giving up until the next trigger" : "trying again later")}")}");
        }
    }
}
