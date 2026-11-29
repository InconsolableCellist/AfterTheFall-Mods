using System;
using System.Collections.Generic;

namespace CustomAvatars
{
    /// <summary>
    /// When a scene-wide object search may run. Pure (no Unity), so src/NetTest runs it.
    ///
    /// A search is only for something the mod could not get by reference. It runs when it is
    /// triggered (a scene was initialised, the object it found died, a key was pressed) and then,
    /// while it finds nothing, again after 0.5, 1, 2, 4, 8, 15 and then every 30 s. Once it found
    /// what it looks for it stops until the next trigger. At most one search runs in a frame,
    /// whichever is due first; the others wait for a later frame.
    /// </summary>
    public sealed class ScanSchedule
    {
        public static readonly float[] Steps = { 0.5f, 1f, 2f, 4f, 8f, 15f, 30f };

        private sealed class Entry
        {
            public bool Wanted;      // a search is needed (triggered, not yet resolved)
            public float NextAt;
            public int Step;
            public string Reason = "";
            public int Runs;
            public int RunsSinceTrigger;
            public bool GaveUp;
        }

        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private long _frameOfLastRun = -1;
        public int TotalRuns { get; private set; }

        private Entry Get(string name)
        {
            if (!_entries.TryGetValue(name, out var e)) { e = new Entry(); _entries[name] = e; }
            return e;
        }

        /// <summary>A search of this kind is wanted now (scene initialised, its object died, a key).</summary>
        public void Trigger(string name, string reason, float now)
        {
            var e = Get(name);
            e.Wanted = true;
            e.NextAt = now;
            e.Step = 0;
            e.Reason = reason;
            e.RunsSinceTrigger = 0;
            e.GaveUp = false;
        }

        /// <summary>
        /// "The object is still missing": a search is wanted unless this kind already gave up since
        /// its last real trigger. Only <see cref="Trigger"/> (a scene initialised, F3, a found
        /// object died) starts a search again after a give-up. 0.9.1 restarted the local renderer
        /// search every 30 s for a whole mission on a client, where there is none.
        /// </summary>
        public void Retry(string name, string reason, float now)
        {
            var e = Get(name);
            if (e.Wanted || e.GaveUp) return;
            Trigger(name, reason, now);
        }

        public bool GaveUp(string name) => Get(name).GaveUp;

        /// <summary>A search that found nothing this many times since its trigger gives up until the next trigger.</summary>
        public int GiveUpAfter = 8;

        /// <summary>
        /// True when the search should run in this frame: it is wanted, its time has come, and no
        /// other search ran in this frame. The caller then runs it and reports with
        /// <see cref="Found"/> or <see cref="NotFound"/>.
        /// </summary>
        public bool Due(string name, float now, long frame, out string reason)
        {
            var e = Get(name);
            reason = e.Reason;
            if (!e.Wanted || now < e.NextAt || frame == _frameOfLastRun) return false;
            _frameOfLastRun = frame;
            e.Runs++;
            e.RunsSinceTrigger++;
            TotalRuns++;
            return true;
        }

        /// <summary>The search found what it looks for: no more runs until the next trigger.</summary>
        public void Found(string name) { var e = Get(name); e.Wanted = false; e.Step = 0; }

        /// <summary>Nothing found: the next run after the next back-off step. Returns false when it gave up until the next trigger.</summary>
        public bool NotFound(string name, float now)
        {
            var e = Get(name);
            if (e.RunsSinceTrigger >= GiveUpAfter) { e.Wanted = false; e.GaveUp = true; e.Reason = "gave up until the next trigger"; return false; }
            e.NextAt = now + Steps[Math.Min(e.Step, Steps.Length - 1)];
            if (e.Step < Steps.Length - 1) e.Step++;
            e.Reason = "nothing found the last time; backing off";
            return true;
        }

        public bool Wanted(string name) => Get(name).Wanted;
        public int Runs(string name) => Get(name).Runs;

        /// <summary>For status.md: every kind of search with its runs and state.</summary>
        public string Describe()
        {
            var parts = new List<string>();
            foreach (var kv in _entries) parts.Add($"{kv.Key} {kv.Value.Runs} runs, {(kv.Value.Wanted ? "searching" : kv.Value.GaveUp ? "gave up until a scene, F3 or a lost object" : "resolved")}");
            return parts.Count == 0 ? "none yet" : string.Join("; ", parts);
        }
    }
}
